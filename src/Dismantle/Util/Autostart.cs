using System.IO;
using Microsoft.Win32;

namespace Dismantle.Util;

/// <summary>Uruchamianie razem z Windowsem (wpis w HKCU\...\Run, bez uprawnień administratora).</summary>
internal static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Dismantle";

    /// <summary>
    /// Zawsze okienkowy Dismantle.exe - także gdy zmianę robi konsolowy Dismantle.com (CLI);
    /// inaczej przy każdym logowaniu otwierałoby się okno konsoli.
    /// </summary>
    private static string Command
    {
        get
        {
            var path = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Dismantle.exe");
            if (path.EndsWith(".com", StringComparison.OrdinalIgnoreCase)) path = Path.ChangeExtension(path, ".exe");
            return $"\"{path}\"";
        }
    }

    /// <summary>Co jest teraz w rejestrze (albo null) - do `dismantle autostart`.</summary>
    public static string? CurrentValue
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) as string;
        }
    }

    public static bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string s && s.Equals(Command, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>Jak <see cref="IsEnabled"/>, ale błąd odczytu rejestru zapisuje do dziennika i zwraca false (dla okien).</summary>
    public static bool TryIsEnabled()
    {
        try { return IsEnabled; }
        catch (Exception ex)
        {
            Diagnostics.Log.Warn(Diagnostics.LogCat.App, "Could not read the autostart entry from the registry", ex: ex, code: Diagnostics.ErrorCodes.AutostartFailed.Id);
            return false;
        }
    }

    public static void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) key.SetValue(ValueName, Command);
        else key.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}
