using System.Globalization;
using Dismantle.Diagnostics;
using Dismantle.Input;
using Dismantle.Localization;

namespace Dismantle.Config;

/// <summary>Rodzaj wartości pola ustawień.</summary>
public enum FieldKind
{
    Number,
    Integer,
    Bool,
    Text,
    Color,
    Enum,
    Language,
    OcrLanguage,
    Key,
}

/// <summary>
/// Opis jednego pola ustawień (profilu albo ogólnego): nazwa w JSON, aliasy dla CLI, typ, zakres, jednostka, opis.
/// Z tego samego opisu korzystają: walidator config.json, `dismantle profile set`/`config set` i `dismantle config schema`.
/// </summary>
public sealed class FieldDef
{
    public required string Name { get; init; }
    public string[] Aliases { get; init; } = [];
    public required FieldKind Kind { get; init; }
    public double Min { get; init; }
    public double Max { get; init; }
    public Type? EnumType { get; init; }
    public string? Unit { get; init; }
    public required string Description { get; init; }
    public bool ReadOnly { get; init; }
    internal Func<object, object?> Get { get; init; } = _ => null;
    internal Action<object, object?> Set { get; init; } = (_, _) => { };

    /// <summary>Dozwolone wartości w czytelnej postaci: „0-1”, „spotlight|ruler|…”, „#RRGGBB”.</summary>
    public string Accepts => Kind switch
    {
        // "40-8000 px"; z ujemnym minimum "from -4000 to 4000 px" (żeby minus nie mylił się z myślnikiem).
        FieldKind.Number or FieldKind.Integer => (Min < 0
            ? $"from {Min.ToString(CultureInfo.InvariantCulture)} to {Max.ToString(CultureInfo.InvariantCulture)}"
            : $"{Min.ToString(CultureInfo.InvariantCulture)}-{Max.ToString(CultureInfo.InvariantCulture)}") + (Unit is null ? string.Empty : " " + Unit),
        FieldKind.Bool => "true|false",
        FieldKind.Color => "#RRGGBB",
        FieldKind.Enum => string.Join("|", Enum.GetNames(EnumType!).Select(Camel)),
        FieldKind.Language => "auto|" + string.Join("|", Loc.Languages.Select(l => l.Code)),
        FieldKind.OcrLanguage => "auto or a Windows language tag (see `dismantle ocr languages`)",
        FieldKind.Key => "RightCtrl|LeftCtrl|RightShift|RightAlt|CapsLock|Apps|ScrollLock|Pause|Insert|F1…F24 (any key you don't type with)",
        _ => "text",
    };

