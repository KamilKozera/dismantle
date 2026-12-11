using System.IO;
using System.Text.Json;
using Dismantle.Config;
using Dismantle.Diagnostics;
using Dismantle.Input;
using Dismantle.Localization;

namespace Dismantle.Cli;

internal static partial class Commands
{
    // ---------------- Profile ----------------

    private static IEnumerable<CommandDef> Profiles()
    {
        const string group = "Profiles";
        var profileOption = new OptDef { Name = "profile", Short = "p", Value = "ref", Help = "Profile number (1…) or name; default: the active profile." };

        yield return new CommandDef
        {
            Path = "profile list",
            Group = group,
            Summary = "List profiles with their numbers, modes and shortcuts",
            Target = Target.Hybrid,
            Run = ctx =>
            {
                var cfg = ctx.Store.Config;
                var active = ctx.Live ? ctx.App!.Controller.Profile : cfg.GetActiveProfile();
                return cfg.Profiles.Select(p => ProfileSummary(cfg, p, active)).ToList();
            },
        };
        yield return new CommandDef
        {
            Path = "profile show",
            Group = group,
            Summary = "Show every field of a profile (default: the active one)",
            Target = Target.Hybrid,
            Args = [new ArgDef { Name = "ref", Help = "Profile number or name.", Required = false }],
            Run = ctx =>
            {
                var cfg = ctx.Store.Config;
                var active = ctx.Live ? ctx.App!.Controller.Profile : cfg.GetActiveProfile();
                return ProfileDetails(cfg, ResolveProfile(ctx, ctx.Args["ref"]), active);
            },
        };
        yield return new CommandDef
        {
            Path = "profile select",
            Group = group,
            Summary = "Make a profile active (in the running app also turns dimming on, like Dismantle key + number)",
            Target = Target.Hybrid,
            Args = [new ArgDef { Name = "ref", Help = "Profile number or name." }],
            Options = [new OptDef { Name = "keep-off", Help = "Do not turn dimming on." }],
            Examples = ["dismantle profile select 2", "dismantle profile select \"Reading ruler\""],
            Run = ctx =>
            {
                var cfg = ctx.Store.Config;
                var profile = ResolveProfile(ctx, ctx.Args.Require("ref"));
                if (ctx.Live)
                {
                    var app = ctx.App!;
                    if (ctx.Args.Flag("keep-off")) app.Controller.SelectProfile(profile, enable: false);
                    else app.Act(DismantleAction.Profile, cfg.Profiles.IndexOf(profile));
                    ctx.Commit();
                }
                else
                {
                    cfg.ActiveProfile = profile.Name;
                    ctx.Commit();
                }
                return ProfileSummary(cfg, profile, profile);
            },
        };
        yield return new CommandDef
        {
            Path = "profile set",
            Group = group,
            Summary = "Set one field of a profile (validated; `dismantle config schema` lists fields and ranges)",
            Target = Target.Hybrid,
            Args =
            [
                new ArgDef { Name = "field", Help = "Field name or alias, e.g. width, opacity, mode, unit, color, radius, feather, glow." },
                new ArgDef { Name = "value", Help = "New value; numbers accept 0.75 or 75% for 0-1 fields and 70ms for seconds." },
            ],
            Options = [profileOption],
            Examples = ["dismantle profile set opacity 80%", "dismantle profile set width 900 --profile 1", "dismantle profile set mode text --profile \"Reading ruler\""],
            Run = ctx =>
            {
                var field = ProfileField(ctx.Args.Require("field"));
                var profile = ResolveProfile(ctx, ctx.Args["profile"]);
                var old = field.Get(profile);
                var value = field.Parse(ctx.Args.Require("value"));
                if (field.Name == "name") CheckNameFree(ctx.Store.Config, (string)value, profile);
                bool active = ctx.Store.Config.ActiveProfile == profile.Name;
                field.Set(profile, value);
                if (field.Name == "name" && active) ctx.Store.Config.ActiveProfile = profile.Name;
                ctx.Commit();
                return new { profile = profile.Name, field = field.Name, old = field.Format(old), value = field.Format(field.Get(profile)) };
            },
        };
        yield return new CommandDef
        {
            Path = "profile add",
            Group = group,
            Summary = "Add a profile (from defaults, or as a copy of another profile)",
            Target = Target.Hybrid,
            Args = [new ArgDef { Name = "name", Help = "Name of the new profile (unique)." }],
            Options =
            [
                new OptDef { Name = "mode", Value = "mode", Help = "Mode of the new profile.", Choices = ["spotlight", "ruler", "text", "element", "activeWindow"] },
                new OptDef { Name = "copy-of", Value = "ref", Help = "Start as a copy of this profile." },
                new OptDef { Name = "select", Help = "Make it the active profile." },
            ],
            Examples = ["dismantle profile add \"Exam\" --mode text --select", "dismantle profile add \"Big box\" --copy-of 1"],
            Run = ctx =>
            {
                var cfg = ctx.Store.Config;
                var name = ctx.Args.Require("name").Trim();
                CheckNameFree(cfg, name, null);
                var profile = ctx.Args["copy-of"] is { } source ? ResolveProfile(ctx, source).Clone() : new Profile();
                profile.Name = name;
                if (ctx.Args.Has("mode")) profile.Mode = ctx.Args.Enum("mode", FocusMode.Spotlight);
                cfg.Profiles.Add(profile);
                if (ctx.Args.Flag("select")) cfg.ActiveProfile = profile.Name;
                ctx.Commit();
                return ProfileSummary(cfg, profile, ctx.Live ? ctx.App!.Controller.Profile : cfg.GetActiveProfile());
            },
        };
        yield return new CommandDef
        {
            Path = "profile rename",
            Group = group,
            Summary = "Rename a profile",
            Target = Target.Hybrid,
            Args = [new ArgDef { Name = "ref", Help = "Profile number or name." }, new ArgDef { Name = "name", Help = "New name." }],
            Run = ctx =>
            {
                var cfg = ctx.Store.Config;
                var profile = ResolveProfile(ctx, ctx.Args.Require("ref"));
                var name = ctx.Args.Require("name").Trim();
                CheckNameFree(cfg, name, profile);
                var old = profile.Name;
                bool active = cfg.ActiveProfile == old;
                profile.Name = name;
                if (active) cfg.ActiveProfile = name;
                ctx.Commit();
                return new { old, name };
            },
        };
        yield return new CommandDef
        {
            Path = "profile delete",
            Group = group,
            Summary = "Delete a profile (the last one cannot be deleted)",
            Target = Target.Hybrid,
            Args = [new ArgDef { Name = "ref", Help = "Profile number or name." }],
            Run = ctx =>
            {
                var cfg = ctx.Store.Config;
                var profile = ResolveProfile(ctx, ctx.Args.Require("ref"));
                if (cfg.Profiles.Count <= 1)
                    throw Fail.Because(ErrorCodes.LastProfile, $"\"{profile.Name}\" is the only profile; it cannot be deleted.");
                int index = cfg.Profiles.IndexOf(profile);
                cfg.Profiles.Remove(profile);
                if (cfg.ActiveProfile == profile.Name) cfg.ActiveProfile = cfg.Profiles[Math.Clamp(index - 1, 0, cfg.Profiles.Count - 1)].Name;
                ctx.Commit();
                return new { deleted = profile.Name, active = cfg.ActiveProfile, remaining = cfg.Profiles.Count };
            },
        };
        yield return new CommandDef
        {
            Path = "profile move",
            Group = group,
            Summary = "Move a profile to another position (positions are the Dismantle key + number shortcuts)",
            Target = Target.Hybrid,
            Args = [new ArgDef { Name = "ref", Help = "Profile number or name." }, new ArgDef { Name = "position", Help = "New position, 1…N." }],
            Run = ctx =>
            {
                var cfg = ctx.Store.Config;
                var profile = ResolveProfile(ctx, ctx.Args.Require("ref"));
                int position = ctx.Args.Int("position", 1, 1, cfg.Profiles.Count);
                cfg.Profiles.Remove(profile);
                cfg.Profiles.Insert(position - 1, profile);
                ctx.Commit();
                var active = ctx.Live ? ctx.App!.Controller.Profile : cfg.GetActiveProfile();
                return cfg.Profiles.Select(p => ProfileSummary(cfg, p, active)).ToList();
            },
        };
    }

