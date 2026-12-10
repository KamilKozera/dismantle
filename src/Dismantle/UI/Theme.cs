using System.Drawing;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Dismantle.Diagnostics;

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
            catch (Exception ex)
            {
                Diag.Expected(ex, LogCat.Ui, "theme setting unreadable; assuming light theme");
                return false;
            }
        }
    }

    /// <summary>
    /// Kolor akcentu marki (spokojny, z logo): w ciemnym motywie ciepły krem jak jasne okno w logo,
    /// w jasnym łupkowy granat. Te same wartości ma WPF (<see cref="Brand"/>).
    /// </summary>
    public static Color Accent => IsDark ? Color.FromArgb(255, 0xEA, 0xD7, 0xA8) : Color.FromArgb(255, 0x2E, 0x47, 0x56);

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
        catch (Exception ex)
        {
            Diag.Expected(ex, LogCat.Ui, $"font \"{name}\" not available");
            return false;
        }
    }


}
