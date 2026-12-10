using System.IO;
using System.Text;
using System.Text.Json;

namespace Dismantle.Diagnostics;

/// <summary>
/// Gdzie trafiają wpisy: bufor w pamięci (od razu), stderr (jeśli włączony) i pliki na dysku -
/// paczkami co 300 ms na wątku z puli (wątek renderujący nie czeka na dysk). Błędy i krótkie procesy CLI
/// zapisują od razu, żeby nic nie zginęło przy awarii.
/// </summary>
internal static class LogPipeline
{
    private const int RingSize = 500;
    private const long MaxTextBytes = 2 * 1024 * 1024;
    private const long MaxJsonBytes = 4 * 1024 * 1024;

    private static readonly object s_lock = new();
    private static readonly object s_fileLock = new();
    private static readonly LogEntry[] s_ring = new LogEntry[RingSize];
    private static int s_ringNext;
    private static int s_ringCount;
    private static readonly List<LogEntry> s_pending = new();
    private static Timer? s_timer;
    private static bool s_scheduled;
    private static bool s_exitHooked;

    /// <summary>Wywoływane po każdym wpisie (np. podgląd na żywo przez potok IPC).</summary>
    public static event Action<LogEntry>? Written;

    public static void Enqueue(LogEntry entry)
    {
        lock (s_lock)
        {
            s_ring[s_ringNext] = entry;
            s_ringNext = (s_ringNext + 1) % RingSize;
            if (s_ringCount < RingSize) s_ringCount++;
            if (LogSettings.Files) s_pending.Add(entry);
            if (!s_exitHooked)
            {
                s_exitHooked = true;
                AppDomain.CurrentDomain.ProcessExit += (_, _) => Flush();
            }
        }

        if (LogSettings.Console && entry.Level >= LogSettings.ConsoleLevel) WriteConsole(entry);
        if (System.Diagnostics.Debugger.IsAttached) System.Diagnostics.Debug.WriteLine(TextFormat.Entry(entry));
        try { Written?.Invoke(entry); } catch { /* podgląd na żywo nie może psuć dziennika */ }

        if (!LogSettings.Files) return;
        if (LogSettings.Synchronous || entry.Level >= LogLevel.Error) Flush();
        else Schedule();
    }

    public static IReadOnlyList<LogEntry> Recent(int max)
    {
        lock (s_lock)
        {
            int count = Math.Min(max, s_ringCount);
            var result = new List<LogEntry>(count);
            int start = (s_ringNext - count + RingSize) % RingSize;
            for (int i = 0; i < count; i++) result.Add(s_ring[(start + i) % RingSize]);
            return result;
        }
    }

    private static void Schedule()
    {
        lock (s_lock)
        {
            if (s_scheduled) return;
            s_scheduled = true;
            s_timer ??= new Timer(_ => Flush(), null, Timeout.Infinite, Timeout.Infinite);
            s_timer.Change(300, Timeout.Infinite);
        }
    }

    public static void Flush()
    {
        List<LogEntry> batch;
        lock (s_lock)
        {
            s_scheduled = false;
            if (s_pending.Count == 0) return;
            batch = new List<LogEntry>(s_pending);
            s_pending.Clear();
        }

        lock (s_fileLock)
        {
            try
            {
                Directory.CreateDirectory(Util.AppPaths.Directory);
                var text = new StringBuilder();
                var json = new StringBuilder();
                foreach (var e in batch)
                {
                    text.AppendLine(TextFormat.Entry(e));
                    json.AppendLine(JsonFormat.Entry(e));
                }
                Append(Util.AppPaths.LogFile, text.ToString(), MaxTextBytes);
                Append(Util.AppPaths.JsonLogFile, json.ToString(), MaxJsonBytes);
            }
            catch (Exception ex)
            {
                // Brak dostępu do folderu, dysk pełny… - dziennik nie może wywrócić aplikacji.
                System.Diagnostics.Debug.WriteLine($"Dismantle: cannot write log files: {ex.Message}");
            }
        }
    }

    /// <summary>Dopisz do pliku; gdy przekroczy limit - obecny staje się „.1”, a zapis idzie do nowego.</summary>
    private static void Append(string path, string content, long maxBytes)
    {
        var info = new FileInfo(path);
        if (info.Exists && info.Length > maxBytes)
        {
            var old = path + ".1";
            File.Move(path, old, overwrite: true);
        }
        using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        var bytes = Encoding.UTF8.GetBytes(content);
        stream.Write(bytes, 0, bytes.Length);
    }

    private static readonly object s_consoleLock = new();

