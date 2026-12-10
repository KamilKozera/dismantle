using System.Collections.Concurrent;

namespace Dismantle.Diagnostics;

/// <summary>Ważność wpisu w dzienniku (od najbardziej szczegółowego).</summary>
public enum LogLevel
{
    Trace = 0,
    Debug = 1,
    Info = 2,
    Warn = 3,
    Error = 4,
    Fatal = 5,
    Off = 6,
}

/// <summary>
/// Kategorie wpisów (części programu). Pozwalają włączyć szczegóły tylko tam, gdzie szukasz problemu,
/// np. <c>DISMANTLE_LOG=info,ocr=trace</c> albo <c>dismantle logs level trace --cat ocr</c>.
/// </summary>
public static class LogCat
{
    public const string App = "app";          // start, zamykanie, akcje, zasobnik
    public const string Config = "config";    // config.json: wczytywanie, zapis, walidacja
    public const string Input = "input";      // haki klawiatury i myszy, klawisz Dismantle
    public const string Render = "render";    // Direct3D, DirectComposition, okna nakładki
    public const string Ocr = "ocr";          // zrzuty ekranu i rozpoznawanie tekstu
    public const string Text = "text";        // linie → akapity → zdania, zaznaczenie pod kursorem
    public const string Uia = "uia";          // element pod myszką (UI Automation)
    public const string Ui = "ui";            // okno ustawień, samouczek, podpowiedzi
    public const string Ipc = "ipc";          // nazwany potok między CLI a działającą aplikacją
    public const string Cli = "cli";          // wiersz poleceń
    public const string Loc = "loc";          // tłumaczenia
    public const string Perf = "perf";        // pamięć, czasy, zasoby
    public const string Dev = "dev";          // tryb deweloperski, wyjątki pierwszej szansy

    public static readonly IReadOnlyList<string> All = [App, Config, Input, Render, Ocr, Text, Uia, Ui, Ipc, Cli, Loc, Perf, Dev];
}

/// <summary>Jeden wpis w dzienniku. Pola są tak dobrane, żeby z samego wpisu dało się trafić do miejsca w kodzie.</summary>
public sealed class LogEntry
{
    public long Seq { get; init; }
    public DateTimeOffset Time { get; init; }
    public LogLevel Level { get; init; }
    public string Category { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;

    /// <summary>Kod błędu z katalogu (np. DSM4002), jeśli wpis dotyczy znanego błędu.</summary>
    public string? Code { get; init; }

    /// <summary>Miejsce w kodzie, które zapisało wpis: „src/Dismantle/Text/TextTracker.cs:113”.</summary>
    public string Source { get; init; } = string.Empty;

    /// <summary>Metoda, która zapisała wpis.</summary>
    public string Member { get; init; } = string.Empty;

    /// <summary>Wątek (nazwa albo numer).</summary>
    public string Thread { get; init; } = string.Empty;

    /// <summary>Dane do wpisu (wartości, rozmiary, identyfikatory) - w JSON jako obiekt.</summary>
    public object? Data { get; init; }

    /// <summary>Wyjątek z typem, komunikatem, HRESULT i stosem wywołań (plik:linia).</summary>
    public ExceptionInfo? Error { get; init; }

    /// <summary>Ile takich samych wpisów z tego miejsca pominięto przed tym (ochrona przed zalewem dziennika).</summary>
    public int Repeated { get; init; }
}

/// <summary>
/// Poziomy dziennika: domyślny i osobne dla kategorii. Ustawiane ze zmiennych środowiskowych
/// (DISMANTLE_LOG / DISMANTLE_LOG_LEVEL), parametru --log, a w działającej aplikacji także z CLI.
/// </summary>
public static class LogSettings
{
    private static readonly ConcurrentDictionary<string, LogLevel> s_categories = new(StringComparer.OrdinalIgnoreCase);
    private static volatile int s_default = (int)LogLevel.Info;
    private static volatile int s_minimum = (int)LogLevel.Info;