    /// <summary>
    /// Wartość z tekstu (CLI). Błędy z dokładnym opisem: co jest nie tak, czego się spodziewano, podpowiedź.
    /// Liczby: kropka albo przecinek; dla krycia 0-1 także „75%”; dla czasu w sekundach także „70ms”.
    /// </summary>
    public object Parse(string text)
    {
        var raw = text.Trim();
        switch (Kind)
        {
            case FieldKind.Number:
            case FieldKind.Integer:
            {
                double value;
                var t = raw.Replace(',', '.');
                bool percent = t.EndsWith('%');
                bool ms = t.EndsWith("ms", StringComparison.OrdinalIgnoreCase) && Unit == "s";
                if (percent) t = t[..^1];
                if (ms) t = t[..^2];
                if (t.EndsWith("px", StringComparison.OrdinalIgnoreCase) && Unit == "px") t = t[..^2];
                if (!double.TryParse(t.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) || !double.IsFinite(value))
                    throw Invalid(raw, $"Expected a number in the range {Accepts}.");
                if (percent)
                {
                    if (Max > 1) throw Invalid(raw, $"Percent values are only accepted for 0-1 fields; {Name} takes {Accepts}.");
                    value /= 100;
                }
                if (ms) value /= 1000;
                if (Kind == FieldKind.Integer && Math.Abs(value - Math.Round(value)) > 1e-9)
                    throw Invalid(raw, $"Expected a whole number in the range {Accepts}.");
                if (value < Min || value > Max)
                    throw Invalid(raw, $"{Format(value)} is out of range. Allowed: {Accepts}.");
                return Kind == FieldKind.Integer ? (object)(int)Math.Round(value) : value;
            }
            case FieldKind.Bool:
                return raw.ToLowerInvariant() switch
                {
                    "true" or "1" or "yes" or "on" => true,
                    "false" or "0" or "no" or "off" => false,
                    _ => throw Invalid(raw, "Expected true or false (also on/off, yes/no, 1/0)."),
                };
            case FieldKind.Color:
            {
                var c = raw.StartsWith('#') ? raw : "#" + raw;
                if (!ColorUtil.TryParse(c, out var rgb)) throw Invalid(raw, "Expected a color like #000000 or #5AB4FF (hex RGB).");
                return $"#{(int)Math.Round(rgb.R * 255):X2}{(int)Math.Round(rgb.G * 255):X2}{(int)Math.Round(rgb.B * 255):X2}";
            }
            case FieldKind.Enum:
                return ParseEnum(EnumType!, raw) ?? throw Invalid(raw,
                    $"Expected one of: {Accepts}.{ConfigSchema.DidYouMean(raw, Enum.GetNames(EnumType!).Select(Camel))}");
            case FieldKind.Language:
            {
                var code = raw.ToLowerInvariant();
                if (code == "auto" || Loc.Languages.Any(l => l.Code == code)) return code;
                throw Invalid(raw, $"Expected one of: {Accepts}.");
            }
            case FieldKind.OcrLanguage:
                return raw.Length == 0 ? "auto" : raw;
            case FieldKind.Key:
            {
                if (!DismantleKeyHandler.IsAllowedKey(raw))
                    throw Invalid(raw, $"Expected {Accepts}. Letters, digits, space, punctuation, Enter, Tab, Backspace, Esc and arrows are not allowed.");
                return raw;
            }
            default:
                if (raw.Length == 0) throw Invalid(raw, "The value cannot be empty.");
                return raw;
        }
    }

    public string Format(object? value) => value switch
    {
        null => "null",
        double d => d.ToString("0.###", CultureInfo.InvariantCulture),
        float f => f.ToString("0.###", CultureInfo.InvariantCulture),
        bool b => b ? "true" : "false",
        Enum e => Camel(e.ToString()),
        _ => value.ToString() ?? string.Empty,
    };

    // Miejsce błędu = linia sprawdzenia w Parse (nie ta metoda pomocnicza).
    private DismantleException Invalid(string raw, string expected,
        [System.Runtime.CompilerServices.CallerFilePath] string file = "", [System.Runtime.CompilerServices.CallerLineNumber] int line = 0) =>
        Fail.Because(ErrorCodes.ConfigInvalidValue, $"Invalid value \"{raw}\" for {Name}. {expected}",
            hint: $"{Name}: {Description}", data: new { field = Name, value = raw, accepts = Accepts }, file: file, line: line, member: nameof(Parse));

    public static object? ParseEnum(Type type, string raw)
    {
        var key = Normalize(raw);
        foreach (var name in Enum.GetNames(type))
            if (Normalize(name) == key) return Enum.Parse(type, name);
        if (ConfigSchema.EnumAliases.TryGetValue((type, key), out var alias)) return Enum.Parse(type, alias);
        if (int.TryParse(raw, out var number) && Enum.IsDefined(type, number)) return Enum.ToObject(type, number);
        return null;
    }

    private static string Normalize(string s) => s.Replace("-", "").Replace("_", "").Replace(" ", "").ToLowerInvariant();

    public static string Camel(string s) => s.Length == 0 ? s : char.ToLowerInvariant(s[0]) + s[1..];
}