    private static void WriteConsole(LogEntry e)
    {
        lock (s_consoleLock)
        {
            try
            {
                var err = Console.Error;
                var color = e.Level switch
                {
                    LogLevel.Fatal or LogLevel.Error => ConsoleColor.Red,
                    LogLevel.Warn => ConsoleColor.Yellow,
                    LogLevel.Info => ConsoleColor.Gray,
                    _ => ConsoleColor.DarkGray,
                };
                bool colored = !Console.IsErrorRedirected;
                if (colored) Console.ForegroundColor = color;
                err.WriteLine(TextFormat.Entry(e));
                if (colored) Console.ResetColor();
            }
            catch
            {
                // Brak konsoli - trudno.
            }
        }
    }
}

/// <summary>Format tekstowy: „2026-12-10 16:40:01.123 WARN  ocr     Komunikat  ← src/…/Plik.cs:113 Metoda [wątek] {dane}”.</summary>
public static class TextFormat
{
    public static string Entry(LogEntry e)
    {
        var sb = new StringBuilder(160);
        sb.Append(e.Time.ToString("yyyy-MM-dd HH:mm:ss.fff"))
          .Append(' ').Append(Level(e.Level))
          .Append(' ').Append(e.Category.PadRight(6))
          .Append(' ');
        if (e.Code is not null) sb.Append(e.Code).Append(' ');
        sb.Append(e.Message);
        if (e.Repeated > 0) sb.Append($" (+{e.Repeated} similar suppressed)");
        sb.Append("  ← ").Append(e.Source);
        if (!string.IsNullOrEmpty(e.Member)) sb.Append(' ').Append(e.Member);
        sb.Append(" [").Append(e.Thread).Append(']');
        if (e.Data is not null) sb.Append(' ').Append(Json.Compact(e.Data));
        if (e.Error is not null) sb.AppendLine().Append(e.Error.Format("    "));
        return sb.ToString();
    }

    public static string Level(LogLevel level) => level switch
    {
        LogLevel.Trace => "TRACE",
        LogLevel.Debug => "DEBUG",
        LogLevel.Info => "INFO ",
        LogLevel.Warn => "WARN ",
        LogLevel.Error => "ERROR",
        LogLevel.Fatal => "FATAL",
        _ => "?    ",
    };
}

/// <summary>
/// Format JSON Lines (dismantle.jsonl) - stabilne nazwy pól, opisane w AGENTS.md:
/// seq, time, level, cat, msg, code, src, fn, thread, data, error{type,message,hresult,origin,stack,inner}, repeated.
/// </summary>
public static class JsonFormat
{
    public static string Entry(LogEntry e)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>(256);
        using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            Write(w, e);
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    public static void Write(Utf8JsonWriter w, LogEntry e)
    {
        w.WriteStartObject();
        w.WriteNumber("seq", e.Seq);
        w.WriteString("time", e.Time);
        w.WriteString("level", e.Level.ToString().ToLowerInvariant());
        w.WriteString("cat", e.Category);
        w.WriteString("msg", e.Message);
        if (e.Code is not null) w.WriteString("code", e.Code);
        w.WriteString("src", e.Source);
        if (!string.IsNullOrEmpty(e.Member)) w.WriteString("fn", e.Member);
        w.WriteString("thread", e.Thread);
        if (e.Repeated > 0) w.WriteNumber("repeated", e.Repeated);
        if (e.Data is not null)
        {
            w.WritePropertyName("data");
            try { JsonSerializer.Serialize(w, e.Data, e.Data.GetType(), Json.Lines); }
            catch { w.WriteStringValue(e.Data.ToString()); }
        }
        if (e.Error is not null)
        {
            w.WritePropertyName("error");
            JsonSerializer.Serialize(w, e.Error, Json.Lines);
        }
        w.WriteEndObject();
    }

    /// <summary>Odczyt wpisu z linii pliku dismantle.jsonl (do `dismantle logs tail`).</summary>
    public static LogLine? Parse(string line)
    {
        try { return JsonSerializer.Deserialize<LogLine>(line, Json.Lines); }
        catch { return null; }
    }
}

/// <summary>Wpis odczytany z pliku JSONL (dane i błąd zostają jako surowy JSON).</summary>
public sealed class LogLine
{
    public long Seq { get; set; }
    public DateTimeOffset Time { get; set; }
    public string Level { get; set; } = "info";
    public string Cat { get; set; } = string.Empty;
    public string Msg { get; set; } = string.Empty;
    public string? Code { get; set; }
    public string Src { get; set; } = string.Empty;
    public string? Fn { get; set; }
    public string Thread { get; set; } = string.Empty;
    public int Repeated { get; set; }
    public JsonElement? Data { get; set; }
    public ExceptionInfo? Error { get; set; }

    public LogLevel ParsedLevel => LogSettings.TryParseLevel(Level, out var l) ? l : LogLevel.Info;

    public LogEntry ToEntry() => new()
    {
        Seq = Seq,
        Time = Time,
        Level = ParsedLevel,
        Category = Cat,
        Message = Msg,
        Code = Code,
        Source = Src,
        Member = Fn ?? string.Empty,
        Thread = Thread,
        Data = Data,
        Error = Error,
        Repeated = Repeated,
    };
}
