using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using Dismantle.Diagnostics;
using Dismantle.Element;
using Dismantle.Text;

namespace Dismantle.Cli;

internal static partial class Commands
{
    // ---------------- Tekst (OCR) i elementy (UI Automation) ----------------

    private static IEnumerable<CommandDef> TextAndElements()
    {
        const string group = "Text and elements";
        var outOption = new OptDef { Name = "out", Value = "dir", Help = "Also write files there: report (.json), annotated image (.png), dimming previews (-demo-*.png)." };
        var langOption = new OptDef { Name = "lang", Value = "tag", Help = "OCR language tag (e.g. en-GB, pl); default: automatic." };

        yield return new CommandDef
        {
            Path = "ocr languages",
            Group = group,
            Summary = "OCR languages installed in Windows and which one Dismantle would use",
            Run = _ =>
            {
                var (preferred, ui) = OcrDiagnostics.LanguageInputs(null);
                return new
                {
                    installed = OcrService.InstalledLanguages().Select(l => new { tag = l.Tag, name = l.Name }).ToList(),
                    configured = preferred ?? "auto",
                    uiLanguage = ui,
                    used = OcrService.ResolveLanguageTag(preferred, ui),
                };
            },
        };
        yield return new CommandDef
        {
            Path = "ocr at",
            Group = group,
            Summary = "Recognize the screen around a point: lines, paragraphs, sentences, and the line/sentence/paragraph at the point",
            Details = "Captures the same region the text mode would (full monitor width, ~1100 px high), so it reproduces what the app sees. Coordinates are physical pixels (see `dismantle monitors`).",
            Args = [new ArgDef { Name = "x", Help = "Screen X in physical pixels." }, new ArgDef { Name = "y", Help = "Screen Y in physical pixels." }],
            Options = [outOption, langOption],
            Examples = ["dismantle ocr at 900 500 --json", "dismantle ocr at 900 500 --out %TEMP%\\ocr"],
            Run = ctx => OcrDiagnostics.AtPoint(ctx.Args.Int("x", 0), ctx.Args.Int("y", 0), OutDir(ctx), ctx.Args["lang"]),
            Text = RenderOcr,
        };
        yield return new CommandDef
        {
            Path = "ocr file",
            Group = group,
            Summary = "Recognize text in image files (PNG/JPEG/BMP) - test sentence and paragraph detection without the live screen",
            Args = [new ArgDef { Name = "path", Help = "Image file, or a folder with images." }],
            Options = [outOption, langOption],
            Examples = ["dismantle ocr file tests\\page.png --json", "dismantle ocr file shots\\ --out out\\ --lang en-GB"],
            Run = ctx => OcrDiagnostics.FromFiles(ctx.Args.Require("path"), OutDir(ctx), ctx.Args["lang"]),
            Text = e => string.Join(Environment.NewLine + Environment.NewLine, e.GetProperty("files").EnumerateArray().Select(RenderOcr)),
        };
        yield return new CommandDef
        {
            Path = "text",
            Group = group,
            Summary = "What the running app's text mode sees now: OCR language, last pass, selection (text and rectangles)",
            Target = Target.Instance,
            Run = ctx => ctx.RequireApp().TextTracker?.Stats ?? new { running = false, reason = "Text mode has not been used since the app started (`dismantle mode text` + `dismantle on`)." },
        };
        yield return new CommandDef
        {
            Path = "uia at",
            Group = group,
            Summary = "UI Automation elements under a point, from the deepest to the window, with the level element mode would pick",
            Args = [new ArgDef { Name = "x", Help = "Screen X in physical pixels." }, new ArgDef { Name = "y", Help = "Screen Y in physical pixels." }],
            Options = [new OptDef { Name = "out", Value = "dir", Help = "Also write uia-at.json there." }],
            Run = ctx => ElementDiagnostics.AtPoint(ctx.Args.Int("x", 0), ctx.Args.Int("y", 0), OutDir(ctx)),
            Text = e => Lines($"point {e.Str("point")} · {e.Str("ms")} ms · default level {e.Str("defaultLevel")}",
                TextRender.Table(e.GetProperty("chain"))),
        };
        yield return new CommandDef
        {
            Path = "element",
            Group = group,
            Summary = "What the running app's element mode has selected now",
            Target = Target.Instance,
            Run = ctx => ctx.RequireApp().ElementTracker?.Stats ?? new { running = false, reason = "Element mode has not been used since the app started (`dismantle mode element` + `dismantle on`)." },
        };
        yield return new CommandDef
        {
            Path = "ui snapshot",
            Group = group,
            Summary = "Render the settings window (all pages), the tour, the tray menu and hints to PNG files - offscreen, nothing appears",
            Details = "Uses the current settings read-only. Good for checking layouts, translations and themes without touching the screen.",
            Args = [new ArgDef { Name = "dir", Help = "Output folder." }],
            Options =
            [
                new OptDef { Name = "lang", Value = "code", Help = "UI language.", Choices = Localization.Loc.Languages.Select(l => l.Code).ToArray() },
                new OptDef { Name = "theme", Value = "theme", Help = "light or dark.", Choices = ["light", "dark"] },
            ],
            Examples = ["dismantle ui snapshot %TEMP%\\shots --lang de --theme dark"],
            Run = ctx => UI.UiSnapshot.Render(ctx.Args.Require("dir"), ctx.Args["lang"] ?? "en", string.Equals(ctx.Args["theme"], "dark", StringComparison.OrdinalIgnoreCase)),
        };
    }