/// <summary>Wszystkie pola ustawień: profilu i ogólne.</summary>
public static class ConfigSchema
{
    internal static readonly Dictionary<(Type, string), string> EnumAliases = new()
    {
        [(typeof(FocusMode), "rectangle")] = nameof(FocusMode.Spotlight),
        [(typeof(FocusMode), "box")] = nameof(FocusMode.Spotlight),
        [(typeof(FocusMode), "spot")] = nameof(FocusMode.Spotlight),
        [(typeof(FocusMode), "readingruler")] = nameof(FocusMode.Ruler),
        [(typeof(FocusMode), "ocr")] = nameof(FocusMode.Text),
        [(typeof(FocusMode), "uia")] = nameof(FocusMode.Element),
        [(typeof(FocusMode), "window")] = nameof(FocusMode.ActiveWindow),
        [(typeof(FocusMode), "active")] = nameof(FocusMode.ActiveWindow),
        [(typeof(TextUnit), "para")] = nameof(TextUnit.Paragraph),
        [(typeof(AxisLock), "off")] = nameof(AxisLock.None),
        [(typeof(AxisLock), "free")] = nameof(AxisLock.None),
        [(typeof(AxisLock), "v")] = nameof(AxisLock.Vertical),
        [(typeof(AxisLock), "y")] = nameof(AxisLock.Vertical),
        [(typeof(AxisLock), "h")] = nameof(AxisLock.Horizontal),
        [(typeof(AxisLock), "x")] = nameof(AxisLock.Horizontal),
        [(typeof(MonitorPolicy), "cursor")] = nameof(MonitorPolicy.CursorMonitor),
        [(typeof(MonitorPolicy), "current")] = nameof(MonitorPolicy.CursorMonitor),
        [(typeof(RulerSpan), "active")] = nameof(RulerSpan.ActiveWindow),
        [(typeof(RulerSpan), "window")] = nameof(RulerSpan.WindowUnderCursor),
        [(typeof(RulerSpan), "undercursor")] = nameof(RulerSpan.WindowUnderCursor),
        [(typeof(RulerSpan), "screen")] = nameof(RulerSpan.Monitor),
    };

    private static FieldDef P(string name, string[] aliases, FieldKind kind, string description, Func<Profile, object?> get, Action<Profile, object?> set,
        double min = 0, double max = 0, string? unit = null, Type? enumType = null) => new()
    {
        Name = name,
        Aliases = aliases,
        Kind = kind,
        Min = min,
        Max = max,
        Unit = unit,
        EnumType = enumType,
        Description = description,
        Get = o => get((Profile)o),
        Set = (o, v) => set((Profile)o, v),
    };

    private static FieldDef G(string name, string[] aliases, FieldKind kind, string description, Func<AppConfig, object?> get, Action<AppConfig, object?> set,
        double min = 0, double max = 0, string? unit = null, bool readOnly = false) => new()
    {
        Name = name,
        Aliases = aliases,
        Kind = kind,
        Min = min,
        Max = max,
        Unit = unit,
        Description = description,
        ReadOnly = readOnly,
        Get = o => get((AppConfig)o),
        Set = (o, v) => set((AppConfig)o, v),
    };

