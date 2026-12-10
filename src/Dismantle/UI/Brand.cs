using System.Windows;
using System.Windows.Media;

namespace Dismantle.UI;

/// <summary>
/// Kolory marki w oknach WPF: spokojny akcent zamiast intensywnego koloru systemu (przełączniki, suwaki,
/// główne przyciski, linki, zaznaczenia). Ciemny motyw: ciepły krem jak jasne "okno skupienia" z logo;
/// jasny motyw: łupkowy granat. Po zmianie motywu Windows wywołaj <see cref="Apply"/> jeszcze raz.
/// </summary>
internal static class Brand
{
    public static void Apply(Application app)
    {
#pragma warning disable WPF0001 // ThemeMode jest jeszcze oznaczone jako eksperymentalne
        var mode = app.ThemeMode;
        bool dark = mode == ThemeMode.Dark || (mode != ThemeMode.Light && Theme.IsDark);
#pragma warning restore WPF0001

        var (ar, ag, ab) = AccentRgb(dark);
        Color accent = Rgb(ar, ag, ab);
        Color hover = dark ? Rgb(0xE1, 0xCB, 0x95) : Rgb(0x38, 0x55, 0x67);
        Color pressed = dark ? Rgb(0xD3, 0xBB, 0x82) : Rgb(0x26, 0x3D, 0x4A);
        Color onAccent = dark ? Rgb(0x1B, 0x23, 0x2B) : Rgb(0xFF, 0xF8, 0xEA);
        Color text = dark ? Rgb(0xEA, 0xD7, 0xA8) : Rgb(0x2C, 0x52, 0x65);
        Color textHover = dark ? Rgb(0xF3, 0xE6, 0xC6) : Rgb(0x36, 0x63, 0x79);

        var r = app.Resources;
        r["SystemAccentColor"] = accent;
        r["SystemAccentColorLight1"] = dark ? hover : hover;
        r["SystemAccentColorLight2"] = dark ? accent : hover;
        r["SystemAccentColorLight3"] = dark ? textHover : hover;
        r["SystemAccentColorDark1"] = pressed;
        r["SystemAccentColorDark2"] = pressed;
        r["SystemAccentColorDark3"] = pressed;

        r["AccentFillColorDefaultBrush"] = Brush(accent);
        r["AccentFillColorSecondaryBrush"] = Brush(Color.FromArgb(0xE6, accent.R, accent.G, accent.B));
        r["AccentFillColorTertiaryBrush"] = Brush(Color.FromArgb(0xCC, accent.R, accent.G, accent.B));
        r["AccentFillColorSelectedTextBackgroundBrush"] = Brush(accent);
        r["AccentTextFillColorPrimaryBrush"] = Brush(text);
        r["AccentTextFillColorSecondaryBrush"] = Brush(text);
        r["AccentTextFillColorTertiaryBrush"] = Brush(textHover);
        r["TextOnAccentFillColorPrimaryBrush"] = Brush(onAccent);
        r["TextOnAccentFillColorSecondaryBrush"] = Brush(Color.FromArgb(0xB3, onAccent.R, onAccent.G, onAccent.B));
        r["TextOnAccentFillColorSelectedTextBrush"] = Brush(onAccent);

        // Przyciski z akcentem i suwaki (klucze używane przez szablony Fluent w WPF).
        r["AccentButtonBackground"] = Brush(accent);
        r["AccentButtonBackgroundPointerOver"] = Brush(hover);
        r["AccentButtonBackgroundPressed"] = Brush(pressed);
        r["AccentButtonForeground"] = Brush(onAccent);
        r["AccentButtonForegroundPointerOver"] = Brush(onAccent);
        r["AccentButtonForegroundPressed"] = Brush(onAccent);
        r["AccentButtonBorderBrush"] = Brush(Color.FromArgb(0x24, 0, 0, 0));
        r["SliderTrackValueFill"] = Brush(accent);
        r["SliderTrackValueFillPointerOver"] = Brush(hover);
        r["SliderTrackValueFillPressed"] = Brush(pressed);
        r["SliderThumbBackground"] = Brush(accent);
        r["SliderThumbBackgroundPointerOver"] = Brush(hover);
        r["SliderThumbBackgroundPressed"] = Brush(pressed);

        // Przełącznik (szablon w Styles.xaml): włączony w kolorze marki, gałka w kolorze tekstu na akcencie.
        r["ToggleSwitchFillOn"] = Brush(accent);
        r["ToggleSwitchFillOnPointerOver"] = Brush(hover);
        r["ToggleSwitchFillOnPressed"] = Brush(pressed);
        r["ToggleSwitchStrokeOn"] = Brush(accent);
        r["ToggleSwitchKnobFillOn"] = Brush(onAccent);
        r["ToggleSwitchKnobFillOnPointerOver"] = Brush(onAccent);
        r["ToggleSwitchKnobFillOnPressed"] = Brush(onAccent);
    }

    /// <summary>Akcent marki (RGB): ciepły krem w ciemnym motywie, łupkowy granat w jasnym. Używa go też WinForms (<see cref="Theme.Accent"/>).</summary>
    public static (byte R, byte G, byte B) AccentRgb(bool dark) => dark ? ((byte)0xEA, (byte)0xD7, (byte)0xA8) : ((byte)0x2E, (byte)0x47, (byte)0x56);

    private static Color Rgb(byte r, byte g, byte b) => Color.FromRgb(r, g, b);

    private static SolidColorBrush Brush(Color c)
    {
        var brush = new SolidColorBrush(c);
        brush.Freeze();
        return brush;
    }
}
