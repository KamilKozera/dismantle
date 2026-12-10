using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

namespace Dismantle.Diagnostics;

/// <summary>
/// Dziennik Dismantle. Każdy wpis zapisuje automatycznie miejsce w kodzie (plik:linia, metoda) i wątek.
/// Trafia do trzech miejsc:
/// <list type="bullet">
/// <item><c>dismantle.log</c> - dla ludzi (jedna linia na wpis, wyjątki ze stosem pod spodem),</item>
/// <item><c>dismantle.jsonl</c> - dla narzędzi i modeli AI (jeden obiekt JSON na linię),</item>
/// <item>bufor ostatnich wpisów w pamięci - `dismantle logs tail --live`, raporty awarii.</item>
/// </list>
/// Użycie: <c>Log.Info(LogCat.Ocr, "Recognized text", new { lines = 12, ms = 48 })</c>,
/// <c>Log.Error(LogCat.Render, "Present failed", ex, code: ErrorCodes.RenderFailed.Id)</c>.
/// </summary>
public static class Log
{
    private static long s_seq;

    public static void Trace(string category, string message, object? data = null,
        [CallerFilePath] string file = "", [CallerLineNumber] int line = 0, [CallerMemberName] string member = "")
        => Write(LogLevel.Trace, category, message, data, null, null, file, line, member);

    public static void Debug(string category, string message, object? data = null,
        [CallerFilePath] string file = "", [CallerLineNumber] int line = 0, [CallerMemberName] string member = "")
        => Write(LogLevel.Debug, category, message, data, null, null, file, line, member);

    public static void Info(string category, string message, object? data = null,
        [CallerFilePath] string file = "", [CallerLineNumber] int line = 0, [CallerMemberName] string member = "")
        => Write(LogLevel.Info, category, message, data, null, null, file, line, member);

    public static void Warn(string category, string message, object? data = null, Exception? ex = null, string? code = null,
        [CallerFilePath] string file = "", [CallerLineNumber] int line = 0, [CallerMemberName] string member = "")
        => Write(LogLevel.Warn, category, message, data, ex, code, file, line, member);

    public static void Error(string category, string message, Exception? ex = null, object? data = null, string? code = null,
        [CallerFilePath] string file = "", [CallerLineNumber] int line = 0, [CallerMemberName] string member = "")
        => Write(LogLevel.Error, category, message, data, ex, code, file, line, member);

    public static void Fatal(string category, string message, Exception? ex = null, object? data = null, string? code = null,
        [CallerFilePath] string file = "", [CallerLineNumber] int line = 0, [CallerMemberName] string member = "")
        => Write(LogLevel.Fatal, category, message, data, ex, code, file, line, member);

    /// <summary>Zapisz gotowy błąd z katalogu (DismantleError) - z jego kodem, danymi i miejscem powstania.</summary>
    public static void Problem(LogLevel level, string category, DismantleError error)
    {
        if (!LogSettings.IsEnabled(level, category)) return;
        var (file, line) = SplitSource(error.Source);
        Enqueue(new LogEntry
        {
            Seq = Interlocked.Increment(ref s_seq),
            Time = DateTimeOffset.Now,
            Level = level,
            Category = category,
            Message = error.Hint is null ? error.Message : $"{error.Message} Hint: {error.Hint}",
            Code = error.Code,
            Source = line > 0 ? $"{file}:{line}" : file,
            Member = error.Member ?? string.Empty,
            Thread = ThreadName(),
            Data = error.Data,
            Error = error.Cause,
        }, sourceKey: error.Source ?? error.Code);
    }

    public static bool IsEnabled(LogLevel level, string category) => LogSettings.IsEnabled(level, category);

    public static void Write(LogLevel level, string category, string message, object? data, Exception? ex, string? code,
        string file, int line, string member)
    {
        if (!LogSettings.IsEnabled(level, category)) return;
        try
        {
            var source = SourceInfo.Location(file, line);
            Enqueue(new LogEntry
            {
                Seq = Interlocked.Increment(ref s_seq),
                Time = DateTimeOffset.Now,
                Level = level,
                Category = category,
                Message = message,
                Code = code ?? (ex as DismantleException)?.Error.Code,
                Source = source,
                Member = member,
                Thread = ThreadName(),
                Data = data,
                Error = ex is null ? null : ExceptionInfo.From(ex),
            }, sourceKey: source);
        }
        catch (Exception fail)
        {
            // Dziennik nigdy nie może wywrócić aplikacji - ale niech chociaż debugger zobaczy problem.
            System.Diagnostics.Debug.WriteLine($"Dismantle log failure: {fail}");
        }
    }

    /// <summary>Zapisz zaległe wpisy na dysk teraz (przed wyjściem, przy awarii).</summary>
    public static void Flush() => LogPipeline.Flush();

    /// <summary>Ostatnie wpisy z pamięci (najnowsze na końcu).</summary>
    public static IReadOnlyList<LogEntry> Recent(int max = 200) => LogPipeline.Recent(max);

    private static void Enqueue(LogEntry entry, string sourceKey)
    {
        if (Throttle.Suppress(entry, sourceKey, out int repeated)) return;
        LogPipeline.Enqueue(repeated == 0 ? entry : new LogEntry
        {
            Seq = entry.Seq,
            Time = entry.Time,
            Level = entry.Level,
            Category = entry.Category,
            Message = entry.Message,
            Code = entry.Code,
            Source = entry.Source,
            Member = entry.Member,
            Thread = entry.Thread,
            Data = entry.Data,
            Error = entry.Error,
            Repeated = repeated,
        });
    }

    private static (string File, int Line) SplitSource(string? source)
    {
        if (string.IsNullOrEmpty(source)) return (string.Empty, 0);
        int colon = source.LastIndexOf(':');
        return colon > 0 && int.TryParse(source[(colon + 1)..], out var line) ? (source[..colon], line) : (source, 0);
    }

    private static string ThreadName()
    {
        var t = System.Threading.Thread.CurrentThread;
        return string.IsNullOrEmpty(t.Name) ? $"#{t.ManagedThreadId}" : t.Name!;
    }

    /// <summary>
    /// Ochrona przed zalewem: ten sam wpis z tego samego miejsca w kodzie najwyżej 5 razy na 10 s.
    /// Pominięte wpisy są policzone - następny przepuszczony wpis ma Repeated = liczba pominiętych.
    /// </summary>
    private static class Throttle
    {
        private const int Burst = 5;
        private static readonly TimeSpan Window = TimeSpan.FromSeconds(10);
        private static readonly ConcurrentDictionary<string, State> s_states = new();

        private sealed class State
        {
            public DateTimeOffset WindowStart;
            public int Count;
            public int Suppressed;
        }

        public static bool Suppress(LogEntry entry, string sourceKey, out int repeated)
        {
            repeated = 0;
            if (entry.Level >= LogLevel.Fatal) return false;
            var key = $"{(int)entry.Level}|{entry.Category}|{sourceKey}";
            var state = s_states.GetOrAdd(key, _ => new State { WindowStart = entry.Time });
            lock (state)
            {
                if (entry.Time - state.WindowStart > Window)
                {
                    repeated = state.Suppressed;
                    state.WindowStart = entry.Time;
                    state.Count = 1;
                    state.Suppressed = 0;
                    return false;
                }
                if (state.Count < Burst)
                {
                    state.Count++;
                    return false;
                }
                state.Suppressed++;
                return true;
            }
        }
    }
}