    /// <summary>Pola profilu (zakresy jak w Profile.Normalize).</summary>
    public static readonly IReadOnlyList<FieldDef> ProfileFields =
    [
        P("name", [], FieldKind.Text, "Profile name shown in menus; must be unique.", p => p.Name, (p, v) => p.Name = (string)v!),
        P("mode", [], FieldKind.Enum, "What stays bright: spotlight (box at the mouse), ruler (strip), text (OCR line/sentence/paragraph), element (UI Automation), activeWindow.",
            p => p.Mode, (p, v) => p.Mode = (FocusMode)v!, enumType: typeof(FocusMode)),
        P("textUnit", ["unit"], FieldKind.Enum, "Text mode: which piece of text is lit.", p => p.TextUnit, (p, v) => p.TextUnit = (TextUnit)v!, enumType: typeof(TextUnit)),
        P("textPadding", ["padding", "margin"], FieldKind.Number, "Text and element modes: space between the text or element and the edge of the bright area.",
            p => p.TextPadding, (p, v) => p.TextPadding = (double)v!, 0, 100, "px"),
        P("width", [], FieldKind.Number, "Width of the bright area (spotlight; text/element modes where there is no text).", p => p.Width, (p, v) => p.Width = (double)v!, 40, 8000, "px"),
        P("height", [], FieldKind.Number, "Height of the bright area (spotlight, ruler; text/element fallback).", p => p.Height, (p, v) => p.Height = (double)v!, 16, 8000, "px"),
        P("offsetX", ["dx"], FieldKind.Number, "Horizontal shift of the bright area relative to the pointer.", p => p.OffsetX, (p, v) => p.OffsetX = (double)v!, -4000, 4000, "px"),
        P("offsetY", ["dy"], FieldKind.Number, "Vertical shift relative to the pointer (e.g. -40 keeps the pointer below the line being read).", p => p.OffsetY, (p, v) => p.OffsetY = (double)v!, -4000, 4000, "px"),
        P("cornerRadius", ["radius", "corners"], FieldKind.Number, "Rounded corners of the bright area.", p => p.CornerRadius, (p, v) => p.CornerRadius = (double)v!, 0, 1000, "px"),
        P("feather", ["softEdge", "soft"], FieldKind.Number, "Width of the soft edge (0 = sharp).", p => p.Feather, (p, v) => p.Feather = (double)v!, 0, 400, "px"),
        P("dimColor", ["color"], FieldKind.Color, "Color of the dimming layer.", p => p.DimColor, (p, v) => p.DimColor = (string)v!),
        P("dimOpacity", ["opacity", "strength", "dim"], FieldKind.Number, "How dark the rest of the screen gets (0 = no dimming, 1 = solid). Accepts 75% too.",
            p => p.DimOpacity, (p, v) => p.DimOpacity = (double)v!, 0, 1),
        P("borderColor", ["outlineColor"], FieldKind.Color, "Color of the outline and glow.", p => p.BorderColor, (p, v) => p.BorderColor = (string)v!),
        P("borderWidth", ["outline", "outlineWidth", "border"], FieldKind.Number, "Outline width (0 = no outline).", p => p.BorderWidth, (p, v) => p.BorderWidth = (double)v!, 0, 100, "px"),
        P("borderOpacity", ["outlineOpacity"], FieldKind.Number, "Outline and glow opacity (0-1, accepts 90%).", p => p.BorderOpacity, (p, v) => p.BorderOpacity = (double)v!, 0, 1),
        P("glow", [], FieldKind.Number, "Soft glow outside the outline (0 = none).", p => p.Glow, (p, v) => p.Glow = (double)v!, 0, 300, "px"),
        P("smoothing", ["smooth"], FieldKind.Number, "Motion smoothing time constant (0 = exactly under the pointer). Accepts 70ms too.",
            p => p.Smoothing, (p, v) => p.Smoothing = (double)v!, 0, 1, "s"),
        P("deadZone", ["deadzone"], FieldKind.Number, "How far the mouse must move before the bright area follows (calms a shaky hand).", p => p.DeadZone, (p, v) => p.DeadZone = (double)v!, 0, 200, "px"),
        P("axisLock", ["axis"], FieldKind.Enum, "Follow the mouse in one direction only.", p => p.AxisLock, (p, v) => p.AxisLock = (AxisLock)v!, enumType: typeof(AxisLock)),
        P("monitors", ["monitor"], FieldKind.Enum, "Which monitors get dimmed.", p => p.Monitors, (p, v) => p.Monitors = (MonitorPolicy)v!, enumType: typeof(MonitorPolicy)),
        P("rulerSpan", ["ruler", "span"], FieldKind.Enum, "Ruler mode: how wide the strip is.", p => p.RulerSpan, (p, v) => p.RulerSpan = (RulerSpan)v!, enumType: typeof(RulerSpan)),
    ];

