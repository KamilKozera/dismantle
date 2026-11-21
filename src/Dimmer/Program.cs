namespace Dimmer;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        using var mutex = new Mutex(initiallyOwned: true, @"Local\Dimmer-7f3c2a1e-single-instance", out bool isFirst);
        if (!isFirst)
        {
            MessageBox.Show("Dimmer już działa — jego ikona jest w zasobniku obok zegara.", "Dimmer",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Util.Log.Write($"Nieobsłużony wyjątek (UI): {e.Exception}");
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Util.Log.Write($"Nieobsłużony wyjątek: {e.ExceptionObject}");

        ApplicationConfiguration.Initialize();
        bool startEnabled = args.Any(a => a.Equals("--on", StringComparison.OrdinalIgnoreCase));
        Application.Run(new DimmerApp(startEnabled));
    }
}
