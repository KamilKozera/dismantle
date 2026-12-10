using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Dismantle.Config;
using Dismantle.Core;
using Dismantle.Diagnostics;
using Dismantle.Ipc;
using Dismantle.Native;
using Dismantle.Text;
using Vortice.Direct3D;
using Vortice.Direct3D11;

namespace Dismantle.Cli;

/// <summary>
/// `dismantle doctor`: sprawdza środowisko, od którego zależy Dismantle. Każdy test zwraca ok / warn / fail / info
/// z opisem i podpowiedzią, co zrobić. Nic nie pokazuje na ekranie i niczego nie zmienia (poza próbnym plikiem w folderze ustawień).
/// </summary>
internal static class Doctor
{
    private sealed record Check(string Name, string Status, string Detail, string? Hint = null);

    public static object Run(CommandContext ctx)
    {
        var checks = new List<Check>();
        void Add(string name, Func<Check> test)
        {
            var sw = Stopwatch.StartNew();
            try { checks.Add(test()); }
            catch (Exception ex)
            {
                // Błąd samego testu to też wynik: pokazujemy wyjątek z miejscem w kodzie.
                var info = ExceptionInfo.From(ex);
                checks.Add(new Check(name, "fail", $"The check itself failed: {info.Summary}", info.Origin is null ? null : $"Thrown at {info.Origin}."));
            }
            Log.Trace(LogCat.Cli, $"doctor: {name} took {sw.ElapsedMilliseconds} ms");
        }

        Add("windows", Windows);
        Add("runtime", () => new Check("runtime", "ok", $"{RuntimeInformation.FrameworkDescription}, {RuntimeInformation.ProcessArchitecture}, {(Environment.ProcessPath ?? "?")}"));
        Add("settings folder", SettingsFolder);
        Add("config", ConfigFile);
        Add("running app", RunningApp);
        Add("ocr", Ocr);
        Add("gpu", Gpu);
        Add("monitors", MonitorsCheck);
        Add("keyboard hook", KeyboardHook);
        Add("ui automation", UiAutomation);
        Add("autostart", AutostartCheck);
        Add("log", RecentErrors);
        Add("crash reports", Crashes);
        Add("developer mode", () => new Check("developer mode", "info", Dev.Describe(),
            Dev.Enabled ? null : "For development: set DISMANTLE_DEV=1 (debug logs, fail fast on unexpected errors, crash reports)."));
        Add("console launcher", ConsoleLauncher);

        int failed = checks.Count(c => c.Status == "fail");
        int warnings = checks.Count(c => c.Status == "warn");
        if (failed > 0) ctx.ExitCode = ExitCodes.Unavailable;
        return new
        {
            summary = failed > 0 ? $"{failed} problem(s), {warnings} warning(s)" : warnings > 0 ? $"OK with {warnings} warning(s)" : "Everything looks fine",
            failed,
            warnings,
            checks = checks.Select(c => new { name = c.Name, status = c.Status, detail = c.Detail, hint = c.Hint }).ToList(),
        };
    }

    public static string Render(JsonElement e)
    {
        var sb = new StringBuilder();
        foreach (var c in e.GetProperty("checks").EnumerateArray())
        {
            var status = c.Str("status");
            var tag = status switch { "ok" => " ok ", "warn" => "warn", "fail" => "FAIL", _ => "info" };
            sb.AppendLine($"[{tag}] {c.Str("name"),-17} {c.Str("detail")}");
            if (c.TryGetProperty("hint", out var hint) && hint.ValueKind == JsonValueKind.String)
                sb.AppendLine($"       {"",-17} → {hint.GetString()}");
        }
        sb.Append(e.Str("summary"));
        return sb.ToString();
    }

    // ---------------- Testy ----------------

    private static Check Windows()
    {
        var v = Environment.OSVersion.Version;
        var name = v.Build >= 22000 ? "Windows 11" : "Windows 10";
        return v >= new Version(10, 0, 19041)
            ? new Check("windows", "ok", $"{name} {v} ({RuntimeInformation.OSDescription})")
            : new Check("windows", "fail", $"{name} {v} is older than Windows 10 version 2004 (10.0.19041).", "Update Windows: OCR and DirectComposition need 10.0.19041 or newer.");
    }

