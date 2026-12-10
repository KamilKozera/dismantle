using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Dismantle.Diagnostics;

/// <summary>
/// Raporty awarii: przy nieobsłużonym wyjątku zapisuje %APPDATA%\Dismantle\crashes\crash-*.json z wersją,
/// środowiskiem, stanem aplikacji, błędem (kod, przyczyna, stos z plikami i liniami) i ostatnimi wpisami dziennika.
/// `dismantle crashes show latest` pokazuje najnowszy.
/// </summary>
public static class CrashReporter
{
    private const int KeepReports = 20;
    private static int s_handling;

    /// <summary>Migawka stanu aplikacji do raportu (ustawia DismantleApp).</summary>
    public static Func<object?>? StateProvider { get; set; }

    /// <summary>Co zrobić po zapisaniu raportu z awarii, która kończy program (okno z błędem itp.).</summary>
    public static Action<DismantleError, string?>? FatalHandler { get; set; }

    /// <summary>Sprzątanie tuż przed wyjściem po awarii (np. schowanie ikony w zasobniku, żeby nie został jej „duch”).</summary>
    public static Action? Cleanup { get; set; }

    public static void Install()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            var ex = e.ExceptionObject as Exception ?? new Exception(e.ExceptionObject?.ToString() ?? "unknown error");
            HandleFatal(ex, e.IsTerminating ? "unhandled exception (process terminating)" : "unhandled exception");
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Report(e.Exception, "unobserved Task exception", fatal: false);
            if (!Dev.Strict) e.SetObserved();
        };
    }

    /// <summary>Awaria kończąca program: raport, wpis Fatal, komunikat (okno albo stderr) i wyjście z kodem 10.</summary>
    public static void HandleFatal(Exception ex, string where)
    {
        if (Interlocked.Exchange(ref s_handling, 1) == 1) return; // druga awaria w trakcie obsługi pierwszej
        try
        {
            var (error, path) = Report(ex, where, fatal: true);
            try { FatalHandler?.Invoke(error, path); }
            catch { /* komunikat to tylko dodatek */ }
        }
        finally
        {
            try { Cleanup?.Invoke(); }
            catch { /* wychodzimy i tak */ }
            Log.Flush();
            System.Environment.Exit(ExitCodes.Internal);
        }
    }

    /// <summary>Zapisz raport i wpis w dzienniku. Zwraca błąd i ścieżkę raportu (null, gdy nie udało się zapisać).</summary>
    public static (DismantleError Error, string? Path) Report(Exception ex, string where, bool fatal)
    {
        var cause = ExceptionInfo.From(ex);
        var error = ex is DismantleException de
            ? de.Error
            : new DismantleError
            {
                Code = ErrorCodes.Crash.Id,
                Name = ErrorCodes.Crash.Name,
                Message = $"{(fatal ? "Crash" : "Error")} in {where}: {cause.Summary}",
                Hint = cause.Origin is null ? ErrorCodes.Crash.Hint : $"The failure starts at {cause.Origin}. {ErrorCodes.Crash.Hint}",
                Source = cause.Origin,
                Cause = cause,
                ExitCode = ExitCodes.Internal,
            };

        string? path = null;
        try
        {
            path = WriteReport(error, ex, where, fatal);
        }
        catch (Exception writeFailure)
        {
            Log.Error(LogCat.App, "Could not write the crash report", writeFailure);
        }

        Log.Write(fatal ? LogLevel.Fatal : LogLevel.Error, LogCat.App,
            $"{error.Message}{(path is null ? string.Empty : $" - report: {path}")}",
            null, ex, error.Code, "src/Dismantle/Diagnostics/CrashReporter.cs", 0, where);
        Log.Flush();
        return (error, path);
    }

    private static string WriteReport(DismantleError error, Exception ex, string where, bool fatal)
    {
        Directory.CreateDirectory(Util.AppPaths.CrashDirectory);
        var path = Path.Combine(Util.AppPaths.CrashDirectory, $"crash-{DateTime.Now:yyyyMMdd-HHmmss-fff}.json");

        object? state = null;
        try { state = StateProvider?.Invoke(); }
        catch (Exception stateFailure) { state = new { unavailable = $"{stateFailure.GetType().Name}: {stateFailure.Message}" }; }

        var report = new
        {
            app = "Dismantle",
            version = BuildInfo.Version,
            commit = BuildInfo.Commit,
            build = Dev.DebugBuild ? "Debug" : "Release",
            devMode = Dev.Describe(),
            time = DateTimeOffset.Now,
            fatal,
            where,
            thread = Thread.CurrentThread.Name ?? $"#{System.Environment.CurrentManagedThreadId}",
            error,
            environment = EnvironmentInfo(),
            state,
            recentLog = Log.Recent(150).Select(e => JsonDocument.Parse(JsonFormat.Entry(e)).RootElement).ToList(),
        };
        File.WriteAllText(path, Redact.UserPaths(JsonSerializer.Serialize(report, Json.Indented)));

        // Trzymaj tylko ostatnie raporty.
        foreach (var old in new DirectoryInfo(Util.AppPaths.CrashDirectory).GetFiles("crash-*.json")
                     .OrderByDescending(f => f.Name).Skip(KeepReports))
        {
            try { old.Delete(); } catch { /* następnym razem */ }
        }
        return path;
    }

    public static object EnvironmentInfo()
    {
        var process = System.Diagnostics.Process.GetCurrentProcess();
        return new
        {
            os = RuntimeInformation.OSDescription,
            osVersion = System.Environment.OSVersion.Version.ToString(),
            runtime = RuntimeInformation.FrameworkDescription,
            architecture = RuntimeInformation.ProcessArchitecture.ToString(),
            culture = System.Globalization.CultureInfo.CurrentCulture.Name,
            uiCulture = System.Globalization.CultureInfo.CurrentUICulture.Name,
            processPath = Redact.UserPaths(System.Environment.ProcessPath ?? string.Empty),
            settingsFolder = Redact.UserPaths(Util.AppPaths.Directory),
            uptimeSeconds = Math.Round((DateTime.Now - process.StartTime).TotalSeconds, 1),
            workingSetMb = Math.Round(process.WorkingSet64 / 1048576.0, 1),
            privateMb = Math.Round(process.PrivateMemorySize64 / 1048576.0, 1),
            threads = process.Threads.Count,
        };
    }
}

