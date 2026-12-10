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

    public static readonly string Directory =
        Environment.GetEnvironmentVariable("DISMANTLE_CONFIG_DIR") is { Length: > 0 } custom ? custom : DefaultDirectory;

    public static bool IsDefault => string.Equals(Directory, DefaultDirectory, StringComparison.OrdinalIgnoreCase);

    public static string Config => Path.Combine(Directory, "config.json");
    public static string LogFile => Path.Combine(Directory, "dismantle.log");

    /// <summary>Plik zostawiany przez instalator: język wybrany w kreatorze (pierwsze uruchomienie).</summary>
    public static string InstallLanguage => Path.Combine(Directory, "install-language.txt");
}