    private static Check SettingsFolder()
    {
        var dir = Util.AppPaths.Directory;
        try
        {
            Directory.CreateDirectory(dir);
            var probe = Path.Combine(dir, $".doctor-{Environment.ProcessId}.tmp");
            File.WriteAllText(probe, "probe");
            File.Delete(probe);
            return new Check("settings folder", "ok", $"{dir} (writable{(Util.AppPaths.IsDefault ? string.Empty : ", custom: DISMANTLE_CONFIG_DIR / --config-dir")})");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new Check("settings folder", "fail", $"{dir} is not writable: {ex.Message}",
                "Settings, logs and crash reports cannot be saved. Check folder permissions or antivirus (controlled folder access).");
        }
    }

    private static Check ConfigFile()
    {
        var path = Util.AppPaths.Config;
        if (!File.Exists(path)) return new Check("config", "info", $"{path} does not exist yet; defaults are used and the file is created on the first start.");
        var validation = ConfigValidator.Validate(File.ReadAllText(path));
        if (!validation.IsValid)
        {
            var first = validation.Issues.First(i => i.Severity == "error");
            return new Check("config", "fail", $"{validation.Errors} error(s): {first.Location} {first.Message}",
                "The app ignores an invalid config.json and starts with defaults. See all problems: `dismantle config validate`.");
        }
        return validation.Warnings > 0
            ? new Check("config", "warn", $"valid with {validation.Warnings} warning(s): {validation.Issues[0].Location} {validation.Issues[0].Message}", "Details: `dismantle config validate`.")
            : new Check("config", "ok", $"valid, {validation.Config!.Profiles.Count} profile(s), active \"{validation.Config.ActiveProfile}\"");
    }

    private static Check RunningApp()
    {
        if (!InstanceNames.IsRunning())
            return new Check("running app", "info", "not running", "Start it with `dismantle start`; commands like `status`, `on`, `mode` need it.");
        try
        {
            var sw = Stopwatch.StartNew();
            var response = IpcClient.Send(new IpcRequest { Command = "status" }, 3000);
            var ms = sw.ElapsedMilliseconds;
            if (!response.Ok) return new Check("running app", "warn", $"answers, but `status` failed: {response.Error?.Message}");
            var data = response.Data!.Value;
            var same = response.ServerVersion == BuildInfo.Describe();
            var hook = data.TryGetProperty("keyboardHook", out var h) && h.ValueKind == JsonValueKind.True;
            var detail = $"pid {response.ServerPid}, {response.ServerVersion}, answered in {ms} ms, dimming {data.Str("dimming")}, mode {data.Str("mode")}, keyboard hook {(hook ? "installed" : "MISSING")}";
            if (!hook) return new Check("running app", "fail", detail, "The Dismantle key cannot work without the keyboard hook. See `dismantle logs tail --code DSM6001`.");
            return same
                ? new Check("running app", "ok", detail)
                : new Check("running app", "warn", detail + $"; this CLI is {BuildInfo.Describe()}", "Different versions: restart the app (`dismantle quit`, `dismantle start`) after updating.");
        }
        catch (DismantleException ex)
        {
            return new Check("running app", "fail", $"running, but the command pipe does not answer: {ex.Error.Message}", ex.Error.Hint);
        }
    }

    private static Check Ocr()
    {
        var installed = OcrService.InstalledLanguages();
        if (installed.Count == 0)
            return new Check("ocr", "fail", "No OCR language is installed - text mode cannot work.",
                "Windows Settings → Time & language → Language & region → add a language (with \"Optical character recognition\"). PowerShell (admin): Add-WindowsCapability -Online -Name \"Language.OCR~~~en-US~0.0.1.0\"");
        var config = TryLoadConfig();
        var wanted = config?.OcrLanguage;
        var tags = string.Join(", ", installed.Select(l => l.Tag));
        if (!string.IsNullOrWhiteSpace(wanted) && !wanted.Equals("auto", StringComparison.OrdinalIgnoreCase)
            && !installed.Any(l => l.Tag.Equals(wanted, StringComparison.OrdinalIgnoreCase) || l.Tag.StartsWith(wanted + "-", StringComparison.OrdinalIgnoreCase)))
            return new Check("ocr", "warn", $"installed: {tags}; ocrLanguage \"{wanted}\" is not installed (automatic choice is used instead)",
                "Install that language in Windows or `dismantle config set ocrLanguage auto`.");
        return new Check("ocr", "ok", $"installed: {tags}; used: {OcrService.ResolveLanguageTag(wanted, Localization.Loc.Resolve(config?.Language))}");
    }

