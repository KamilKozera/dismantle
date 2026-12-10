using System.Windows.Forms;

namespace Dismantle;

internal static class Program
{
    private const string MutexName = @"Local\Dismantle-7f3c2a1e-single-instance";
    private const string ShowSettingsEventName = @"Local\Dismantle-7f3c2a1e-show-settings";
    private const string QuitEventName = @"Local\Dismantle-7f3c2a1e-quit";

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
            MessageBox.Show(
                $"Dismantle could not start and has been closed.\n\n{ex.GetType().Name}: {ex.Message}\n\nDetails: %APPDATA%\\Dismantle\\dismantle.log",
                "Dismantle", MessageBoxButtons.OK, MessageBoxIcon.Error);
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
        if (args.Length >= 3 && args[0] == "--uia-debug")
        {
            Element.ElementDiagnostics.Run(args);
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
        Application.Run(new DismantleApp(startEnabled, showSettings, quitSignal));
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
