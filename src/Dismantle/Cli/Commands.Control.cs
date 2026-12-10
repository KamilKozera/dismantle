using Dismantle.Config;
using Dismantle.Core;
using Dismantle.Diagnostics;
using Dismantle.Input;

namespace Dismantle.Cli;

internal static partial class Commands
{
    // ---------------- Sterowanie przyciemnianiem ----------------

    private static IEnumerable<CommandDef> Control()
    {
        const string group = "Dimming";
        yield return new CommandDef
        {
            Path = "on",
            Group = group,
            Summary = "Turn dimming on (like tapping the Dismantle key)",
            Target = Target.Instance,
            Run = ctx => Dimming(ctx, true),
        };
        yield return new CommandDef
        {
            Path = "off",
            Group = group,
            Summary = "Turn dimming off",
            Target = Target.Instance,
            Run = ctx => Dimming(ctx, false),
        };
        yield return new CommandDef
        {
            Path = "toggle",
            Group = group,
            Summary = "Turn dimming on or off, whichever it is not",
            Target = Target.Instance,
            Run = ctx => Dimming(ctx, !ctx.RequireApp().Controller.Enabled),
        };
        yield return new CommandDef
        {
            Path = "peek",
            Group = group,
            Summary = "Peek: invert the dimming for a moment (like holding the Dismantle key)",
            Target = Target.Instance,
            Options = [new OptDef { Name = "ms", Value = "ms", Help = "How long (100-60000, default 1500)." }],
            Run = ctx =>
            {
                int ms = ctx.Args.Int("ms", 1500, 100, 60_000);
                ctx.RequireApp().Peek(ms);
                return new { peeking = true, ms };
            },
        };
        yield return new CommandDef
        {
            Path = "pin",
            Group = group,
            Summary = "Pin the bright area in place, release it, or toggle (default)",
            Target = Target.Instance,
            Args = [new ArgDef { Name = "state", Help = "on, off or toggle.", Required = false, Choices = ["on", "off", "toggle"] }],
            Run = ctx =>
            {
                var app = ctx.RequireApp();
                var state = ctx.Args["state"]?.ToLowerInvariant() ?? "toggle";
                bool target = state switch { "on" => true, "off" => false, _ => !app.Controller.Frozen };
                if (target && !app.Controller.EffectiveVisible)
                    throw Fail.Because(ErrorCodes.InvalidState, "Pinning needs visible dimming - there is nothing to pin while it is off.", hint: "Run `dismantle on` first.");
                if (app.Controller.Frozen != target) app.Act(DismantleAction.ToggleFreeze);
                return new { pinned = app.Controller.Frozen };
            },
        };
        yield return new CommandDef
        {
            Path = "axis",
            Group = group,
            Summary = "Axis lock of the bright area: none, vertical, horizontal or toggle (vertical ↔ none)",
            Target = Target.Instance,
            Args = [new ArgDef { Name = "lock", Help = "none, vertical, horizontal or toggle.", Required = false, Choices = ["none", "vertical", "horizontal", "toggle"] }],
            Run = ctx =>
            {
                var app = ctx.RequireApp();
                var value = ctx.Args["lock"]?.ToLowerInvariant();
                if (value is null) return new { axisLock = FieldDef.Camel(app.Controller.AxisLock.ToString()) };
                if (value == "toggle") app.Act(DismantleAction.ToggleAxisLock);
                else app.Controller.SetAxisLock(ctx.Args.Enum("lock", AxisLock.None));
                return new { axisLock = FieldDef.Camel(app.Controller.AxisLock.ToString()) };
            },
        };
        yield return new CommandDef
        {
            Path = "mode",
            Group = group,
            Summary = "Show or change the focus mode (spotlight, ruler, text, element, activeWindow, next)",
            Details = "Changes the live mode like the tray menu, without changing the saved profile. Add --save to store it in the active profile.",
            Target = Target.Instance,
            Args = [new ArgDef { Name = "mode", Help = "New mode, or `next`.", Required = false, Choices = ["spotlight", "ruler", "text", "element", "activeWindow", "next"] }],
            Options = [new OptDef { Name = "save", Help = "Also save the mode in the active profile." }],
            Examples = ["dismantle mode", "dismantle mode text", "dismantle mode next", "dismantle mode ruler --save"],
            Run = ctx =>
            {
                var app = ctx.RequireApp();
                var value = ctx.Args["mode"];
                if (value is not null)
                {
                    if (value.Equals("next", StringComparison.OrdinalIgnoreCase)) app.Act(DismantleAction.NextMode);
                    else app.SetMode(ctx.Args.Enum("mode", FocusMode.Spotlight));
                    if (ctx.Args.Flag("save"))
                    {
                        app.Controller.Profile.Mode = app.Controller.Mode;
                        ctx.Commit();
                    }
                }
                var c = app.Controller;
                return new
                {
                    mode = FieldDef.Camel(c.Mode.ToString()),
                    profileMode = FieldDef.Camel(c.Profile.Mode.ToString()),
                    dimming = c.Enabled ? "on" : "off",
                    hint = c.Enabled ? null : "Dimming is off - run `dismantle on` to see the mode.",
                };
            },
        };
        yield return new CommandDef
        {
            Path = "unit",
            Group = group,
            Summary = "Show or change what text mode lights up: line, sentence or paragraph (saved in the active profile)",
            Target = Target.Hybrid,
            Args = [new ArgDef { Name = "unit", Help = "line, sentence or paragraph.", Required = false, Choices = ["line", "sentence", "paragraph"] }],
            Run = ctx =>
            {
                var profile = ResolveProfile(ctx, null);
                if (ctx.Args["unit"] is not null)
                {
                    profile.TextUnit = ctx.Args.Enum("unit", TextUnit.Paragraph);
                    ctx.Commit();
                }
                return new { profile = profile.Name, unit = FieldDef.Camel(profile.TextUnit.ToString()) };
            },
        };
        yield return new CommandDef
        {
            Path = "wheel",
            Group = group,
            Summary = "Simulate the mouse wheel with the Dismantle key: size, text unit, element level or dimming strength",
            Details = "Positive notches = wheel up (bigger), negative = down. With --shift: width (spotlight) or dimming strength (ruler, text, element).",
            Target = Target.Instance,
            Args = [new ArgDef { Name = "notches", Help = "Wheel notches, e.g. 1, -2 or 0.5." }],
            Options = [new OptDef { Name = "shift", Help = "As if Shift were held." }],
            Examples = ["dismantle wheel 2", "dismantle wheel -1 --shift"],
            Run = ctx =>
            {
                var app = ctx.RequireApp();
                double notches = ctx.Args.Double("notches", 0, -50, 50);
                if (!app.Controller.EffectiveVisible)
                    throw Fail.Because(ErrorCodes.InvalidState, "The wheel shortcut works only while dimming is visible (as with the real Dismantle key).",
                        hint: "Run `dismantle on` first.");
                var feedback = app.Wheel(notches, ctx.Args.Flag("shift"));
                return new { changed = feedback is not null, title = feedback?.Title, subtitle = feedback?.Subtitle };
            },
        };
        yield return new CommandDef
        {
            Path = "next",
            Group = group,
            Summary = "Text/element mode: move to the next line, sentence, paragraph or element (like Dismantle key + ↓)",
            Target = Target.Instance,
            Run = ctx => Navigate(ctx, +1),
        };
        yield return new CommandDef
        {
            Path = "prev",
            Group = group,
            Summary = "Text/element mode: move to the previous piece (like Dismantle key + ↑)",
            Target = Target.Instance,
            Run = ctx => Navigate(ctx, -1),
        };
        yield return new CommandDef
        {
            Path = "element level",
            Group = group,
            Summary = "Element mode: pick a bigger (parent) or smaller element (like the wheel)",
            Target = Target.Instance,
            Args = [new ArgDef { Name = "direction", Help = "bigger or smaller.", Choices = ["bigger", "smaller"] }],
            Run = ctx =>
            {
                var app = ctx.RequireApp();
                RequirePointerMode(app, "element level", elementOnly: true);
                var feedback = app.Wheel(ctx.Args["direction"]!.Equals("bigger", StringComparison.OrdinalIgnoreCase) ? 1 : -1, shift: false);
                return new { changed = feedback is not null, element = feedback?.Title, note = feedback?.Subtitle };
            },
        };
    }

    private static object Dimming(CommandContext ctx, bool on)
    {
        var app = ctx.RequireApp();
        bool changed = app.SetDimming(on);
        var c = app.Controller;
        return new
        {
            dimming = c.Enabled ? "on" : "off",
            changed,
            mode = FieldDef.Camel(c.Mode.ToString()),
            profile = c.Profile.Name,
        };
    }

    private static object Navigate(CommandContext ctx, int direction)
    {
        var app = ctx.RequireApp();
        RequirePointerMode(app, direction > 0 ? "next" : "prev");
        app.Act(direction > 0 ? DismantleAction.NextText : DismantleAction.PreviousText);
        return new
        {
            requested = direction > 0 ? "next" : "previous",
            mode = FieldDef.Camel(app.Controller.Mode.ToString()),
            note = "The move happens on the OCR/UI Automation thread within ~50 ms; `dismantle text` or `dismantle element` shows the result.",
        };
    }
}
