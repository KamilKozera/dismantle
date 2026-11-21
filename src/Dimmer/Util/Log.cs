using System.IO;
namespace Dimmer.Util;

/// <summary>Prosty dziennik błędów w %APPDATA%\Dimmer\dimmer.log (przycinany, żeby nie rósł bez końca).</summary>
internal static class Log
{
    private static readonly object Lock = new();
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Dimmer", "dimmer.log");

    public static void Write(string message)
    {
        try
        {
            lock (Lock)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                var info = new FileInfo(FilePath);
                if (info.Exists && info.Length > 512 * 1024) info.Delete();
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}{Environment.NewLine}");
            }
        }
        catch
        {
            // Dziennik nie może wywrócić aplikacji.
        }
    }
}
