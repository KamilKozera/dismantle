using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Dismantle.Config;
using Dismantle.Core;
using Dismantle.Diagnostics;

namespace Dismantle.Cli;

/// <summary>
/// Rejestr wszystkich komend CLI. Komendy są pogrupowane w plikach Commands.*.cs; każda ma opis, argumenty,
/// przykłady i obsługę. Lista jest też dostępna maszynowo: `dismantle commands --json`.
/// </summary>
internal static partial class Commands
{
    private static readonly Lazy<IReadOnlyList<CommandDef>> s_all = new(() =>
    {
        var list = new List<CommandDef>();
        list.AddRange(General());
        list.AddRange(Instance());
        list.AddRange(Control());
        list.AddRange(Profiles());
        list.AddRange(Settings());
        list.AddRange(TextAndElements());
        list.AddRange(Logs());
        list.AddRange(DevTools());
        var duplicate = list.GroupBy(c => c.Path).FirstOrDefault(g => g.Count() > 1);
        Diag.Assert(duplicate is null, $"duplicate command \"{duplicate?.Key}\"");
        return list;
    });

    public static IReadOnlyList<CommandDef> All => s_all.Value;

    /// <summary>Komendy do pomocy i `commands`: bez wewnętrznych (`_…`), deweloperskie tylko w trybie deweloperskim.</summary>
    public static IEnumerable<CommandDef> Visible => All.Where(c => !c.Path.StartsWith('_') && (!c.DevOnly || Dev.Enabled));

    public static CommandDef? Find(string path) =>
        All.FirstOrDefault(c => c.Path.Equals(path.Trim(), StringComparison.OrdinalIgnoreCase));

    // ---------------- Ogólne ----------------

    private static IEnumerable<CommandDef> General()
    {
        const string group = "General";
        yield return new CommandDef
        {
            Path = "help",
            Group = group,
            Summary = "Show help for all commands or for one command",
            Args = [new ArgDef { Name = "command", Help = "Command (or group) to explain, e.g. `profile set`.", Required = false, Variadic = true }],
            Examples = ["dismantle help", "dismantle help profile set", "dismantle help ocr"],
            Run = ctx => Help.Overview(),
            Text = e => e.GetString() ?? string.Empty,
        };
        yield return new CommandDef
        {
            Path = "version",
            Group = group,
            Summary = "Version, build, runtime and paths",
            Run = _ => new
            {
                version = BuildInfo.Version,
                commit = BuildInfo.Commit,
                build = Dev.DebugBuild ? "Debug" : "Release",
                runtime = RuntimeInformation.FrameworkDescription,
                os = RuntimeInformation.OSDescription,
                executable = Environment.ProcessPath,
                settingsFolder = Util.AppPaths.Directory,
                devMode = Dev.Describe(),
            },
        };
        yield return new CommandDef
        {
            Path = "commands",
            Group = group,
            Summary = "List every command with arguments and options (use --json for a machine-readable schema)",
            Details = "The JSON form is meant for tools and AI agents: command paths, where they run (local, instance, hybrid), arguments, options, choices and examples.",
            Examples = ["dismantle commands --json"],
            Run = _ => Visible.Select(Help.Describe).ToList(),
            Text = e => string.Join(Environment.NewLine, e.EnumerateArray().Select(c => $"{c.Str("usage"),-70} {c.Str("summary")}")),
        };
        yield return new CommandDef
        {
            Path = "errors",
            Group = group,
            Summary = "List all error codes, or explain one (e.g. DSM4001)",
            Args = [new ArgDef { Name = "code", Help = "Error code or name, e.g. DSM3005 or ProfileNotFound.", Required = false }],
            Examples = ["dismantle errors", "dismantle errors DSM4001"],
            Run = ctx =>
            {
                if (ctx.Args["code"] is { } code)
                {
                    var e = ErrorCode.Find(code) ?? throw Fail.Because(ErrorCodes.InvalidArgument, $"Unknown error code \"{code}\".",
                        hint: "Run `dismantle errors` for the list." + ConfigSchema.DidYouMean(code, ErrorCode.All.Select(x => x.Id)));
                    return new { code = e.Id, name = e.Name, area = e.Area, exitCode = e.ExitCode, summary = e.Summary, hint = e.Hint, grep = $"rg \"{e.Id}|ErrorCodes.{e.Name}\" src" };
                }
                return ErrorCode.All.Select(e => new { code = e.Id, name = e.Name, area = e.Area, exit = e.ExitCode, summary = e.Summary }).ToList();
            },
        };
        yield return new CommandDef
        {
            Path = "monitors",
            Group = group,
            Summary = "Monitors as Dismantle sees them (bounds in physical pixels, DPI, scale)",
            Run = _ => Monitors.GetAll().Select((m, i) => new
            {
                index = i + 1,
                primary = m.IsPrimary,
                bounds = $"{m.Bounds.Left:0},{m.Bounds.Top:0},{m.Bounds.Right:0},{m.Bounds.Bottom:0}",
                size = $"{m.Bounds.Width:0}x{m.Bounds.Height:0}",
                workArea = $"{m.WorkArea.Left:0},{m.WorkArea.Top:0},{m.WorkArea.Right:0},{m.WorkArea.Bottom:0}",
                dpi = m.Dpi,
                scale = $"{m.Scale * 100:0}%",
            }).ToList(),
        };
        yield return new CommandDef
        {
            Path = "doctor",
            Group = group,
            Summary = "Check the environment: Windows, OCR, GPU, monitors, hooks, settings, the running app, logs",
            Details = "Each check reports ok, warn or fail with a hint. Exit code 0 when nothing failed, 6 when something essential is missing.",
            Run = Doctor.Run,
            Text = Doctor.Render,
        };
        yield return new CommandDef
        {
            Path = "selftest",
            Group = group,
            Summary = "Run built-in consistency tests (translations, settings, sentence splitting, error catalog, stack traces)",
            Details = "Fast checks that need no screen, OCR or running app - run them after changing code. Exit code 10 if any test fails.",
            Run = SelfTest.Run,
            Text = SelfTest.Render,
        };
    }

