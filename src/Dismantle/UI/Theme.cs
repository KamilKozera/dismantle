using System.Drawing;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Dismantle.UI;

/// <summary>
/// Kolory w stylu Windows 11 dla elementów rysowanych w WinForms (menu w zasobniku, podpowiedzi):
/// jasny albo ciemny wariant według ustawień systemu oraz kolor akcentu użytkownika.
/// </summary>
internal static class Theme
{
    public static bool IsDark
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>Kolor akcentu z ustawień Windows (np. niebieski).</summary>
    public static Color Accent
    {
        get
        {
            try
            {
                if (DwmGetColorizationColor(out uint argb, out _) == 0)
                {
                    var c = Color.FromArgb(255, (int)((argb >> 16) & 0xFF), (int)((argb >> 8) & 0xFF), (int)(argb & 0xFF));
                    // Za ciemny / za jasny akcent słabo widać na tle menu — dopasuj jasność do motywu.
                    float l = c.GetBrightness();
                    if (IsDark && l < 0.45f) return Lighten(c, 0.45f - l);
                    if (!IsDark && l > 0.6f) return Lighten(c, 0.6f - l);
                    return c;
                }
            }
            catch
            {
                // brak DWM — kolor domyślny
            }
            return Color.FromArgb(255, 0, 120, 212);
        }
    }

    public static Color Background => IsDark ? Color.FromArgb(255, 44, 44, 44) : Color.FromArgb(255, 249, 249, 249);
    public static Color Surface => IsDark ? Color.FromArgb(255, 56, 56, 56) : Color.FromArgb(255, 255, 255, 255);
    public static Color Hover => IsDark ? Color.FromArgb(255, 61, 61, 61) : Color.FromArgb(255, 234, 234, 234);
    public static Color Border => IsDark ? Color.FromArgb(255, 70, 70, 70) : Color.FromArgb(255, 222, 222, 222);
    public static Color Separator => IsDark ? Color.FromArgb(255, 66, 66, 66) : Color.FromArgb(255, 229, 229, 229);
    public static Color Text => IsDark ? Color.FromArgb(255, 255, 255, 255) : Color.FromArgb(255, 26, 26, 26);
    public static Color TextSecondary => IsDark ? Color.FromArgb(255, 200, 200, 200) : Color.FromArgb(255, 96, 96, 96);
    public static Color TextDisabled => IsDark ? Color.FromArgb(255, 120, 120, 120) : Color.FromArgb(255, 160, 160, 160);

    /// <summary>Czcionka ikon: Segoe Fluent Icons (Windows 11) albo Segoe MDL2 Assets (Windows 10).</summary>
    public static string IconFontName { get; } = FontExists("Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";

    /// <summary>Czcionka tekstu: Segoe UI Variable (Windows 11) albo Segoe UI.</summary>
    public static string TextFontName { get; } = FontExists("Segoe UI Variable Text") ? "Segoe UI Variable Text" : "Segoe UI";

    private static bool FontExists(string name)
    {
        try
        {
            using var font = new Font(name, 10f);
            return string.Equals(font.Name, name, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static Color Lighten(Color c, float amount)
    {
        int Adjust(int v) => Math.Clamp((int)(v + 255 * amount), 0, 255);
        return Color.FromArgb(c.A, Adjust(c.R), Adjust(c.G), Adjust(c.B));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetColorizationColor(out uint colorization, out bool opaqueBlend);
}
