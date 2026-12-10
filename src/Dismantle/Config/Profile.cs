using System.Text.Json.Serialization;

namespace Dismantle.Config;

/// <summary>Co jest jasne, a co przyciemnione.</summary>
public enum FocusMode
{
    /// <summary>Prostokąt podążający za myszką.</summary>
    Spotlight,
    /// <summary>Poziomy pas (linijka do czytania) na szerokość okna.</summary>
    Ruler,
    /// <summary>Jasne tylko aktywne okno.</summary>
    ActiveWindow,
    /// <summary>Jasna linia / zdanie / akapit pod kursorem (rozpoznawanie tekstu OCR).</summary>
    Text,
    /// <summary>Jasny element interfejsu pod kursorem: obrazek, tabela, akapit, przycisk… (UI Automation).</summary>
    Element,
}

/// <summary>Jaki kawałek tekstu podświetlać w trybie Text.</summary>
public enum TextUnit
{
    Line,
    Sentence,
    Paragraph,
}

public enum AxisLock
{
    None,
    /// <summary>Prostokąt rusza się tylko w pionie.</summary>
    Vertical,
    /// <summary>Prostokąt rusza się tylko w poziomie.</summary>
    Horizontal,
}

public enum MonitorPolicy
{
    /// <summary>Przyciemnij wszystkie monitory.</summary>
    All,
    /// <summary>Przyciemnij tylko monitor, na którym jest kursor.</summary>
    CursorMonitor,
}

public enum RulerSpan
{
    /// <summary>Szerokość aktywnego okna (gdy kursor jest poza nim - okna pod kursorem).</summary>
    ActiveWindow,
    /// <summary>Szerokość okna pod kursorem.</summary>
    WindowUnderCursor,
    /// <summary>Szerokość całego monitora.</summary>
    Monitor,
}

/// <summary>
/// Jedna zapisana konfiguracja. Wymiary są w "pikselach logicznych" (DIP),
/// czyli przy skalowaniu Windows 125% wartość 100 to 125 fizycznych pikseli.
/// </summary>
public sealed class Profile
{
    public string Name { get; set; } = "Profile";
    public FocusMode Mode { get; set; } = FocusMode.Spotlight;

    // Rozmiar i położenie jasnego fragmentu
    public double Width { get; set; } = 760;
    public double Height { get; set; } = 200;
    public double OffsetX { get; set; }
    public double OffsetY { get; set; }

    // Wygląd
    public double CornerRadius { get; set; } = 18;
    public double Feather { get; set; } = 28;
    public string DimColor { get; set; } = "#000000";
    public double DimOpacity { get; set; } = 0.72;
    public string BorderColor { get; set; } = "#5AB4FF";
    public double BorderWidth { get; set; }
    public double BorderOpacity { get; set; } = 0.9;
    public double Glow { get; set; }

    // Ruch
    /// <summary>Stała czasowa wygładzania w sekundach (0 = bez wygładzania).</summary>
    public double Smoothing { get; set; } = 0.07;
    /// <summary>O ile pikseli musi się przesunąć mysz, zanim prostokąt ruszy.</summary>
    public double DeadZone { get; set; } = 3;
    public AxisLock AxisLock { get; set; } = AxisLock.None;

    // Monitory i linijka
    public MonitorPolicy Monitors { get; set; } = MonitorPolicy.All;
    public RulerSpan RulerSpan { get; set; } = RulerSpan.ActiveWindow;

    // Tekst pod myszką (OCR)
    public TextUnit TextUnit { get; set; } = TextUnit.Paragraph;
    /// <summary>Margines wokół podświetlonego tekstu.</summary>
    public double TextPadding { get; set; } = 6;

    public Profile Clone() => (Profile)MemberwiseClone();

    public void Normalize()
    {
        Name = string.IsNullOrWhiteSpace(Name) ? "Profile" : Name.Trim();
        Width = Math.Clamp(Width, 40, 8000);
        Height = Math.Clamp(Height, 16, 8000);
        OffsetX = Math.Clamp(OffsetX, -4000, 4000);
        OffsetY = Math.Clamp(OffsetY, -4000, 4000);
        CornerRadius = Math.Clamp(CornerRadius, 0, 1000);
        Feather = Math.Clamp(Feather, 0, 400);
        DimOpacity = Math.Clamp(DimOpacity, 0, 1);
        BorderWidth = Math.Clamp(BorderWidth, 0, 100);
        BorderOpacity = Math.Clamp(BorderOpacity, 0, 1);
        Glow = Math.Clamp(Glow, 0, 300);
        Smoothing = Math.Clamp(Smoothing, 0, 1);
        DeadZone = Math.Clamp(DeadZone, 0, 200);
        TextPadding = Math.Clamp(TextPadding, 0, 100);
        if (!ColorUtil.TryParse(DimColor, out _)) DimColor = "#000000";
        if (!ColorUtil.TryParse(BorderColor, out _)) BorderColor = "#5AB4FF";
    }

    [JsonIgnore]
    public string ModeDisplayName => ModeName(Mode);

    /// <summary>Nazwa trybu w bieżącym języku interfejsu.</summary>
    public static string ModeName(FocusMode mode) => Localization.Loc.T($"mode.{mode}");

    /// <summary>Nazwa jednostki tekstu (linia / zdanie / akapit) w bieżącym języku.</summary>
    public static string UnitName(TextUnit unit) => Localization.Loc.T($"unit.{unit}");

    /// <summary>Ikona trybu (znak z czcionki Segoe Fluent Icons / Segoe MDL2 Assets).</summary>
    public static string ModeGlyph(FocusMode mode) => mode switch
    {
        FocusMode.Spotlight => "",   // ramka / wycinek
        FocusMode.Ruler => "",       // linijka (wiersz)
        FocusMode.Text => "",        // tekst
        FocusMode.Element => "",     // zaznacz wszystko / element
        FocusMode.ActiveWindow => "", // okno
        _ => "",
    };

    [JsonIgnore]
    public string DisplayDescription => Mode == FocusMode.Text ? $"{ModeName(Mode)} · {UnitName(TextUnit)}" : ModeName(Mode);
}

public static class ColorUtil
{
    /// <summary>Parsuje kolor w formacie #RRGGBB lub #RGB do składowych 0..1.</summary>
    public static bool TryParse(string? text, out (float R, float G, float B) color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var s = text.Trim().TrimStart('#');
        if (s.Length == 3) s = string.Concat(s.Select(c => new string(c, 2)));
        if (s.Length != 6 || !int.TryParse(s, System.Globalization.NumberStyles.HexNumber, null, out var v)) return false;
        color = (((v >> 16) & 0xFF) / 255f, ((v >> 8) & 0xFF) / 255f, (v & 0xFF) / 255f);
        return true;
    }
}
