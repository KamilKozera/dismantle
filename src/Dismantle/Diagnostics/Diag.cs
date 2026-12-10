using System.Runtime.CompilerServices;

namespace Dismantle.Diagnostics;

/// <summary>
/// Tryb deweloperski: więcej w dzienniku, wpisy na konsoli i - w trybie ścisłym - szybkie wywracanie się
/// programu przy każdym nieoczekiwanym wyjątku (zamiast cichego połykania), z raportem wskazującym plik i linię.
/// <list type="bullet">
/// <item>Włączenie: <c>DISMANTLE_DEV=1</c>, parametr <c>--dev</c> albo kompilacja Debug (wyłączysz przez <c>DISMANTLE_DEV=0</c>).</item>
/// <item>Tryb ścisły (fail fast) jest domyślnie włączony w trybie deweloperskim; <c>DISMANTLE_STRICT=0</c> go wyłącza.</item>
/// <item><c>DISMANTLE_NO_DIALOGS=1</c> - bez okienek z błędami (automatyzacja, CI); w trybie deweloperskim domyślnie.</item>
/// </list>
/// </summary>
public static class Dev
{
    public static bool Enabled { get; private set; }
    public static bool Strict { get; private set; }
    public static bool NoDialogs { get; private set; }

    /// <summary>Wątek UI (do przekazania tam awarii z wątków, które nie mogą rzucać - haki, wątki w tle).</summary>
    public static SynchronizationContext? UiContext { get; set; }

#if DEBUG
    public const bool DebugBuild = true;
#else
    public const bool DebugBuild = false;
#endif

    public static void Initialize(string[] args)
    {
        var env = Environment.GetEnvironmentVariable("DISMANTLE_DEV");
        bool argument = args.Any(a => a.Equals("--dev", StringComparison.OrdinalIgnoreCase));
        Enabled = argument || IsTrue(env) || (DebugBuild && !IsFalse(env));

        var strict = Environment.GetEnvironmentVariable("DISMANTLE_STRICT");
        Strict = strict is null ? Enabled : IsTrue(strict);

        var dialogs = Environment.GetEnvironmentVariable("DISMANTLE_NO_DIALOGS");
        NoDialogs = dialogs is null ? Enabled : IsTrue(dialogs);

        if (Enabled) LogSettings.SetDefault(LogLevel.Debug);
        var spec = Environment.GetEnvironmentVariable("DISMANTLE_LOG") ?? Environment.GetEnvironmentVariable("DISMANTLE_LOG_LEVEL");
        var problem = LogSettings.Configure(spec);
        if (problem is not null) Log.Warn(LogCat.Dev, $"DISMANTLE_LOG ignored: {problem}", new { value = spec });
    }

    /// <summary>Opis trybu do `dismantle status` / `doctor`.</summary>
    public static string Describe() =>
        !Enabled ? "off" : $"on ({(Strict ? "strict: unexpected errors crash immediately" : "lenient")}{(DebugBuild ? ", Debug build" : string.Empty)})";

    /// <summary>
    /// W trybie ścisłym: wywróć program „za chwilę” na wątku UI (albo z puli wątków), z pełnym raportem.
    /// Dla miejsc, które same nie mogą rzucać (haki klawiatury, pętla renderująca, wątki w tle).
    /// </summary>
    public static void CrashSoon(DismantleError error, Exception? cause)
    {
        if (!Strict) return;
        var ex = new DismantleException(error, cause);
        void Throw(object? _) => throw ex;
        if (UiContext is { } ui) ui.Post(Throw, null);
        else ThreadPool.QueueUserWorkItem(Throw);
    }

    private static bool IsTrue(string? value) => value?.Trim().ToLowerInvariant() is "1" or "true" or "yes" or "on";
    private static bool IsFalse(string? value) => value?.Trim().ToLowerInvariant() is "0" or "false" or "no" or "off";
}