    // ---------------- Wspólne pomocnicze ----------------

    /// <summary>Profil po numerze (1…N), nazwie albo jednoznacznym początku nazwy; null = aktywny.</summary>
    internal static Profile ResolveProfile(CommandContext ctx, string? reference)
    {
        var cfg = ctx.Store.Config;
        if (string.IsNullOrWhiteSpace(reference))
            return ctx.Live ? ctx.App!.Controller.Profile : cfg.GetActiveProfile();

        var r = reference.Trim();
        if (int.TryParse(r, out var number))
        {
            if (number >= 1 && number <= cfg.Profiles.Count) return cfg.Profiles[number - 1];
            throw Fail.Because(ErrorCodes.ProfileNotFound, $"There is no profile number {number}; profiles are numbered 1-{cfg.Profiles.Count}.",
                hint: $"Profiles: {ListProfiles(cfg)}.", data: new { reference = r, count = cfg.Profiles.Count });
        }
        var exact = cfg.Profiles.FirstOrDefault(p => p.Name.Equals(r, StringComparison.OrdinalIgnoreCase));
        if (exact is not null) return exact;
        var prefix = cfg.Profiles.Where(p => p.Name.StartsWith(r, StringComparison.OrdinalIgnoreCase)).ToList();
        if (prefix.Count == 1) return prefix[0];
        if (prefix.Count > 1)
            throw Fail.Because(ErrorCodes.ProfileNotFound, $"\"{r}\" matches {prefix.Count} profiles: {string.Join(", ", prefix.Select(p => $"\"{p.Name}\""))}.",
                hint: "Use the profile number or the full name.", data: new { reference = r });
        throw Fail.Because(ErrorCodes.ProfileNotFound, $"Profile \"{r}\" does not exist.{ConfigSchema.DidYouMean(r, cfg.Profiles.Select(p => p.Name))}",
            hint: $"Profiles: {ListProfiles(cfg)}. Refer to them by number or name.", data: new { reference = r });
    }

    internal static string ListProfiles(AppConfig cfg) =>
        string.Join(", ", cfg.Profiles.Select((p, i) => $"{i + 1} \"{p.Name}\""));

    internal static object ProfileSummary(AppConfig cfg, Profile p, Profile? active) => new
    {
        number = cfg.Profiles.IndexOf(p) + 1,
        name = p.Name,
        mode = FieldDef.Camel(p.Mode.ToString()),
        unit = p.Mode == FocusMode.Text ? FieldDef.Camel(p.TextUnit.ToString()) : null,
        active = ReferenceEquals(p, active),
        shortcut = cfg.Profiles.IndexOf(p) < 9 ? $"{Input.DismantleKeyHandler.KeyDisplayName(cfg.DismantleKey)}+{cfg.Profiles.IndexOf(p) + 1}" : null,
    };

    internal static Dictionary<string, object?> ProfileDetails(AppConfig cfg, Profile p, Profile? active)
    {
        var d = new Dictionary<string, object?>
        {
            ["number"] = cfg.Profiles.IndexOf(p) + 1,
            ["active"] = ReferenceEquals(p, active),
        };
        foreach (var f in ConfigSchema.ProfileFields)
        {
            var value = f.Get(p);
            d[f.Name] = value is Enum e ? FieldDef.Camel(e.ToString()) : value;
        }
        return d;
    }

    /// <summary>Wymaga trybu tekstu/elementu z widocznym przyciemnieniem - inaczej opisowy błąd InvalidState.</summary>
    internal static void RequirePointerMode(DismantleApp app, string command, bool elementOnly = false)
    {
        var c = app.Controller;
        bool ok = elementOnly ? c.IsElementModeVisible : c.IsTextModeVisible || c.IsElementModeVisible;
        if (ok) return;
        var needed = elementOnly ? "element mode" : "text or element mode";
        var steps = new List<string>();
        if (elementOnly ? c.Mode != FocusMode.Element : c.Mode is not (FocusMode.Text or FocusMode.Element))
            steps.Add(elementOnly ? "`dismantle mode element`" : "`dismantle mode text` (or `mode element`)");
        if (!c.EffectiveVisible) steps.Add("`dismantle on`");
        throw Fail.Because(ErrorCodes.InvalidState,
            $"`dismantle {command}` works only in {needed} while dimming is visible. Now: mode {FieldDef.Camel(c.Mode.ToString())}, dimming {(c.EffectiveVisible ? "visible" : "off")}.",
            hint: steps.Count == 0 ? null : $"Run {string.Join(" and ", steps)} first.",
            data: new { mode = FieldDef.Camel(c.Mode.ToString()), visible = c.EffectiveVisible });
    }

    internal static string Lines(params string?[] lines) => string.Join(Environment.NewLine, lines.Where(l => l is not null));

    internal static string Mark(bool value) => value ? "yes" : "no";
}
