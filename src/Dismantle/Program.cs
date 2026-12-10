using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Dismantle.Cli;
using Dismantle.Diagnostics;
using Dismantle.Ipc;

namespace Dismantle;

/// <summary>
/// Punkt wejścia.
/// <list type="bullet">
/// <item><c>Dismantle.exe</c> bez komendy (albo z --on, --tour, --dev) - program w zasobniku.</item>
/// <item><c>Dismantle.exe &lt;komenda&gt;</c> - wiersz poleceń (wynik do terminala, z którego go uruchomiono, albo do potoku).</item>
/// <item><c>Dismantle.com</c> - ta sama aplikacja w podsystemie konsoli (powłoka czeka na wynik; `dismantle` w PATH).
/// Bez argumentów pokazuje pomoc, a --on / --tour uruchamiają program w zasobniku jak `dismantle start`.</item>
/// </list>
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // --config-dir musi zadziałać, zanim ktokolwiek odczyta AppPaths (ścieżki są liczone raz).
        args = ApplyConfigDir(args, out var configDirProblem);
        Dev.Initialize(args);
        CrashReporter.Install();
        if (Environment.GetEnvironmentVariable("DISMANTLE_DEBUG_EXCEPTIONS") == "1") Diag.WatchFirstChanceExceptions();

        bool consoleLauncher = string.Equals(Path.GetExtension(Environment.ProcessPath), ".com", StringComparison.OrdinalIgnoreCase);
        if (consoleLauncher || CliApp.IsCommand(args) || configDirProblem is not null)
        {
            Thread.CurrentThread.Name = "CLI";
            PrepareConsole(consoleLauncher);
            CrashReporter.FatalHandler = (error, report) => CliOutput.Err.WriteLine(
                $"{error.Format(verbose: true)}{Environment.NewLine}crash report: {report ?? "(not written)"}");
            if (configDirProblem is not null)
            {
                CliOutput.Failure(null, Fail.Error(ErrorCodes.InvalidArgument, configDirProblem), new GlobalOptions { Json = args.Contains("--json") });
                return ExitCodes.Usage;
            }
            if (consoleLauncher && !CliApp.IsCommand(args))
                args = args.Length == 0 ? ["help"] : ["start", .. args];
            return CliApp.Run(args);
        }

        CrashReporter.FatalHandler = ShowFatalDialog;
        try
        {
            return RunApp(args);
        }
        catch (Exception ex)
        {
            CrashReporter.HandleFatal(ex, "startup");
            return ExitCodes.Internal;
        }
    }

    private static int RunApp(string[] args)
    {
        Thread.CurrentThread.Name = "UI";
        using var mutex = new Mutex(initiallyOwned: true, InstanceNames.Mutex, out bool isFirst);
        if (!isFirst)
        {
            // Dismantle już działa - poproś go o samouczek albo o otwarcie ustawień.
            bool tour = args.Any(a => a.Equals("--tour", StringComparison.OrdinalIgnoreCase));
            if (!tour || !TrySend("tour")) InstanceNames.Signal(InstanceNames.ShowSettingsEvent);
            Log.Info(LogCat.App, "Already running: asked the running copy to show a window", new { tour });
            return ExitCodes.Ok;
        }

        using var showSettings = new EventWaitHandle(false, EventResetMode.AutoReset, InstanceNames.ShowSettingsEvent);
        using var quitSignal = new EventWaitHandle(false, EventResetMode.AutoReset, InstanceNames.QuitEvent);

        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => OnUiException(e.Exception, "UI thread (WinForms message loop)");

        ApplicationConfiguration.Initialize();
        bool startEnabled = args.Any(a => a.Equals("--on", StringComparison.OrdinalIgnoreCase));
        bool showTour = args.Any(a => a.Equals("--tour", StringComparison.OrdinalIgnoreCase));
        Application.Run(new DismantleApp(startEnabled, showTour, showSettings, quitSignal));
        Log.Flush();
        return ExitCodes.Ok;
    }

    /// <summary>
    /// Nieobsłużony wyjątek na wątku UI (WinForms albo WPF). Tryb ścisły: raport i koniec programu - błąd jest widoczny
    /// od razu i wskazuje miejsce w kodzie. Normalnie: raport i wpis w dzienniku, a program działa dalej.
    /// </summary>
    internal static void OnUiException(Exception ex, string where)
    {
        if (Dev.Strict)
        {
            CrashReporter.HandleFatal(ex, where);
            return;
        }
        CrashReporter.Report(ex, where, fatal: false);
    }

    private static bool TrySend(string command)
    {
        try { return IpcClient.Send(new IpcRequest { Command = command }, 2000).Ok; }
        catch (DismantleException ex)
        {
            Log.Problem(LogLevel.Debug, LogCat.Ipc, ex.Error);
            return false;
        }
    }

    private static void ShowFatalDialog(DismantleError error, string? report)
    {
        if (Dev.NoDialogs) return;
        string message;
        var details = report ?? Util.AppPaths.LogFile;
        try { message = Localization.Loc.T("fatal.message", error.Message, details); }
        catch { message = $"Dismantle could not start.\n\n{error.Message}\n\nDetails: {details}"; }
        MessageBox.Show(message, "Dismantle", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }

    // ---------------- Wiersz poleceń ----------------

    /// <summary>Wyjmij --config-dir DIR (albo --config-dir=DIR) i ustaw DISMANTLE_CONFIG_DIR (dziedziczą go też procesy potomne).</summary>
    private static string[] ApplyConfigDir(string[] args, out string? problem)
    {
        problem = null;
        var list = new List<string>(args);
        for (int i = 0; i < list.Count; i++)
        {
            string? value;
            if (list[i].Equals("--config-dir", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= list.Count)
                {
                    problem = "--config-dir needs a folder, e.g. --config-dir %TEMP%\\dismantle-test";
                    list.RemoveAt(i);
                    break;
                }
                value = list[i + 1];
                list.RemoveRange(i, 2);
            }
            else if (list[i].StartsWith("--config-dir=", StringComparison.OrdinalIgnoreCase))
            {
                value = list[i]["--config-dir=".Length..];
                list.RemoveAt(i);
            }
            else continue;

            i--;
            try
            {
                var full = Path.GetFullPath(Environment.ExpandEnvironmentVariables(value.Trim().Trim('"')));
                Environment.SetEnvironmentVariable("DISMANTLE_CONFIG_DIR", full);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                problem = $"Invalid --config-dir \"{value}\": {ex.Message}";
            }
        }
        return list.ToArray();
    }

    private const int AttachParentProcess = -1;
    private const int StdOutputHandle = -11;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetStdHandle(int handle);

    /// <summary>
    /// Wyjście CLI: do konsoli przez Unicode (polskie litery bez zmiany strony kodowej terminala),
    /// do pliku/potoku jako UTF-8 (tak czytają to narzędzia i modele AI).
    /// </summary>
    private static void PrepareConsole(bool consoleLauncher)
    {
        if (!consoleLauncher)
        {
            var handle = GetStdHandle(StdOutputHandle);
            // Dismantle.exe (aplikacja okienkowa) uruchomiony z terminala bez przekierowania: pisz do okna rodzica.
            if (handle == IntPtr.Zero || handle == new IntPtr(-1)) AttachConsole(AttachParentProcess);
        }

        var utf8 = new UTF8Encoding(false);
        if (!Console.IsOutputRedirected || !Console.IsErrorRedirected)
        {
            try { Console.OutputEncoding = Encoding.Unicode; }
            catch (Exception ex) when (ex is IOException or ArgumentException or PlatformNotSupportedException)
            {
                try { Console.OutputEncoding = utf8; }
                catch (Exception inner) when (inner is IOException or ArgumentException) { /* brak konsoli */ }
            }
        }
        if (Console.IsOutputRedirected) Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true });
        if (Console.IsErrorRedirected) Console.SetError(new StreamWriter(Console.OpenStandardError(), utf8) { AutoFlush = true });
    }
}