/// <summary>Wersja i commit z atrybutów kompilacji.</summary>
public static class BuildInfo
{
    private static readonly string Informational =
        typeof(BuildInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";

    /// <summary>„1.0.0”.</summary>
    public static string Version => Informational.Split('+')[0];

    /// <summary>Skrót commita, z którego zbudowano program (jeśli znany), np. „00020d8”.</summary>
    public static string? Commit
    {
        get
        {
            var plus = Informational.IndexOf('+');
            if (plus < 0) return null;
            var sha = Informational[(plus + 1)..];
            return sha.Length > 7 ? sha[..7] : sha;
        }
    }

    public static string Describe() => Commit is null ? Version : $"{Version} ({Commit})";
}

/// <summary>Ukrywa ścieżkę profilu użytkownika (C:\Users\Imię → %USERPROFILE%) w raportach do udostępnienia.</summary>
public static class Redact
{
    private static readonly string Profile = System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile);

    public static string UserPaths(string text)
    {
        if (string.IsNullOrEmpty(Profile) || string.IsNullOrEmpty(text)) return text;
        return text.Replace(Profile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase)
                   .Replace(Profile.Replace("\\", "\\\\"), "%USERPROFILE%", StringComparison.OrdinalIgnoreCase)
                   .Replace(Profile.Replace('\\', '/'), "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
    }
}
