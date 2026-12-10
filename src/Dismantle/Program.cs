using System.Windows.Forms;

namespace Dismantle;

internal static class Program
{
    // Te same nazwy zna instalator (build/installer.iss). Instancja z własnym folderem ustawień
    // (DISMANTLE_CONFIG_DIR, testy) dostaje osobne nazwy, żeby nie rozmawiać z prawdziwą kopią.
    private static readonly string Suffix = Util.AppPaths.IsDefault ? "" : "-" + StableHash(Util.AppPaths.Directory.ToLowerInvariant());
    private static readonly string MutexName = @"Local\Dismantle-7f3c2a1e-single-instance" + Suffix;
    private static readonly string ShowSettingsEventName = @"Local\Dismantle-7f3c2a1e-show-settings" + Suffix;
    private static readonly string QuitEventName = @"Local\Dismantle-7f3c2a1e-quit" + Suffix;

    [STAThread]
    private static void Main(string[] args)
    {
        // Diagnostyka: DISMANTLE_DEBUG_EXCEPTIONS=1 zapisuje do dziennika każdy wyjątek (także obsłużony) ze stosem.
        if (Environment.GetEnvironmentVariable("DISMANTLE_DEBUG_EXCEPTIONS") == "1")
            AppDomain.CurrentDomain.FirstChanceException += (_, e) => Util.Log.Write($"First-chance: {e.Exception}");
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Util.Log.Write($"Unhandled exception: {e.ExceptionObject}");

        try
        {
            Run(args);
        }
        catch (Exception ex)
        {
            // Zamiast okna awarii Windows: wpis w dzienniku i czytelny komunikat.
            Util.Log.Write($"Fatal: {ex}");
            string message;
            try { message = Localization.Loc.T("fatal.message", $"{ex.GetType().Name}: {ex.Message}", Util.AppPaths.LogFile); }
            catch { message = $"Dismantle could not start.\n\n{ex.GetType().Name}: {ex.Message}"; }
            MessageBox.Show(message, "Dismantle", MessageBoxButtons.OK, MessageBoxIcon.Error);
            Environment.ExitCode = 1;
        }
    }

    private static void Run(string[] args)
    {
        if (args.Length >= 3 && args[0] == "--ocr-debug")
        {
            Text.OcrDiagnostics.Run(args);
            return;
        }
        if (args.Length >= 3 && args[0] == "--ocr-file")
        {
            Text.OcrDiagnostics.RunFile(args);
            return;
        }
        if (args.Length >= 3 && args[0] == "--uia-debug")
        {
            Element.ElementDiagnostics.Run(args);
            return;
        }
        if (args.Length >= 2 && args[0] == "--ui-snapshot")
        {
            // Diagnostyka: okna ustawień i samouczka wyrenderowane do plików PNG (bez pokazywania na ekranie).
            UI.UiSnapshot.Run(args);
            return;
        }

        if (args.Any(a => a.Equals("--quit", StringComparison.OrdinalIgnoreCase)))
        {
            // Używane przez instalator: poproś działającą kopię o zamknięcie (zapisze ustawienia).
            Signal(QuitEventName);
            return;
        }

        using var mutex = new Mutex(initiallyOwned: true, MutexName, out bool isFirst);
        if (!isFirst)
        {
            // Dismantle już działa — poproś go o otwarcie ustawień.
            Signal(ShowSettingsEventName);
            return;
        }

        using var showSettings = new EventWaitHandle(false, EventResetMode.AutoReset, ShowSettingsEventName);
        using var quitSignal = new EventWaitHandle(false, EventResetMode.AutoReset, QuitEventName);

        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Util.Log.Write($"Unhandled exception (UI): {e.Exception}");

        ApplicationConfiguration.Initialize();
        bool startEnabled = args.Any(a => a.Equals("--on", StringComparison.OrdinalIgnoreCase));
        bool showTour = args.Any(a => a.Equals("--tour", StringComparison.OrdinalIgnoreCase));
        Application.Run(new DismantleApp(startEnabled, showTour, showSettings, quitSignal));
    }

    /// <summary>Skrót FNV-1a — taki sam w każdym procesie (string.GetHashCode jest losowany per proces).</summary>
    private static string StableHash(string text)
    {
        uint hash = 2166136261;
        foreach (char c in text)
        {
            hash ^= c;
            hash *= 16777619;
        }
        return hash.ToString("x8");
    }

    private static void Signal(string name)
    {
        if (EventWaitHandle.TryOpenExisting(name, out var handle))
        {
            handle.Set();
            handle.Dispose();
        }
    }
}
