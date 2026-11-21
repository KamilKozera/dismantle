namespace Dismantle.Config;

/// <summary>Cała konfiguracja aplikacji (zapisywana w %APPDATA%\Dismantle\config.json).</summary>
public sealed class AppConfig
{
    public const int CurrentVersion = 3;

    public int Version { get; set; } = CurrentVersion;

    /// <summary>Nazwa aktywnego profilu.</summary>
    public string ActiveProfile { get; set; } = "Prostokąt";

    /// <summary>
    /// "Klawisz Dismantle": krótkie naciśnięcie włącza/wyłącza, przytrzymanie chwilowo odwraca stan,
    /// a w połączeniu z innymi klawiszami wywołuje akcje (1–9, M, B, P, kółko myszy).
    /// Nazwy: RightCtrl, RightShift, Apps, ScrollLock, Pause, Insert, F13…F24
    /// (prawy Alt odpada — na polskiej klawiaturze to AltGr do polskich liter).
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

        // Wersja 2 dodała tryb "tekst pod myszką" — dopisz gotowy profil do starszych konfiguracji.
        if (Version < 2)
        {
            if (Profiles.All(p => p.Mode != FocusMode.Text)) Profiles.Add(CreateTextProfile());
            Version = 2;
        }
        // Wersja 3 dodała tryb "element pod myszką".
        if (Version < 3)
        {
            if (Profiles.All(p => p.Mode != FocusMode.Element)) Profiles.Add(CreateElementProfile());
            Version = 3;
        }
        if (Version < CurrentVersion) Version = CurrentVersion;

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
    }

    public static AppConfig CreateDefault()
    {
        var cfg = new AppConfig();
        cfg.Profiles.AddRange(CreateDefaultProfiles());
        cfg.ActiveProfile = cfg.Profiles[0].Name;
        return cfg;
    }

    public static Profile CreateTextProfile() => new()
    {
        Name = "Akapit pod myszką",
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
        Name = "Element pod myszką",
        Mode = FocusMode.Element,
        TextPadding = 6,
        CornerRadius = 10,
        Feather = 10,
        DimOpacity = 0.75,
        Smoothing = 0.06,
    };

    public static IEnumerable<Profile> CreateDefaultProfiles()
    {
        yield return new Profile
        {
            Name = "Prostokąt",
            Mode = FocusMode.Spotlight,
            Width = 760,
            Height = 200,
            CornerRadius = 18,
            Feather = 28,
            DimOpacity = 0.72,
        };
        yield return new Profile
        {
            Name = "Linijka",
            Mode = FocusMode.Ruler,
            Height = 96,
            CornerRadius = 10,
            Feather = 14,
            DimOpacity = 0.75,
            AxisLock = AxisLock.Vertical,
        };
        yield return new Profile
        {
            Name = "Prostokąt z obwódką",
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
            Name = "Aktywne okno",
            Mode = FocusMode.ActiveWindow,
            CornerRadius = 8,
            Feather = 0,
            DimOpacity = 0.6,
            Smoothing = 0.09,
        };
        yield return CreateTextProfile();
        yield return CreateElementProfile();
    }
}
