using Dismantle.Localization;

namespace Dismantle.Config;

/// <summary>Cała konfiguracja aplikacji (zapisywana w %APPDATA%\Dismantle\config.json).</summary>
public sealed class AppConfig
{
    /// <summary>Wersja formatu pliku ustawień. 1.0.0 to pierwsze wydanie: wcześniejszych formatów nie ma.</summary>
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;

    /// <summary>Nazwa aktywnego profilu.</summary>
    public string ActiveProfile { get; set; } = string.Empty;

    /// <summary>Język interfejsu: kod (en, pl, de, fr, es, it, ru) albo "auto" (język Windows). Domyślnie angielski.</summary>
    public string Language { get; set; } = "en";

    /// <summary>Język rozpoznawania tekstu (OCR): "auto" albo tag języka zainstalowanego w Windows (np. "pl", "en-US").</summary>
    public string OcrLanguage { get; set; } = "auto";

    /// <summary>
    /// "Klawisz Dismantle": krótkie naciśnięcie włącza/wyłącza, przytrzymanie chwilowo odwraca stan,
    /// a w połączeniu z innymi klawiszami wywołuje akcje (1-9, M, B, P, strzałki, kółko myszy).
    /// Nazwy: RightCtrl, RightShift, Apps, ScrollLock, Pause, Insert, F13…F24
    /// (prawy Alt odpada - na wielu klawiaturach to AltGr do znaków narodowych).
    /// </summary>
    public string DismantleKey { get; set; } = "RightCtrl";

    /// <summary>Po ilu milisekundach przytrzymanie klawisza Dismantle chwilowo odwraca stan.</summary>
    public int HoldDelayMs { get; set; } = 300;

    /// <summary>Czas płynnego pojawiania się / znikania przyciemnienia.</summary>
    public int FadeMs { get; set; } = 140;

    /// <summary>Czy po uruchomieniu od razu przyciemniać.</summary>
    public bool StartEnabled { get; set; }

    /// <summary>Czy pokazywać krótkie podpowiedzi na ekranie (np. "Tryb: Linijka").</summary>
    public bool ShowOsd { get; set; } = true;

    /// <summary>Czy samouczek był już pokazany (przy pierwszym uruchomieniu pokazuje się sam).</summary>
    public bool TourCompleted { get; set; }

    public List<Profile> Profiles { get; set; } = [];

    public Profile GetActiveProfile()
    {
        return Profiles.FirstOrDefault(p => p.Name == ActiveProfile) ?? Profiles[0];
    }

    public void Normalize()
    {
        Profiles ??= [];
        Profiles.RemoveAll(p => p is null);
        if (Profiles.Count == 0) Profiles.AddRange(CreateDefaultProfiles());
        Version = CurrentVersion;

        foreach (var p in Profiles) p.Normalize();

        // Unikalne nazwy profili
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Profiles)
        {
            var baseName = p.Name;
            var n = 2;
            while (!seen.Add(p.Name)) p.Name = $"{baseName} {n++}";
        }