    /// <summary>Poziom dla kategorii bez własnego ustawienia.</summary>
    public static LogLevel Default => (LogLevel)s_default;

    /// <summary>Kategorie z własnym poziomem.</summary>
    public static IReadOnlyDictionary<string, LogLevel> Categories => s_categories;

    /// <summary>Wpisy także na stderr (CLI z --verbose, tryb deweloperski w konsoli).</summary>
    public static bool Console { get; set; }

    /// <summary>Najniższy poziom wypisywany na stderr.</summary>
    public static LogLevel ConsoleLevel { get; set; } = LogLevel.Warn;

    /// <summary>Zapis od razu, bez kolejki (krótkie procesy CLI - nic nie może zginąć przy wyjściu).</summary>
    public static bool Synchronous { get; set; }

    /// <summary>Czy w ogóle zapisywać do plików (testy jednostkowe/selftest mogą wyłączyć).</summary>
    public static bool Files { get; set; } = true;

    public static bool IsEnabled(LogLevel level, string category)
    {
        if ((int)level < s_minimum) return false;
        return level >= For(category);
    }

    public static LogLevel For(string category) =>
        s_categories.TryGetValue(category, out var level) ? level : (LogLevel)s_default;

    public static void SetDefault(LogLevel level)
    {
        s_default = (int)level;
        Recompute();
    }

    public static void Set(string category, LogLevel level)
    {
        s_categories[category] = level;
        Recompute();
    }

    public static void Reset(string? category = null)
    {
        if (category is null) s_categories.Clear();
        else s_categories.TryRemove(category, out _);
        Recompute();
    }

    private static void Recompute()
    {
        int min = s_default;
        foreach (var level in s_categories.Values) min = Math.Min(min, (int)level);
        s_minimum = min;
    }

    public static bool TryParseLevel(string? text, out LogLevel level)
    {
        level = LogLevel.Info;
        switch (text?.Trim().ToLowerInvariant())
        {
            case "trace" or "verbose" or "all": level = LogLevel.Trace; return true;
            case "debug": level = LogLevel.Debug; return true;
            case "info" or "information": level = LogLevel.Info; return true;
            case "warn" or "warning": level = LogLevel.Warn; return true;
            case "error": level = LogLevel.Error; return true;
            case "fatal" or "critical": level = LogLevel.Fatal; return true;
            case "off" or "none": level = LogLevel.Off; return true;
            default: return false;
        }
    }

    /// <summary>
    /// Ustawienia w postaci „poziom,kategoria=poziom,…”, np. „debug” albo „info,ocr=trace,render=debug”.
    /// Zwraca opis błędu albo null, gdy wszystko się zgadza.
    /// </summary>
    public static string? Configure(string? spec)
    {
        if (string.IsNullOrWhiteSpace(spec)) return null;
        foreach (var raw in spec.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = raw.Split(['=', ':'], 2, StringSplitOptions.TrimEntries);
            if (parts.Length == 1)
            {
                if (!TryParseLevel(parts[0], out var level))
                    return $"Unknown log level \"{parts[0]}\". Use trace, debug, info, warn, error, fatal or off.";
                SetDefault(level);
                continue;
            }
            if (!LogCat.All.Contains(parts[0], StringComparer.OrdinalIgnoreCase))
                return $"Unknown log category \"{parts[0]}\". Categories: {string.Join(", ", LogCat.All)}.";
            if (!TryParseLevel(parts[1], out var catLevel))
                return $"Unknown log level \"{parts[1]}\" for category \"{parts[0]}\". Use trace, debug, info, warn, error, fatal or off.";
            Set(parts[0].ToLowerInvariant(), catLevel);
        }
        return null;
    }

    /// <summary>Opis bieżących ustawień, np. „info (ocr=trace)”.</summary>
    public static string Describe() =>
        s_categories.IsEmpty
            ? Default.ToString().ToLowerInvariant()
            : $"{Default.ToString().ToLowerInvariant()} ({string.Join(", ", s_categories.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}={kv.Value.ToString().ToLowerInvariant()}"))})";
}
