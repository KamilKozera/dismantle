using System.IO;
namespace Dismantle.Util;

/// <summary>Prosty dziennik błędów w %APPDATA%\Dismantle\dismantle.log (przycinany, żeby nie rósł bez końca).</summary>
internal static class Log
{
    private static readonly object Lock = new();
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Dismantle", "dismantle.log");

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
