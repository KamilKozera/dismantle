namespace Dismantle.Ipc;

/// <summary>
/// Nazwy obiektów, przez które kopie Dismantle się znajdują: mutex jednej instancji, zdarzenia
/// (otwórz ustawienia, zakończ - tych używa też instalator) i nazwany potok CLI.
/// Instancja z własnym folderem ustawień (DISMANTLE_CONFIG_DIR / --config-dir) dostaje osobne nazwy,
/// więc testy nie rozmawiają z prawdziwą kopią.
/// </summary>
internal static class InstanceNames
{
    private const string Prefix = "Dismantle-7f3c2a1e";

    public static string Suffix => Util.AppPaths.IsDefault ? string.Empty : "-" + StableHash(Util.AppPaths.Directory.ToLowerInvariant());

    /// <summary>Te same nazwy zna instalator (build/installer.iss) - nie zmieniać.</summary>
    public static string Mutex => $@"Local\{Prefix}-single-instance{Suffix}";
    public static string ShowSettingsEvent => $@"Local\{Prefix}-show-settings{Suffix}";
    public static string QuitEvent => $@"Local\{Prefix}-quit{Suffix}";

    /// <summary>Nazwany potok CLI ↔ działająca aplikacja (\\.\pipe\…).</summary>
    public static string Pipe => $"{Prefix}-cli{Suffix}";

    /// <summary>Czy działa kopia Dismantle z tym folderem ustawień (istnieje jej mutex).</summary>
    public static bool IsRunning()
    {
        if (!System.Threading.Mutex.TryOpenExisting(Mutex, out var mutex)) return false;
        mutex.Dispose();
        return true;
    }

    /// <summary>Ustaw zdarzenie nazwane (np. „zakończ”), jeśli istnieje. Zwraca, czy istniało.</summary>
    public static bool Signal(string eventName)
    {
        if (!EventWaitHandle.TryOpenExisting(eventName, out var handle)) return false;
        handle.Set();
        handle.Dispose();
        return true;
    }

    /// <summary>Skrót FNV-1a - taki sam w każdym procesie (string.GetHashCode jest losowany per proces).</summary>
    public static string StableHash(string text)
    {
        uint hash = 2166136261;
        foreach (char c in text)
        {
            hash ^= c;
            hash *= 16777619;
        }
        return hash.ToString("x8");
    }
}