        if (Profiles.All(p => p.Name != ActiveProfile)) ActiveProfile = Profiles[0].Name;
        HoldDelayMs = Math.Clamp(HoldDelayMs, 100, 2000);
        FadeMs = Math.Clamp(FadeMs, 0, 2000);
        if (string.IsNullOrWhiteSpace(DismantleKey)) DismantleKey = "RightCtrl";
        if (string.IsNullOrWhiteSpace(Language)) Language = "en";
        if (string.IsNullOrWhiteSpace(OcrLanguage)) OcrLanguage = "auto";
    }

    /// <summary>Domyślna konfiguracja - nazwy profili w bieżącym języku interfejsu.</summary>
    public static AppConfig CreateDefault()
    {
        var cfg = new AppConfig();
        cfg.Profiles.AddRange(CreateDefaultProfiles());
        cfg.ActiveProfile = cfg.Profiles[0].Name;
        return cfg;
    }

    public static Profile CreateTextProfile() => new()
    {
        Name = Loc.T("profile.default.paragraph"),
        Mode = FocusMode.Text,
        TextUnit = TextUnit.Paragraph,
        TextPadding = 8,
        CornerRadius = 10,
        Feather = 14,
        DimOpacity = 0.75,
        Smoothing = 0.06,
    };

    public static Profile CreateElementProfile() => new()
    {
        Name = Loc.T("profile.default.element"),
        Mode = FocusMode.Element,
        TextPadding = 6,
        CornerRadius = 10,
        Feather = 10,
        DimOpacity = 0.75,
        Smoothing = 0.06,
    };

    /// <summary>Klucze tłumaczeń nazw domyślnych profili.</summary>
    private static readonly string[] DefaultNameKeys =
    [
        "profile.default.outlined", "profile.default.spotlight", "profile.default.ruler",
        "profile.default.paragraph", "profile.default.element", "profile.default.window",
    ];

    /// <summary>
    /// Profile, które nadal mają nazwę domyślną (w dowolnym obsługiwanym języku, czyli nikt ich nie przemianował),
    /// dostają tę nazwę w podanym języku (domyślnie: języku z ustawień). Wywoływane po wczytaniu ustawień
    /// i przy zmianie języka, żeby nazwy szły za językiem programu. Nazwy zmienione przez użytkownika zostają.
    /// </summary>
    /// <returns>true, jeśli któraś nazwa się zmieniła (trzeba zapisać).</returns>
    public bool TranslateDefaultProfileNames(string? language = null)
    {
        var target = Loc.StringsFor(Loc.Resolve(language ?? Language));
        var all = Loc.Languages.Select(l => Loc.StringsFor(l.Code)).ToList();
        bool changed = false;
        foreach (var p in Profiles)
        {
            var key = DefaultNameKeys.FirstOrDefault(k => all.Any(s => s.TryGetValue(k, out var name) && name == p.Name));
            if (key is null || !target.TryGetValue(key, out var translated) || translated == p.Name) continue;
            if (Profiles.Any(o => o != p && string.Equals(o.Name, translated, StringComparison.OrdinalIgnoreCase))) continue;
            if (ActiveProfile == p.Name) ActiveProfile = translated;
            p.Name = translated;
            changed = true;
        }
        return changed;
    }

    /// <summary>Domyślne profile. Pierwszy (aktywny na start, skrót klawisz + 1) to prostokąt z obwódką.</summary>
    public static IEnumerable<Profile> CreateDefaultProfiles()
    {
        yield return new Profile
        {
            Name = Loc.T("profile.default.outlined"),
            Mode = FocusMode.Spotlight,
            Width = 1000,
            Height = 360,
            CornerRadius = 22,
            Feather = 8,
            DimColor = "#0B1220",
            DimOpacity = 0.8,
            BorderColor = "#5AB4FF",
            BorderWidth = 2,
            BorderOpacity = 0.9,
            Glow = 14,
        };
        yield return new Profile
        {
            Name = Loc.T("profile.default.spotlight"),
            Mode = FocusMode.Spotlight,
            Width = 760,
            Height = 200,
            CornerRadius = 18,
            Feather = 28,
            DimOpacity = 0.72,
        };
        yield return new Profile
        {
            Name = Loc.T("profile.default.ruler"),
            Mode = FocusMode.Ruler,
            Height = 96,
            CornerRadius = 10,
            Feather = 14,
            DimOpacity = 0.75,
            AxisLock = AxisLock.Vertical,
        };
        yield return CreateTextProfile();
        yield return CreateElementProfile();
        yield return new Profile
        {
            Name = Loc.T("profile.default.window"),
            Mode = FocusMode.ActiveWindow,
            CornerRadius = 8,
            Feather = 0,
            DimOpacity = 0.6,
            Smoothing = 0.09,
        };
    }
}