/// <summary>
/// Narzędzia do obsługi wyjątków i sprawdzania założeń z kontekstem:
/// <list type="bullet">
/// <item><see cref="Unexpected"/> - wyjątek, którego nie powinno być: zapis z kodem DSM9001, w trybie ścisłym rzuca dalej;</item>
/// <item><see cref="Expected"/> - wyjątek, który bywa normalny (np. element UI zniknął): tylko ślad na poziomie Trace;</item>
/// <item><see cref="Assert"/> / <see cref="NotNull{T}"/> - założenia z treścią warunku w komunikacie.</item>
/// </list>
/// </summary>
public static class Diag
{
    /// <summary>
    /// Nieoczekiwany wyjątek. Zawsze trafia do dziennika (Error, DSM9001) z kontekstem i miejscem.
    /// W trybie ścisłym: rzuca dalej (<paramref name="canThrow"/>) albo wywraca program za chwilę na wątku UI.
    /// </summary>
    public static void Unexpected(
        Exception ex,
        string category,
        string context,
        object? data = null,
        bool canThrow = true,
        ErrorCode? code = null,
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0,
        [CallerMemberName] string member = "")
    {
        if (ex is DismantleException { Error.Code: var knownCode } known && knownCode != ErrorCodes.Unexpected.Id)
        {
            Log.Write(LogLevel.Error, category, $"{context}: {known.Error.Message}", data ?? known.Error.Data, ex, knownCode, file, line, member);
            if (Dev.Strict && canThrow) throw known;
            if (Dev.Strict) Dev.CrashSoon(known.Error, known.InnerException);
            return;
        }

        var error = Fail.Error(code ?? ErrorCodes.Unexpected, $"Unexpected error while {context}: {ex.GetType().Name}: {ex.Message}",
            data: data, cause: ex, file: file, line: line, member: member);
        Log.Write(LogLevel.Error, category, error.Message, data, ex, error.Code, file, line, member);
        if (!Dev.Strict) return;
        if (canThrow) throw new DismantleException(error, ex);
        Dev.CrashSoon(error, ex);
    }

    /// <summary>Wyjątek, który bywa normalny - tylko ślad na poziomie Trace (nie zaśmieca dziennika).</summary>
    public static void Expected(
        Exception ex,
        string category,
        string reason,
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0,
        [CallerMemberName] string member = "")
    {
        if (!LogSettings.IsEnabled(LogLevel.Trace, category)) return;
        Log.Write(LogLevel.Trace, category, $"{reason} ({ex.GetType().Name}: {ex.Message})", null, null, null, file, line, member);
    }

    /// <summary>
    /// Sprawdzenie założenia. Gdy nie zachodzi: wpis z treścią warunku i miejscem (DSM9002);
    /// w trybie ścisłym - wyjątek od razu.
    /// </summary>
    public static void Assert(
        bool condition,
        string? message = null,
        object? data = null,
        [CallerArgumentExpression(nameof(condition))] string expression = "",
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0,
        [CallerMemberName] string member = "")
    {
        if (condition) return;
        var text = message is null ? $"Assertion failed: `{expression}`" : $"Assertion failed: `{expression}` - {message}";
        var error = Fail.Error(ErrorCodes.AssertionFailed, text, data: data, file: file, line: line, member: member);
        Log.Write(LogLevel.Error, LogCat.Dev, text, data, null, error.Code, file, line, member);
        if (Dev.Strict) throw new DismantleException(error);
    }

    /// <summary>Wartość nie może być null - inaczej błąd z nazwą wyrażenia i miejscem.</summary>
    public static T NotNull<T>(
        T? value,
        string? message = null,
        [CallerArgumentExpression(nameof(value))] string expression = "",
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0,
        [CallerMemberName] string member = "") where T : class
    {
        if (value is not null) return value;
        var text = $"`{expression}` is null{(message is null ? string.Empty : $" - {message}")}";
        throw new DismantleException(Fail.Error(ErrorCodes.AssertionFailed, text, file: file, line: line, member: member));
    }

    /// <summary>
    /// Wyjątki „pierwszej szansy” (także te złapane gdzieś dalej) - w trybie deweloperskim do dziennika,
    /// żeby było widać błędy, które kod po cichu obsługuje. Wyjątki rzucone w kodzie Dismantle: Debug,
    /// pozostałe (biblioteki, system): Trace.
    /// </summary>
    public static void WatchFirstChanceExceptions()
    {
        AppDomain.CurrentDomain.FirstChanceException += (_, e) =>
        {
            if (t_inHandler) return;
            t_inHandler = true;
            try
            {
                var ex = e.Exception;
                var site = ex.TargetSite;
                bool own = site?.DeclaringType?.Namespace?.StartsWith("Dismantle", StringComparison.Ordinal) == true;
                var level = own ? LogLevel.Debug : LogLevel.Trace;
                if (!LogSettings.IsEnabled(level, LogCat.Dev)) return;
                var where = site is null ? "unknown" : $"{site.DeclaringType?.FullName}.{site.Name}";
                Log.Write(level, LogCat.Dev, $"First-chance {ex.GetType().Name}: {ex.Message}", new { thrownIn = where }, null, null, "src/Dismantle/Diagnostics/Diag.cs", 0, "FirstChanceException");
            }
            catch
            {
                // nic - to tylko podgląd
            }
            finally
            {
                t_inHandler = false;
            }
        };
    }

    [ThreadStatic] private static bool t_inHandler;
}
