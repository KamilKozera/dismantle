using System.Diagnostics;
using System.IO;
using Dismantle.Config;
using Dismantle.Core;
using Dismantle.Diagnostics;
using Dismantle.Input;
using Dismantle.Ipc;
using Dismantle.Localization;

namespace Dismantle.Cli;

internal static partial class Commands
{
    // ---------------- Działająca aplikacja ----------------

    private static IEnumerable<CommandDef> Instance()
    {
        const string group = "Running app";
        yield return new CommandDef
        {
            Path = "start",
            Group = group,
            Summary = "Start Dismantle in the tray and wait until it answers (no-op if it already runs)",
            Options =
            [
                new OptDef { Name = "on", Help = "Turn dimming on right away." },
                new OptDef { Name = "tour", Help = "Show the quick tour." },
                new OptDef { Name = "no-wait", Help = "Do not wait for the app to answer on the command pipe." },
            ],
            Examples = ["dismantle start", "dismantle start --on", "dismantle --config-dir %TEMP%\\dm-test start --dev"],
            Run = ctx =>
            {
                if (InstanceNames.IsRunning())
                {
                    var ping = TryPing(ctx.Timeout);
                    return new { started = false, alreadyRunning = true, pid = ping?.ServerPid, version = ping?.ServerVersion };
                }
                var exe = Path.Combine(AppContext.BaseDirectory, "Dismantle.exe");
                if (!File.Exists(exe))
                    throw Fail.Because(ErrorCodes.StartFailed, $"Dismantle.exe was not found next to the CLI ({AppContext.BaseDirectory}).", data: new { expected = exe });
                // Przez ShellExecute, a nie CreateProcess z dziedziczeniem uchwytów: inaczej program w zasobniku dostaje
                // kopię wyjścia CLI i skrypt, który je przechwytuje ($x = dismantle start, dismantle start | ...), czeka,
                // aż program się zamknie. Zmienne środowiska (DISMANTLE_CONFIG_DIR z --config-dir) i tak przechodzą.
                var flags = new List<string>();
                if (ctx.Args.Flag("on")) flags.Add("--on");
                if (ctx.Args.Flag("tour")) flags.Add("--tour");
                if (Dev.Enabled) flags.Add("--dev");
                var psi = new ProcessStartInfo(exe, string.Join(' ', flags)) { UseShellExecute = true, WorkingDirectory = AppContext.BaseDirectory };

                var launch = Stopwatch.StartNew();
                Process process;
                try { process = Process.Start(psi) ?? throw new InvalidOperationException("Process.Start returned null"); }
                catch (Exception ex) { throw Fail.Because(ErrorCodes.StartFailed, $"Starting {exe} failed: {ex.Message}", cause: ex); }
                long launchMs = launch.ElapsedMilliseconds;
                // Pierwsze uruchomienie nowej kompilacji bywa wolne (antywirus skanuje plik) - wtedy dłużej trwa już samo Process.Start.
                string? slow = launchMs > 2000 ? $"Creating the process took {launchMs} ms (antivirus scanning a new build?)." : null;
                if (ctx.Args.Flag("no-wait")) return new { started = true, pid = process.Id, launchMs, note = slow };

                int wait = ctx.TimeoutGiven ? ctx.Timeout : 20_000;
                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < wait)
                {
                    if (process.HasExited)
                        throw Fail.Because(ErrorCodes.StartFailed, $"Dismantle exited right after starting (exit code {process.ExitCode}: {ExitCodes.Describe(process.ExitCode)}).",
                            hint: "See `dismantle crashes show latest` and `dismantle logs tail --level warn`.", data: new { exitCode = process.ExitCode });
                    if (InstanceNames.IsRunning() && TryPing(500) is { } ok)
                        return new { started = true, pid = ok.ServerPid, version = ok.ServerVersion, launchMs, waitedMs = sw.ElapsedMilliseconds, note = slow };
                    Thread.Sleep(100);
                }
                throw Fail.Because(ErrorCodes.NotResponding, $"Dismantle started (pid {process.Id}) but did not answer within {wait} ms.",
                    hint: "Retry with a longer --timeout, or check `dismantle logs tail`." + (slow is null ? string.Empty : " " + slow),
                    data: new { pid = process.Id, launchMs, waitedMs = sw.ElapsedMilliseconds });
            },
        };
        yield return new CommandDef
        {
            Path = "quit",
            Group = group,
            Summary = "Close the running app (saves settings); succeeds also when it is not running",
            Run = ctx =>
            {
                if (!InstanceNames.IsRunning()) return new { wasRunning = false, closed = true };
                int? pid = null;
                try
                {
                    var response = IpcClient.Send(new IpcRequest { Command = "_quit" }, ctx.Timeout);
                    pid = response.ServerPid;
                }
                catch (DismantleException ex) when (ex.Error.Code is "DSM1002" or "DSM1003")
                {
                    // Stara wersja bez potoku albo zajęty wątek UI - zdarzenie „zakończ” (jak instalator).
                    InstanceNames.Signal(InstanceNames.QuitEvent);
                }
                var sw = Stopwatch.StartNew();
                while (InstanceNames.IsRunning() && sw.ElapsedMilliseconds < ctx.Timeout) Thread.Sleep(100);
                if (InstanceNames.IsRunning())
                    throw Fail.Because(ErrorCodes.NotResponding, $"Dismantle did not close within {ctx.Timeout} ms.",
                        hint: "A dialog may be open in the app. As a last resort: taskkill /IM Dismantle.exe.", data: new { pid });
                return new { wasRunning = true, closed = true, pid, waitedMs = sw.ElapsedMilliseconds };
            },
        };
        yield return new CommandDef
        {
            Path = "_quit",
            Group = group,
            Summary = "(internal) quit request sent by `dismantle quit`",
            Target = Target.Instance,
            Run = ctx =>
            {
                ctx.RequireApp().QuitSoon();
                return new { quitting = true };
            },
        };
        yield return new CommandDef
        {
            Path = "ping",
            Group = group,
            Summary = "Check that the running app answers (round trip time, version, pid)",
            Target = Target.Instance,
            Run = ctx => new { pong = true, version = BuildInfo.Describe(), pid = Environment.ProcessId },
        };
        yield return new CommandDef
        {
            Path = "status",
            Group = group,
            Summary = "Short state: dimming on/off, mode, profile, language, windows",
            Target = Target.Instance,
            Run = ctx =>
            {
                var app = ctx.RequireApp();
                var c = app.Controller;
                var cfg = app.Store.Config;
                return new
                {
                    running = true,
                    version = BuildInfo.Describe(),
                    pid = Environment.ProcessId,
                    uptimeSeconds = Math.Round((DateTimeOffset.Now - app.StartedAt).TotalSeconds),
                    dimming = c.Enabled ? "on" : "off",
                    visible = c.EffectiveVisible,
                    mode = FieldDef.Camel(c.Mode.ToString()),
                    unit = c.Mode == FocusMode.Text ? FieldDef.Camel(c.Profile.TextUnit.ToString()) : null,
                    profile = $"{cfg.Profiles.IndexOf(c.Profile) + 1} {c.Profile.Name}",
                    axisLock = FieldDef.Camel(c.AxisLock.ToString()),
                    pinned = c.Frozen,
                    key = DismantleKeyHandler.KeyDisplayName(cfg.DismantleKey),
                    keyboardHook = app.Keys.KeyboardHookInstalled,
                    language = Loc.Instance.Language,
                    settingsOpen = app.SettingsOpen,
                    tourOpen = app.TourOpen,
                    dev = Dev.Describe(),
                    settingsFolder = Util.AppPaths.Directory,
                };
            },
        };
        yield return new CommandDef
        {
            Path = "state",
            Group = group,
            Summary = "Full internal state: controller, bright areas, renderer, OCR, UI Automation, hooks, pipe, memory",
            Details = "Use this when something looks wrong on screen: it shows exactly what the app is drawing and why.",
            Target = Target.Instance,
            Run = ctx => ctx.RequireApp().State(),
        };
        yield return new CommandDef
        {
            Path = "perf",
            Group = group,
            Summary = "Resource use of the running app: memory, CPU time, threads, frames, OCR passes",
            Target = Target.Instance,
            Run = ctx =>
            {
                var app = ctx.RequireApp();
                var p = Process.GetCurrentProcess();
                return new
                {
                    workingSetMb = Math.Round(p.WorkingSet64 / 1048576.0, 1),
                    privateMb = Math.Round(p.PrivateMemorySize64 / 1048576.0, 1),
                    managedHeapMb = Math.Round(GC.GetTotalMemory(false) / 1048576.0, 1),
                    cpuSeconds = Math.Round(p.TotalProcessorTime.TotalSeconds, 2),
                    uptimeSeconds = Math.Round((DateTimeOffset.Now - app.StartedAt).TotalSeconds),
                    threads = p.Threads.Count,
                    handles = p.HandleCount,
                    gcCollections = new[] { GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2) },
                    render = app.Renderer?.Stats,
                    ocr = app.TextTracker?.Stats,
                };
            },
        };
        yield return new CommandDef
        {
            Path = "settings",
            Group = group,
            Summary = "Open the settings window (optionally on a page)",
            Target = Target.Instance,
            Args = [new ArgDef { Name = "page", Help = "Page to show.", Required = false, Choices = ["home", "profiles", "shortcuts", "general", "about"] }],
            Run = ctx =>
            {
                ctx.RequireApp().ShowSettings(ctx.Args["page"]?.ToLowerInvariant());
                return new { opened = true, page = ctx.Args["page"] ?? "home" };
            },
        };
        yield return new CommandDef
        {
            Path = "tour",
            Group = group,
            Summary = "Open the quick tour window",
            Target = Target.Instance,
            Run = ctx =>
            {
                ctx.RequireApp().ShowTour();
                return new { opened = true };
            },
        };
        yield return new CommandDef
        {
            Path = "osd",
            Group = group,
            Summary = "Show an on-screen hint (even if hints are turned off) - useful to check text and layout",
            Target = Target.Instance,
            Args = [new ArgDef { Name = "title", Help = "First line (bold)." }],
            Options =
            [
                new OptDef { Name = "subtitle", Value = "text", Help = "Second line." },
                new OptDef { Name = "mode", Value = "mode", Help = "Show the icon of a mode.", Choices = ["spotlight", "ruler", "text", "element", "activeWindow"] },
                new OptDef { Name = "glyph", Value = "hex", Help = "Segoe Fluent Icons code point, e.g. E706." },
            ],
            Examples = ["dismantle osd \"Hello\" --subtitle \"from the CLI\" --mode text"],
            Run = ctx =>
            {
                FocusMode? mode = ctx.Args.Has("mode") ? ctx.Args.Enum("mode", FocusMode.Spotlight) : null;
                string? glyph = null;
                if (ctx.Args["glyph"] is { } hex)
                {
                    if (!int.TryParse(hex.TrimStart('U', '+', '\\', 'u'), System.Globalization.NumberStyles.HexNumber, null, out var cp) || cp is < 0xE000 or > 0xF8FF)
                        throw ctx.Args.Invalid("glyph", hex, "Expected a private-use code point in hex between E000 and F8FF, e.g. E706.");
                    glyph = char.ConvertFromUtf32(cp);
                }
                ctx.RequireApp().ShowHint(new Feedback(ctx.Args.Require("title"), ctx.Args["subtitle"], mode, glyph));
                return new { shown = true };
            },
        };
    }

    private static IpcResponse? TryPing(int timeoutMs)
    {
        try { return IpcClient.Send(new IpcRequest { Command = "ping" }, timeoutMs); }
        catch (DismantleException) { return null; }
    }
}