    private static string? OutDir(CommandContext ctx) => ctx.Args["out"] is { } dir ? Path.GetFullPath(dir) : null;

    private static string RenderOcr(JsonElement e)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{e.Str("source")} · {e.Str("image")} · OCR {e.Str("language")} x{e.Str("scale")} · {e.Str("ocrMs")} ms · {e.Str("lines")} lines");
        foreach (var p in e.GetProperty("paragraphs").EnumerateArray())
        {
            sb.AppendLine($"  [{p.Str("index")}] {p.Str("rows")} rows, line height {p.Str("lineHeight")}, rect {p.Str("rect")}");
            foreach (var s in p.GetProperty("sentences").EnumerateArray()) sb.AppendLine($"      · {s.Str("text")}");
        }
        sb.AppendLine($"  at point {e.Str("point")}:");
        foreach (var sel in e.GetProperty("selections").EnumerateObject())
            sb.AppendLine($"    {sel.Name,-9} {(sel.Value.ValueKind == JsonValueKind.Null ? "(no text here)" : $"\"{sel.Value.Str("text")}\" → next: \"{sel.Value.Str("next")}\"")}");
        if (e.TryGetProperty("outputs", out var outputs) && outputs.GetArrayLength() > 0)
            sb.AppendLine("  files: " + string.Join(", ", outputs.EnumerateArray().Select(o => o.GetString())));
        return sb.ToString().TrimEnd();
    }

    // ---------------- Dziennik i awarie ----------------

    private static IEnumerable<CommandDef> Logs()
    {
        const string group = "Logs and crashes";
        yield return new CommandDef
        {
            Path = "logs path",
            Group = group,
            Summary = "Paths of the log files (human-readable .log and machine-readable .jsonl)",
            Run = _ => new { log = Util.AppPaths.LogFile, jsonl = Util.AppPaths.JsonLogFile, crashes = Util.AppPaths.CrashDirectory },
        };
        yield return new CommandDef
        {
            Path = "logs tail",
            Group = group,
            Summary = "Recent log entries with filters (level, category, code, time, text); --follow keeps watching",
            Details = "Reads dismantle.jsonl (also from crashed or closed apps). Every entry has the source location (file:line) that wrote it.",
            Options =
            [
                new OptDef { Name = "lines", Short = "n", Value = "count", Help = "How many entries (default 40)." },
                new OptDef { Name = "level", Value = "level", Help = "Minimum level.", Choices = ["trace", "debug", "info", "warn", "error", "fatal"] },
                new OptDef { Name = "cat", Value = "category", Help = "Only this category.", Choices = LogCat.All.ToArray() },
                new OptDef { Name = "code", Value = "code", Help = "Only entries with this error code, e.g. DSM4002." },
                new OptDef { Name = "since", Value = "time", Help = "Only newer: 10m, 2h, 1d or an ISO time." },
                new OptDef { Name = "grep", Value = "text", Help = "Only entries whose message, source or data contain this text." },
                new OptDef { Name = "follow", Short = "f", Help = "Keep printing new entries until Ctrl+C (text output)." },
            ],
            Examples = ["dismantle logs tail -n 20 --level warn", "dismantle logs tail --cat ocr --since 10m --json", "dismantle logs tail --code DSM9001"],
            Run = TailLogs,
            Text = e => string.Join(Environment.NewLine, e.GetProperty("entries").EnumerateArray().Select(FormatLogLine)),
        };
        yield return new CommandDef
        {
            Path = "logs level",
            Group = group,
            Summary = "Show or change the running app's log levels (until it restarts)",
            Target = Target.Instance,
            Args = [new ArgDef { Name = "level", Help = "trace, debug, info, warn, error, fatal or off.", Required = false, Choices = ["trace", "debug", "info", "warn", "error", "fatal", "off"] }],
            Options =
            [
                new OptDef { Name = "cat", Value = "category", Help = "Change only this category.", Choices = LogCat.All.ToArray() },
                new OptDef { Name = "reset", Help = "Remove all per-category levels." },
            ],
            Examples = ["dismantle logs level debug", "dismantle logs level trace --cat ocr", "dismantle logs level --reset"],
            Run = ctx =>
            {
                if (ctx.Args.Flag("reset")) LogSettings.Reset();
                if (ctx.Args["level"] is { } text)
                {
                    LogSettings.TryParseLevel(text, out var level);
                    if (ctx.Args["cat"] is { } cat) LogSettings.Set(cat.ToLowerInvariant(), level);
                    else LogSettings.SetDefault(level);
                    Log.Info(LogCat.App, "Log levels changed from the CLI", new { levels = LogSettings.Describe() });
                }
                return new { levels = LogSettings.Describe(), categories = LogCat.All };
            },
        };
        yield return new CommandDef
        {
            Path = "logs clear",
            Group = group,
            Summary = "Empty the log files (needs --yes)",
            Options = [new OptDef { Name = "yes", Help = "Confirm." }],
            Run = ctx =>
            {
                if (!ctx.Args.Flag("yes")) throw Fail.Because(ErrorCodes.ConfirmationRequired, "`dismantle logs clear` empties the log files.", hint: "Add --yes to confirm.");
                var cleared = new List<string>();
                foreach (var file in new[] { Util.AppPaths.LogFile, Util.AppPaths.JsonLogFile, Util.AppPaths.LogFile + ".1", Util.AppPaths.JsonLogFile + ".1" })
                {
                    if (!File.Exists(file)) continue;
                    using (new FileStream(file, FileMode.Truncate, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) { }
                    cleared.Add(file);
                }
                return new { cleared };
            },
        };
        yield return new CommandDef
        {
            Path = "crashes",
            Group = group,
            Summary = "List crash reports (newest first)",
            Run = _ =>
            {
                var dir = new DirectoryInfo(Util.AppPaths.CrashDirectory);
                if (!dir.Exists) return new List<object>();
                return dir.GetFiles("crash-*.json").OrderByDescending(f => f.Name).Select(f =>
                {
                    string? message = null, origin = null;
                    try
                    {
                        using var doc = JsonDocument.Parse(File.ReadAllText(f.FullName));
                        var error = doc.RootElement.GetProperty("error");
                        message = error.Str("message");
                        origin = error.TryGetProperty("cause", out var cause) ? cause.Str("origin") : null;
                    }
                    catch (Exception ex) { message = $"(unreadable: {ex.Message})"; }
                    return (object)new { id = Path.GetFileNameWithoutExtension(f.Name), time = f.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss"), message, origin };
                }).ToList();
            },
        };
        yield return new CommandDef
        {
            Path = "crashes show",
            Group = group,
            Summary = "Show a crash report (error, stack with file:line, environment, state, last log entries)",
            Args = [new ArgDef { Name = "id", Help = "Report id from `dismantle crashes`, or `latest`.", Required = false }],
            Run = ctx =>
            {
                var dir = new DirectoryInfo(Util.AppPaths.CrashDirectory);
                var files = dir.Exists ? dir.GetFiles("crash-*.json").OrderByDescending(f => f.Name).ToList() : [];
                var id = ctx.Args["id"] ?? "latest";
                var file = id.Equals("latest", StringComparison.OrdinalIgnoreCase) ? files.FirstOrDefault()
                    : files.FirstOrDefault(f => Path.GetFileNameWithoutExtension(f.Name).Equals(id, StringComparison.OrdinalIgnoreCase) || f.Name.Equals(id, StringComparison.OrdinalIgnoreCase));
                if (file is null)
                    throw Fail.Because(ErrorCodes.NotFound, files.Count == 0 ? "There are no crash reports." : $"No crash report \"{id}\".",
                        hint: files.Count == 0 ? null : $"Reports: {string.Join(", ", files.Take(5).Select(f => Path.GetFileNameWithoutExtension(f.Name)))}.");
                return JsonDocument.Parse(File.ReadAllText(file.FullName)).RootElement.Clone();
            },
            Text = RenderCrash,
        };
    }

    private static object TailLogs(CommandContext ctx)
    {
        int count = ctx.Args.Int("lines", 40, 1, 100_000);
        LogLevel min = LogLevel.Trace;
        if (ctx.Args["level"] is { } lvl) LogSettings.TryParseLevel(lvl, out min);
        var cat = ctx.Args["cat"];
        var code = ctx.Args["code"];
        var grep = ctx.Args["grep"];
        DateTimeOffset? since = ctx.Args["since"] is { } s ? ParseSince(ctx, s) : null;

        bool Match(LogLine l) =>
            l.ParsedLevel >= min
            && (cat is null || l.Cat.Equals(cat, StringComparison.OrdinalIgnoreCase))
            && (code is null || string.Equals(l.Code, code, StringComparison.OrdinalIgnoreCase))
            && (since is null || l.Time >= since)
            && (grep is null || l.Msg.Contains(grep, StringComparison.OrdinalIgnoreCase) || l.Src.Contains(grep, StringComparison.OrdinalIgnoreCase)
                || (l.Data?.GetRawText().Contains(grep, StringComparison.OrdinalIgnoreCase) ?? false));

        var entries = ReadLogLines().Where(Match).TakeLast(count).ToList();

        if (ctx.Args.Flag("follow"))
        {
            foreach (var e in entries) CliOutput.Out.WriteLine(FormatLogLine(JsonSerializer.SerializeToElement(e, Json.Lines)));
            CliOutput.Out.Flush();
            long position = File.Exists(Util.AppPaths.JsonLogFile) ? new FileInfo(Util.AppPaths.JsonLogFile).Length : 0;
            while (true)
            {
                Thread.Sleep(400);
                if (!File.Exists(Util.AppPaths.JsonLogFile)) continue;
                var length = new FileInfo(Util.AppPaths.JsonLogFile).Length;
                if (length < position) position = 0; // plik przewinięty
                if (length == position) continue;
                using var stream = new FileStream(Util.AppPaths.JsonLogFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                stream.Seek(position, SeekOrigin.Begin);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                string? line;
                while ((line = reader.ReadLine()) is not null)
                    if (JsonFormat.Parse(line) is { } l && Match(l))
                        CliOutput.Out.WriteLine(FormatLogLine(JsonSerializer.SerializeToElement(l, Json.Lines)));
                CliOutput.Out.Flush();
                position = length;
            }
        }

        return new { file = Util.AppPaths.JsonLogFile, count = entries.Count, entries };
    }

    private static IEnumerable<LogLine> ReadLogLines()
    {
        foreach (var file in new[] { Util.AppPaths.JsonLogFile + ".1", Util.AppPaths.JsonLogFile })
        {
            if (!File.Exists(file)) continue;
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            string? line;
            while ((line = reader.ReadLine()) is not null)
                if (JsonFormat.Parse(line) is { } entry) yield return entry;
        }
    }

    private static DateTimeOffset ParseSince(CommandContext ctx, string text)
    {
        var t = text.Trim().ToLowerInvariant();
        if (t.Length > 1 && double.TryParse(t[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var n))
        {
            var span = t[^1] switch { 's' => TimeSpan.FromSeconds(n), 'm' => TimeSpan.FromMinutes(n), 'h' => TimeSpan.FromHours(n), 'd' => TimeSpan.FromDays(n), _ => (TimeSpan?)null };
            if (span is { } s) return DateTimeOffset.Now - s;
        }
        if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var time)) return time;
        throw ctx.Args.Invalid("since", text, "Expected a duration like 30s, 10m, 2h, 1d or an ISO time like 2026-12-10T16:00.");
    }

    private static string FormatLogLine(JsonElement e)
    {
        var line = JsonSerializer.Deserialize<LogLine>(e.GetRawText(), Json.Lines);
        return line is null ? e.GetRawText() : TextFormat.Entry(line.ToEntry());
    }

    private static string RenderCrash(JsonElement e)
    {
        var sb = new StringBuilder();
        var error = e.GetProperty("error");
        sb.AppendLine($"Crash at {e.Str("time")} in {e.Str("where")} (thread {e.Str("thread")}) · Dismantle {e.Str("version")} {e.Str("build")}");
        sb.AppendLine($"error {error.Str("code")} {error.Str("name")}: {error.Str("message")}");
        if (error.TryGetProperty("hint", out var hint)) sb.AppendLine($"  hint: {TextRender.Scalar(hint)}");
        if (error.TryGetProperty("cause", out var cause))
        {
            var info = JsonSerializer.Deserialize<ExceptionInfo>(cause.GetRawText(), Json.Lines);
            if (info is not null) sb.AppendLine(info.Format("  ", 25));
        }
        if (e.TryGetProperty("recentLog", out var log))
        {
            sb.AppendLine("last log entries:");
            foreach (var entry in log.EnumerateArray().TakeLast(15)) sb.AppendLine("  " + FormatLogLine(entry).Replace("\n", "\n  "));
        }
        return sb.ToString().TrimEnd();
    }

    // ---------------- Narzędzia deweloperskie ----------------

    /// <summary>Arkusz podglądu logo: każdy rozmiar, włączone i wyłączone, na ciemnym i jasnym tle.</summary>
    private static void WriteIconPreview(string path)
    {
        int[] sizes = [16, 20, 22, 24, 26, 28, 32, 40, 48, 64, 128, 256];
        int pad = 16, width = sizes.Sum() + pad * (sizes.Length + 1), row = 256 + pad * 2;
        using var sheet = new System.Drawing.Bitmap(width, row * 3);
        using (var g = System.Drawing.Graphics.FromImage(sheet))
        {
            var backgrounds = new[] { System.Drawing.Color.FromArgb(0x20, 0x20, 0x20), System.Drawing.Color.FromArgb(0xF3, 0xF3, 0xF3), System.Drawing.Color.FromArgb(0x20, 0x20, 0x20) };
            for (int r = 0; r < 3; r++)
            {
                using var brush = new System.Drawing.SolidBrush(backgrounds[r]);
                g.FillRectangle(brush, 0, r * row, width, row);
                int x = pad;
                foreach (var size in sizes)
                {
                    using var icon = UI.IconFactory.Draw(size, enabled: r < 2);
                    g.DrawImageUnscaled(icon, x, r * row + (row - size) / 2);
                    x += size + pad;
                }
            }
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        sheet.Save(path, System.Drawing.Imaging.ImageFormat.Png);
    }

    private static IEnumerable<CommandDef> DevTools()
    {
        const string group = "Developer";
        yield return new CommandDef
        {
            Path = "dev icon",
            Group = group,
            Summary = "Write the app icon (.ico with 9 sizes) from the logo drawing code, optionally with a preview sheet",
            Details = "The logo is drawn by UI/IconFactory.cs (also used for the tray icon). Run this after changing it and commit Assets/Dismantle.ico.",
            DevOnly = true,
            Args = [new ArgDef { Name = "ico", Help = "Output .ico file, e.g. src/Dismantle/Assets/Dismantle.ico." }],
            Options = [new OptDef { Name = "preview", Value = "png", Help = "Also write a PNG with every size, on and off, on dark and light backgrounds." }],
            Examples = ["dismantle --dev dev icon src/Dismantle/Assets/Dismantle.ico --preview %TEMP%\\icon-preview.png"],
            Run = ctx =>
            {
                var ico = Path.GetFullPath(ctx.Args.Require("ico"));
                Directory.CreateDirectory(Path.GetDirectoryName(ico)!);
                UI.IconFactory.WriteIco(ico);
                string? preview = ctx.Args["preview"] is { } p ? Path.GetFullPath(p) : null;
                if (preview is not null) WriteIconPreview(preview);
                return new { ico, sizes = UI.IconFactory.IcoSizes, bytes = new FileInfo(ico).Length, preview };
            },
        };
        yield return new CommandDef
        {
            Path = "dev bench",
            Group = group,
            Summary = "Measure how long the profile preview in Settings takes to draw one frame, for each default profile",
            Details = "Draws offscreen, nothing appears on the screen. dimMs = the per-pixel dimming, frameMs = the whole preview frame (OnRender, without the GPU). Every slider move and every mouse move over the preview costs one frame; above ~12 ms the window starts to stutter.",
            DevOnly = true,
            Options = [new OptDef { Name = "frames", Value = "n", Help = "Frames per measurement (default 30)." }],
            Examples = ["dismantle --dev dev bench --frames 60"],
            Run = ctx =>
            {
                int frames = ctx.Args.Int("frames", 30, 1, 1000);
                UI.WpfHost.Ensure();
                var rows = new List<object>();
                foreach (var (w, h, scale) in new[] { (560.0, 210.0, 1.0), (900.0, 210.0, 1.5) })
                {
                    foreach (var profile in Config.AppConfig.CreateDefaultProfiles())
                    {
                        var preview = new UI.Controls.ProfilePreview { Profile = profile };
                        preview.Measure(new System.Windows.Size(w, h));
                        preview.Arrange(new System.Windows.Rect(0, 0, w, h));
                        var (dim, frame) = preview.Benchmark(scale, frames);
                        rows.Add(new { profile = profile.Name, size = $"{w}x{h} @{scale * 100:0}%", dimMs = Math.Round(dim, 2), frameMs = Math.Round(frame, 2) });
                    }
                }
                return rows;
            },
        };
        yield return new CommandDef
        {
            Path = "dev uia",
            Group = group,
            Summary = "Check the element chain with and without the UI Automation cache on a test window off screen, and time both",
            Details = "Starts a second process with its own window outside the visible screen for a few seconds (like a real program under the mouse, every query crosses processes), so nothing appears and no other program is read. The chains must be the same; the cached one asks once per element instead of four or five times.",
            DevOnly = true,
            Options =
            [
                new OptDef { Name = "rounds", Value = "n", Help = "Chains per measurement (default 50)." },
                new OptDef { Name = "serve", Help = "Internal: only open the test window and print its handle (the measuring process starts this)." },
            ],
            Examples = ["dismantle --dev dev uia --rounds 100"],
            Run = ctx => ctx.Args.Flag("serve")
                ? Element.ElementDiagnostics.ServeTestWindow()
                : Element.ElementDiagnostics.CompareCache(ctx.Args.Int("rounds", 50, 1, 2000)),
        };
        yield return new CommandDef
        {
            Path = "dev throw",
            Group = group,
            Summary = "Raise a test error in the running app to check logging, fail-fast and crash reports",
            Details = "`unexpected` goes through Diag.Unexpected (dev mode: crash + report), `assert` fails an assertion, `crash` throws on the UI thread, `background` throws on a pool thread.",
            Target = Target.Instance,
            DevOnly = true,
            Args = [new ArgDef { Name = "kind", Help = "What to raise.", Required = false, Choices = ["unexpected", "assert", "crash", "background"] }],
            Run = ctx =>
            {
                var app = ctx.RequireApp();
                var kind = ctx.Args["kind"]?.ToLowerInvariant() ?? "unexpected";
                Log.Warn(LogCat.Dev, $"Test error requested from the CLI: {kind}");
                void Raise()
                {
                    switch (kind)
                    {
                        case "assert":
                            Diag.Assert(1 + 1 == 3, "test assertion from `dismantle dev throw assert`");
                            break;
                        case "crash":
                            throw new InvalidOperationException("Test crash from `dismantle dev throw crash`.");
                        case "background":
                            ThreadPool.QueueUserWorkItem(_ => throw new InvalidOperationException("Test crash on a pool thread from `dismantle dev throw background`."));
                            break;
                        default:
                            try { throw new InvalidOperationException("Test exception from `dismantle dev throw`."); }
                            catch (Exception ex) { Diag.Unexpected(ex, LogCat.Dev, "running the test error from the CLI"); }
                            break;
                    }
                }
                // Po odpowiedzi do CLI - żeby wynik komendy zdążył wrócić.
                var timer = new System.Windows.Forms.Timer { Interval = 300 };
                timer.Tick += (_, _) =>
                {
                    timer.Dispose();
                    Raise();
                };
                timer.Start();
                return new { scheduled = kind, strict = Dev.Strict, note = Dev.Strict ? "Strict mode: the app will crash and write a crash report (`dismantle crashes show latest`)." : "Lenient mode: the error is only logged (`dismantle logs tail -n 5`)." };
            },
        };
    }
}
