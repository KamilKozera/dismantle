using System.Windows.Forms;

namespace Dimmer;

internal static class Program
{
    private const string MutexName = @"Local\Dimmer-7f3c2a1e-single-instance";
    private const string ShowSettingsEventName = @"Local\Dimmer-7f3c2a1e-show-settings";

    [STAThread]
    private static void Main(string[] args)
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

        using var mutex = new Mutex(initiallyOwned: true, MutexName, out bool isFirst);
        if (!isFirst)
        {
            // Dimmer już działa — poproś go o otwarcie ustawień.
            if (EventWaitHandle.TryOpenExisting(ShowSettingsEventName, out var existing))
            {
                existing.Set();
                existing.Dispose();
            }
            return;
        }

        using var showSettings = new EventWaitHandle(false, EventResetMode.AutoReset, ShowSettingsEventName);

        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Util.Log.Write($"Nieobsłużony wyjątek (UI): {e.Exception}");
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Util.Log.Write($"Nieobsłużony wyjątek: {e.ExceptionObject}");

        ApplicationConfiguration.Initialize();
        bool startEnabled = args.Any(a => a.Equals("--on", StringComparison.OrdinalIgnoreCase));
        Application.Run(new DimmerApp(startEnabled, showSettings));
    }
}
