using System.IO;

namespace Dismantle.Util;

/// <summary>
/// Gdzie Dismantle trzyma swoje pliki. Domyślnie %APPDATA%\Dismantle; zmienna środowiskowa
/// DISMANTLE_CONFIG_DIR pozwala użyć innego folderu (testy nie ruszają wtedy prawdziwych ustawień).
/// </summary>
internal static class AppPaths
{
    public static readonly string DefaultDirectory =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Dismantle");

    /// <summary>Folder ustawień - zawsze pełna ścieżka bez końcowego ukośnika (od niej zależą też nazwy mutexu i potoku).</summary>
    public static readonly string Directory =
        Environment.GetEnvironmentVariable("DISMANTLE_CONFIG_DIR") is { Length: > 0 } custom
            ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(Environment.ExpandEnvironmentVariables(custom.Trim().Trim('"'))))
            : DefaultDirectory;

    public static bool IsDefault => string.Equals(Directory, DefaultDirectory, StringComparison.OrdinalIgnoreCase);

    public static string Config => Path.Combine(Directory, "config.json");

    /// <summary>Dziennik dla ludzi (jedna linia na wpis).</summary>
    public static string LogFile => Path.Combine(Directory, "dismantle.log");

    /// <summary>Dziennik dla narzędzi i modeli AI (JSON Lines).</summary>
    public static string JsonLogFile => Path.Combine(Directory, "dismantle.jsonl");

    /// <summary>Raporty awarii (crash-*.json).</summary>
    public static string CrashDirectory => Path.Combine(Directory, "crashes");

    /// <summary>
    /// Ścieżka do pokazania w oknie: krócej i bez nazwy użytkownika (%APPDATA%\Dismantle zamiast C:\Users\…\AppData\Roaming\Dismantle).
    /// </summary>
    public static string Display(string path)
    {
        foreach (var (folder, name) in new[]
        {
            (Environment.SpecialFolder.ApplicationData, "%APPDATA%"),
            (Environment.SpecialFolder.LocalApplicationData, "%LOCALAPPDATA%"),
            (Environment.SpecialFolder.UserProfile, "%USERPROFILE%"),
        })
        {
            var root = Environment.GetFolderPath(folder);
            if (root.Length > 0 && path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                return name + path[root.Length..];
        }
        return path;
    }

    /// <summary>Plik zostawiany przez instalator: język wybrany w kreatorze (pierwsze uruchomienie).</summary>
    public static string InstallLanguage => Path.Combine(Directory, "install-language.txt");
}