    /// <summary>Ustawienia ogólne (zakresy jak w AppConfig.Normalize).</summary>
    public static readonly IReadOnlyList<FieldDef> GeneralFields =
    [
        G("version", [], FieldKind.Integer, "Format version of config.json (set by Dismantle).", c => c.Version, (_, _) => { }, 1, 100, readOnly: true),
        G("activeProfile", ["profile"], FieldKind.Text, "Name of the active profile (prefer `dismantle profile select`).", c => c.ActiveProfile, (c, v) => c.ActiveProfile = (string)v!),
        G("language", ["lang"], FieldKind.Language, "Language of windows, menus and hints (auto = Windows display language).", c => c.Language, (c, v) =>
        {
            c.Language = (string)v!;
            c.TranslateDefaultProfileNames();
        }),
        G("ocrLanguage", ["ocr"], FieldKind.OcrLanguage, "Text recognition language (auto = UI language if installed, then Windows languages).", c => c.OcrLanguage, (c, v) => c.OcrLanguage = (string)v!),
        G("dismantleKey", ["key"], FieldKind.Key, "The Dismantle key: tap = on/off, hold = peek, combine with 1-9, M, B, P, arrows, wheel, drag.", c => c.DismantleKey, (c, v) => c.DismantleKey = (string)v!),
        G("holdDelayMs", ["hold", "holdDelay"], FieldKind.Integer, "How long the Dismantle key must be held before peeking.", c => c.HoldDelayMs, (c, v) => c.HoldDelayMs = (int)v!, 100, 2000, "ms"),
        G("fadeMs", ["fade"], FieldKind.Integer, "Fade-in/out duration of the dimming (0 = instant).", c => c.FadeMs, (c, v) => c.FadeMs = (int)v!, 0, 2000, "ms"),
        G("startEnabled", [], FieldKind.Bool, "Turn dimming on right after Dismantle starts.", c => c.StartEnabled, (c, v) => c.StartEnabled = (bool)v!),
        G("showOsd", ["osd", "hints"], FieldKind.Bool, "Show short hints at the bottom of the screen.", c => c.ShowOsd, (c, v) => c.ShowOsd = (bool)v!),
        G("tourCompleted", ["tour"], FieldKind.Bool, "The quick tour was shown (false = show it on next start).", c => c.TourCompleted, (c, v) => c.TourCompleted = (bool)v!),
    ];

    public static FieldDef? FindProfileField(string name) => Find(ProfileFields, name);
    public static FieldDef? FindGeneralField(string name) => Find(GeneralFields, name);

    private static FieldDef? Find(IEnumerable<FieldDef> fields, string name)
    {
        var key = name.Trim();
        return fields.FirstOrDefault(f => f.Name.Equals(key, StringComparison.OrdinalIgnoreCase))
               ?? fields.FirstOrDefault(f => f.Aliases.Any(a => a.Equals(key, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>„ Did you mean "dimOpacity"?” - najbliższa nazwa (odległość edycyjna), albo pusty tekst.</summary>
    public static string DidYouMean(string wrong, IEnumerable<string> candidates)
    {
        var best = Closest(wrong, candidates);
        return best is null ? string.Empty : $" Did you mean \"{best}\"?";
    }

    public static string? Closest(string wrong, IEnumerable<string> candidates)
    {
        string? best = null;
        int bestDistance = int.MaxValue;
        var w = wrong.ToLowerInvariant();
        foreach (var c in candidates)
        {
            int d = Levenshtein(w, c.ToLowerInvariant());
            if (c.StartsWith(wrong, StringComparison.OrdinalIgnoreCase) && wrong.Length >= 3) d = Math.Min(d, 1);
            if (d < bestDistance)
            {
                bestDistance = d;
                best = c;
            }
        }
        return best is not null && bestDistance <= Math.Max(2, wrong.Length / 3) ? best : null;
    }

    public static int Levenshtein(string a, string b)
    {
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) prev[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (int j = 1; j <= b.Length; j++)
                cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }

    /// <summary>Wszystkie pola w postaci do `dismantle config schema` (także --json).</summary>
    public static object Describe() => new
    {
        general = GeneralFields.Select(Describe).ToList(),
        profile = ProfileFields.Select(Describe).ToList(),
    };

    private static object Describe(FieldDef f) => new
    {
        name = f.Name,
        aliases = f.Aliases,
        type = FieldDef.Camel(f.Kind.ToString()),
        accepts = f.Accepts,
        unit = f.Unit,
        readOnly = f.ReadOnly ? true : (bool?)null,
        description = f.Description,
    };
}