    private static FieldDef ProfileField(string name) =>
        ConfigSchema.FindProfileField(name) ?? throw Fail.Because(ErrorCodes.UnknownSetting,
            $"Unknown profile field \"{name}\".{ConfigSchema.DidYouMean(name, ConfigSchema.ProfileFields.SelectMany(f => f.Aliases.Append(f.Name)))}",
            hint: $"Fields: {string.Join(", ", ConfigSchema.ProfileFields.Select(f => f.Name))}. `dismantle config schema` describes them.",
            data: new { field = name });

    private static void CheckNameFree(AppConfig cfg, string name, Profile? except)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw Fail.Because(ErrorCodes.InvalidArgument, "A profile name cannot be empty.");
        var other = cfg.Profiles.FirstOrDefault(p => !ReferenceEquals(p, except) && p.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));
        if (other is not null)
            throw Fail.Because(ErrorCodes.ProfileNameTaken, $"Profile {cfg.Profiles.IndexOf(other) + 1} is already called \"{other.Name}\".",
                data: new { name });
    }

    // ---------------- Ustawienia ----------------

    private static IEnumerable<CommandDef> Settings()
    {
        const string group = "Settings";
        yield return new CommandDef
        {
            Path = "config path",
            Group = group,
            Summary = "Where the settings, logs and crash reports are",
            Run = _ => new
            {
                folder = Util.AppPaths.Directory,
                config = Util.AppPaths.Config,
                log = Util.AppPaths.LogFile,
                jsonLog = Util.AppPaths.JsonLogFile,
                crashes = Util.AppPaths.CrashDirectory,
                isDefaultFolder = Util.AppPaths.IsDefault,
                configExists = File.Exists(Util.AppPaths.Config),
            },
        };
        yield return new CommandDef
        {
            Path = "config show",
            Group = group,
            Summary = "The whole configuration as JSON (as in config.json)",
            Target = Target.Hybrid,
            Run = ctx => JsonDocument.Parse(ctx.Store.Serialize()).RootElement.Clone(),
            Text = e => JsonSerializer.Serialize(e, Json.Indented),
        };
        yield return new CommandDef
        {
            Path = "config get",
            Group = group,
            Summary = "Read one setting (general setting, or profile.<field> of the active profile)",
            Target = Target.Hybrid,
            Args = [new ArgDef { Name = "key", Help = "Setting name or alias (language, key, fadeMs …) or profile.<field> (profile.width)." }],
            Examples = ["dismantle config get language", "dismantle config get profile.opacity"],
            Run = ctx =>
            {
                var (field, owner, label) = ResolveSetting(ctx, ctx.Args.Require("key"));
                return new { key = label, value = field.Format(field.Get(owner)), accepts = field.Accepts, description = field.Description };
            },
        };
        yield return new CommandDef
        {
            Path = "config set",
            Group = group,
            Summary = "Change one setting (validated, applied immediately in the running app)",
            Target = Target.Hybrid,
            Args = [new ArgDef { Name = "key", Help = "Setting name or profile.<field>." }, new ArgDef { Name = "value", Help = "New value." }],
            Examples = ["dismantle config set language pl", "dismantle config set fadeMs 0", "dismantle config set profile.width 900"],
            Run = ctx =>
            {
                var (field, owner, label) = ResolveSetting(ctx, ctx.Args.Require("key"));
                if (field.ReadOnly) throw Fail.Because(ErrorCodes.InvalidArgument, $"{field.Name} is set by Dismantle and cannot be changed.");
                var old = field.Get(owner);
                var value = field.Parse(ctx.Args.Require("value"));
                if (field.Name == "activeProfile")
                {
                    var profile = ResolveProfile(ctx, (string)value);
                    value = profile.Name;
                }
                field.Set(owner, value);
                ctx.Commit();
                return new { key = label, old = field.Format(old), value = field.Format(field.Get(owner)) };
            },
        };
        yield return new CommandDef
        {
            Path = "config schema",
            Group = group,
            Summary = "Every setting and profile field: type, accepted values, unit, aliases, description",
            Run = _ => ConfigSchema.Describe(),
            Text = e => Lines(
                "General settings (dismantle config set <name> <value>):",
                TextRender.Table(e.GetProperty("general"), 70),
                string.Empty,
                "Profile fields (dismantle profile set <name> <value> [--profile ref]):",
                TextRender.Table(e.GetProperty("profile"), 70)),
        };
        yield return new CommandDef
        {
            Path = "config validate",
            Group = group,
            Summary = "Check config.json (or another file) - every problem with JSON path, line, column and a fix",
            Details = "Exit code 0 when valid (warnings allowed), 5 when there are errors. Works without the app.",
            Options = [new OptDef { Name = "file", Value = "path", Help = "File to check instead of the current config.json." }],
            Run = ctx =>
            {
                var path = ctx.Args["file"] is { } f ? Path.GetFullPath(f) : Util.AppPaths.Config;
                if (!File.Exists(path))
                    throw Fail.Because(ErrorCodes.NotFound, $"File not found: {path}", hint: "Without --file the CLI checks the current config.json (`dismantle config path`).", data: new { file = path });
                var validation = ConfigValidator.Validate(File.ReadAllText(path));
                if (!validation.IsValid) ctx.ExitCode = ExitCodes.InvalidData;
                return new
                {
                    file = path,
                    valid = validation.IsValid,
                    errors = validation.Errors,
                    warnings = validation.Warnings,
                    issues = validation.Issues,
                };
            },
            Text = e =>
            {
                var issues = e.GetProperty("issues").EnumerateArray().ToList();
                var head = $"{e.Str("file")}: {(e.GetProperty("valid").GetBoolean() ? "valid" : "INVALID")} ({e.Str("errors")} errors, {e.Str("warnings")} warnings)";
                return Lines([head, .. issues.Select(i =>
                    $"  {i.Str("severity")} {i.Str("code")} {i.Str("path")} (line {i.Str("line")}, col {i.Str("column")}): {i.Str("message")}" +
                    (i.TryGetProperty("hint", out var h) ? $"{Environment.NewLine}      hint: {TextRender.Scalar(h)}" : string.Empty))]);
            },
        };
        yield return new CommandDef
        {
            Path = "config reload",
            Group = group,
            Summary = "Make the running app read config.json now (after editing the file); reports problems",
            Target = Target.Instance,
            Run = ctx =>
            {
                var validation = ctx.RequireApp().ReloadConfig();
                if (!validation.IsValid)
                    throw Fail.Because(ErrorCodes.ConfigSyntax, $"config.json was not reloaded: {ConfigValidator.Summarize(validation)}",
                        data: new { issues = validation.Issues });
                return new { reloaded = true, warnings = validation.Warnings, issues = validation.Issues };
            },
        };
        yield return new CommandDef
        {
            Path = "config reset",
            Group = group,
            Summary = "Restore default profiles and settings (keeps language and OCR language); needs --yes",
            Target = Target.Hybrid,
            Options = [new OptDef { Name = "yes", Help = "Confirm: the current profiles will be replaced." }],
            Run = ctx =>
            {
                if (!ctx.Args.Flag("yes"))
                    throw Fail.Because(ErrorCodes.ConfirmationRequired, "`dismantle config reset` replaces all profiles with the defaults.",
                        hint: "Add --yes to confirm. `dismantle config show > backup.json` keeps a copy first.");
                var old = ctx.Store.Config;
                var cfg = AppConfig.CreateDefault();
                cfg.Language = old.Language;
                cfg.OcrLanguage = old.OcrLanguage;
                cfg.TourCompleted = old.TourCompleted;
                cfg.DismantleKey = old.DismantleKey;
                ctx.Store.Replace(cfg);
                if (ctx.Live) ctx.Commit();
                return new { reset = true, profiles = cfg.Profiles.Count };
            },
        };
        yield return new CommandDef
        {
            Path = "language",
            Group = group,
            Summary = "Show or change the UI language (auto, en, pl, de, fr, es, it, ru)",
            Target = Target.Hybrid,
            Args = [new ArgDef { Name = "code", Help = "Language code or auto.", Required = false, Choices = ["auto", .. Loc.Languages.Select(l => l.Code)] }],
            Run = ctx =>
            {
                var cfg = ctx.Store.Config;
                if (ctx.Args["code"] is { } code)
                {
                    cfg.Language = code.ToLowerInvariant();
                    cfg.TranslateDefaultProfileNames();
                    ctx.Commit();
                }
                return new
                {
                    language = cfg.Language,
                    resolved = Loc.Resolve(cfg.Language),
                    available = Loc.Languages.Select(l => $"{l.Code} ({l.NativeName})").ToArray(),
                };
            },
        };
        yield return new CommandDef
        {
            Path = "autostart",
            Group = group,
            Summary = "Show or change \"Start with Windows\" (on/off)",
            Args = [new ArgDef { Name = "state", Help = "on or off.", Required = false, Choices = ["on", "off"] }],
            Run = ctx =>
            {
                if (ctx.Args["state"] is { } state)
                {
                    try { Util.Autostart.Set(state.Equals("on", StringComparison.OrdinalIgnoreCase)); }
                    catch (Exception ex) { throw Fail.Because(ErrorCodes.AutostartFailed, $"Could not change autostart: {ex.Message}", cause: ex); }
                }
                return new { enabled = Util.Autostart.IsEnabled, registryValue = Util.Autostart.CurrentValue };
            },
        };
    }

    /// <summary>„language”, „key”, „profile.width”, „profiles[2].opacity” → pole, obiekt i czytelna etykieta.</summary>
    private static (FieldDef Field, object Owner, string Label) ResolveSetting(CommandContext ctx, string key)
    {
        var cfg = ctx.Store.Config;
        var k = key.Trim();
        if (k.StartsWith("profile.", StringComparison.OrdinalIgnoreCase))
        {
            var field = ProfileField(k["profile.".Length..]);
            var profile = ResolveProfile(ctx, null);
            return (field, profile, $"profile \"{profile.Name}\".{field.Name}");
        }
        var match = System.Text.RegularExpressions.Regex.Match(k, @"^profiles\[(\d+)\]\.(.+)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (match.Success)
        {
            var profile = ResolveProfile(ctx, (int.Parse(match.Groups[1].Value) + 1).ToString());
            var field = ProfileField(match.Groups[2].Value);
            return (field, profile, $"profiles[{match.Groups[1].Value}].{field.Name}");
        }
        var general = ConfigSchema.FindGeneralField(k);
        if (general is not null) return (general, cfg, general.Name);
        if (ConfigSchema.FindProfileField(k) is { } pf)
            throw Fail.Because(ErrorCodes.UnknownSetting, $"\"{k}\" is a profile field, not a general setting.",
                hint: $"Use `dismantle config set profile.{pf.Name} <value>` or `dismantle profile set {pf.Name} <value>`.");
        throw Fail.Because(ErrorCodes.UnknownSetting,
            $"Unknown setting \"{k}\".{ConfigSchema.DidYouMean(k, ConfigSchema.GeneralFields.SelectMany(f => f.Aliases.Append(f.Name)))}",
            hint: $"Settings: {string.Join(", ", ConfigSchema.GeneralFields.Select(f => f.Name))}; profile fields: profile.<field>. `dismantle config schema` describes them.",
            data: new { key = k });
    }
}