    private static Check Gpu()
    {
        FeatureLevel[] levels = [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0, FeatureLevel.Level_10_1, FeatureLevel.Level_10_0];
        var result = D3D11.D3D11CreateDevice(IntPtr.Zero, DriverType.Hardware, DeviceCreationFlags.BgraSupport, levels, out ID3D11Device? device, out ID3D11DeviceContext? context);
        if (result.Success && device is not null)
        {
            string adapter = "?";
            try
            {
                using var dxgi = device.QueryInterface<Vortice.DXGI.IDXGIDevice>();
                using var a = dxgi.GetAdapter();
                adapter = a.Description.Description;
            }
            catch (Exception ex) { Diag.Expected(ex, LogCat.Render, "reading the adapter name for doctor"); }
            var level = device.FeatureLevel;
            context?.Dispose();
            device.Dispose();
            return new Check("gpu", "ok", $"Direct3D 11 hardware device: {adapter}, feature level {level}");
        }
        var warp = D3D11.D3D11CreateDevice(IntPtr.Zero, DriverType.Warp, DeviceCreationFlags.BgraSupport, levels, out ID3D11Device? warpDevice, out ID3D11DeviceContext? warpContext);
        warpContext?.Dispose();
        warpDevice?.Dispose();
        return warp.Success
            ? new Check("gpu", "warn", $"No hardware Direct3D 11 device ({result}); the software renderer (WARP) works but uses more CPU.", "Update the graphics driver.")
            : new Check("gpu", "fail", $"Direct3D 11 is not available (hardware: {result}, WARP: {warp}).", "Dismantle cannot draw the overlay. Update the graphics driver / Windows.");
    }

    private static Check MonitorsCheck()
    {
        var all = Monitors.GetAll();
        if (all.Count == 0) return new Check("monitors", "fail", "No monitors found.", "Run `dismantle monitors`; a remote desktop session without a display can cause this.");
        var list = string.Join("; ", all.Select(m => $"{m.Bounds.Width:0}x{m.Bounds.Height:0} at {m.Bounds.Left:0},{m.Bounds.Top:0} {m.Scale * 100:0}%{(m.IsPrimary ? " primary" : string.Empty)}"));
        return new Check("monitors", "ok", $"{all.Count}: {list}");
    }

    private static Check KeyboardHook()
    {
        // Próba założenia i natychmiastowego zdjęcia haka klawiatury (mikrosekundy - klawiatura działa normalnie).
        var module = Win32.GetModuleHandle(null);
        Win32.HookProc proc = (code, w, l) => Win32.CallNextHookEx(IntPtr.Zero, code, w, l);
        var hook = Win32.SetWindowsHookEx(Win32.WH_KEYBOARD_LL, proc, module, 0);
        if (hook == IntPtr.Zero)
        {
            int error = Marshal.GetLastWin32Error();
            return new Check("keyboard hook", "fail", $"SetWindowsHookEx(WH_KEYBOARD_LL) failed: {HResults.Win32(error)}",
                "Security software may block keyboard hooks; the Dismantle key will not work. Allow Dismantle in that software.");
        }
        Win32.UnhookWindowsHookEx(hook);
        GC.KeepAlive(proc);
        return new Check("keyboard hook", "ok", "a low-level keyboard hook can be installed");
    }

