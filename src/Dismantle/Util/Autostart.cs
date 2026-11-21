using Microsoft.Win32;

namespace Dismantle.Util;

/// <summary>Uruchamianie razem z Windowsem (wpis w HKCU\...\Run, bez uprawnień administratora).</summary>
internal static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Dismantle";

    private static string Command => $"\"{Environment.ProcessPath}\"";

    public static bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string s && s.Equals(Command, StringComparison.OrdinalIgnoreCase);
        }
    }

    public static void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) key.SetValue(ValueName, Command);
        else key.DeleteValue(ValueName, throwOnMissingValue: false);
    }

    /// <summary>
    /// Program nazywał się wcześniej "Dimmer": jeśli stary wpis autostartu istnieje,
    /// zastąp go wpisem dla Dismantle (stary wskazywałby na nieistniejący Dimmer.exe).
    /// </summary>
    public static void MigrateFromOldName()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key?.GetValue("Dimmer") is null) return;
            key.DeleteValue("Dimmer", throwOnMissingValue: false);
            key.SetValue(ValueName, Command);
        }
        catch
        {
            // Brak dostępu do rejestru — autostart trzeba będzie włączyć ponownie w ustawieniach.
        }
    }
}