    private static Check UiAutomation()
    {
        string? name = null;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { name = System.Windows.Automation.AutomationElement.RootElement.Current.ClassName; }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
        if (!thread.Join(5000)) return new Check("ui automation", "warn", "UI Automation did not answer within 5 s.", "Element mode may be slow; a hung app can block UI Automation.");
        return failure is null
            ? new Check("ui automation", "ok", $"desktop root element: {name}")
            : new Check("ui automation", "fail", $"UI Automation failed: {ExceptionInfo.From(failure).Summary}", "Element mode will not work.");
    }

    private static Check AutostartCheck()
    {
        var value = Util.Autostart.CurrentValue;
        if (string.IsNullOrEmpty(value)) return new Check("autostart", "info", "off (Dismantle does not start with Windows)", "Turn on: `dismantle autostart on`.");
        var exe = value.Trim().Trim('"');
        int quote = value.IndexOf('"', 1);
        if (value.StartsWith('"') && quote > 0) exe = value[1..quote];
        if (!File.Exists(exe))
            return new Check("autostart", "warn", $"on, but points to a missing file: {exe}", "Fix it: `dismantle autostart on` (from the copy you use).");
        var self = Path.ChangeExtension(Environment.ProcessPath ?? string.Empty, ".exe");
        return string.Equals(Path.GetFullPath(exe), self, StringComparison.OrdinalIgnoreCase)
            ? new Check("autostart", "ok", $"on: {value}")
            : new Check("autostart", "info", $"on, for another copy: {value}");
    }

    private static Check RecentErrors()
    {
        var file = Util.AppPaths.JsonLogFile;
        if (!File.Exists(file)) return new Check("log", "info", $"no log yet ({file})");
        var since = DateTimeOffset.Now.AddHours(-24);
        var problems = new List<LogLine>();
        foreach (var path in new[] { file + ".1", file })
        {
            if (!File.Exists(path)) continue;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            string? line;
            while ((line = reader.ReadLine()) is not null)
                if (JsonFormat.Parse(line) is { } entry && entry.ParsedLevel >= LogLevel.Error && entry.Time >= since) problems.Add(entry);
        }
        if (problems.Count == 0) return new Check("log", "ok", "no errors in the last 24 h");
        var last = problems[^1];
        return new Check("log", "warn", $"{problems.Count} error(s) in the last 24 h; last: {last.Time:HH:mm:ss} {last.Code} {last.Msg} ← {last.Src}",
            "Details: `dismantle logs tail --level error --since 24h`.");
    }

    private static Check Crashes()
    {
        var dir = new DirectoryInfo(Util.AppPaths.CrashDirectory);
        var recent = dir.Exists ? dir.GetFiles("crash-*.json").Where(f => f.LastWriteTime > DateTime.Now.AddDays(-7)).OrderByDescending(f => f.Name).ToList() : [];
        return recent.Count == 0
            ? new Check("crash reports", "ok", "none in the last 7 days")
            : new Check("crash reports", "warn", $"{recent.Count} in the last 7 days; latest: {Path.GetFileNameWithoutExtension(recent[0].Name)}", "Read it: `dismantle crashes show latest`.");
    }

    private static Check ConsoleLauncher()
    {
        var com = Path.Combine(AppContext.BaseDirectory, "Dismantle.com");
        var onPath = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Any(p => string.Equals(p.Trim().TrimEnd('\\'), AppContext.BaseDirectory.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
        if (!File.Exists(com))
            return new Check("console launcher", "warn", $"{com} is missing; `Dismantle.exe <command>` still works, but the shell does not wait for it.",
                "Rebuild (the build creates Dismantle.com) or reinstall.");
        return new Check("console launcher", onPath ? "ok" : "info", $"{com}{(onPath ? " (on PATH: `dismantle` works anywhere)" : string.Empty)}",
            onPath ? null : $"Add {AppContext.BaseDirectory.TrimEnd('\\')} to PATH to type `dismantle` from any folder (the installer can do it).");
    }

    private static AppConfig? TryLoadConfig()
    {
        try
        {
            if (!File.Exists(Util.AppPaths.Config)) return null;
            return ConfigStore.ParseText(File.ReadAllText(Util.AppPaths.Config));
        }
        catch (Exception ex)
        {
            Diag.Expected(ex, LogCat.Config, "doctor reading config.json");
            return null;
        }
    }
}
