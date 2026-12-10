using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace Dismantle.Diagnostics;

/// <summary>Kody wyjścia CLI - stałe, opisane w `dismantle help` i AGENTS.md.</summary>
public static class ExitCodes
{
    public const int Ok = 0;
    public const int Failure = 1;        // ogólny błąd wykonania
    public const int Usage = 2;          // zła komenda, brak/zły argument
    public const int NotRunning = 3;     // brak działającej aplikacji
    public const int Timeout = 4;        // aplikacja nie odpowiedziała na czas
    public const int InvalidData = 5;    // zły config.json, zła wartość, nieprzechodząca walidacja
    public const int Unavailable = 6;    // funkcja niedostępna na tym komputerze (OCR, GPU, haki)
    public const int InvalidState = 7;   // teraz się nie da (np. "next" poza trybem tekstu)
    public const int NotFound = 8;       // brak profilu, pliku, raportu
    public const int Internal = 10;      // błąd w kodzie Dismantle (wyjątek, asercja)

    public static readonly IReadOnlyDictionary<int, string> Descriptions = new Dictionary<int, string>
    {
        [Ok] = "success",
        [Failure] = "the operation failed (see the error message)",
        [Usage] = "wrong command, missing or invalid argument",
        [NotRunning] = "no running Dismantle instance",
        [Timeout] = "the running instance did not answer in time",
        [InvalidData] = "invalid data (config.json, value out of range, failed validation)",
        [Unavailable] = "feature unavailable on this PC (OCR language, GPU, input hooks)",
        [InvalidState] = "not possible in the current state (e.g. text navigation outside text mode)",
        [NotFound] = "profile, file or report not found",
        [Internal] = "internal error in Dismantle (exception or failed assertion)",
    };

    /// <summary>Opis kodu wyjścia (także obcych, np. 0xC0000005 przy awarii procesu).</summary>
    public static string Describe(int code) =>
        Descriptions.TryGetValue(code, out var text) ? text
        : code < 0 || code > 0xFFFF ? $"0x{code:X8} ({HResults.Win32(code)})"
        : "unknown exit code";
}

/// <summary>Rodzaj błędu z katalogu: stały kod, nazwa, obszar, kod wyjścia CLI i domyślna wskazówka.</summary>
public sealed class ErrorCode
{
    private static readonly List<ErrorCode> s_all = new();

    internal ErrorCode(string id, string name, string area, int exitCode, string summary, string hint)
    {
        Id = id;
        Name = name;
        Area = area;
        ExitCode = exitCode;
        Summary = summary;
        Hint = hint;
        lock (s_all) s_all.Add(this);
    }

    public string Id { get; }
    public string Name { get; }
    public string Area { get; }
    public int ExitCode { get; }
    public string Summary { get; }
    public string Hint { get; }

    public static IReadOnlyList<ErrorCode> All
    {
        get
        {
            ErrorCodes.EnsureLoaded();
            lock (s_all) return s_all.OrderBy(e => e.Id, StringComparer.Ordinal).ToList();
        }
    }

    public static ErrorCode? Find(string idOrName)
    {
        var key = idOrName.Trim();
        return All.FirstOrDefault(e => e.Id.Equals(key, StringComparison.OrdinalIgnoreCase) || e.Name.Equals(key, StringComparison.OrdinalIgnoreCase));
    }

    public override string ToString() => $"{Id} {Name}";
}

/// <summary>
/// Katalog wszystkich błędów Dismantle. Kody są stałe - można ich szukać w kodzie (grep "DSM4002")
/// i w dzienniku (`dismantle logs tail --code DSM4002`); `dismantle errors` wypisuje całą listę.
/// </summary>
public static class ErrorCodes
{
    internal static void EnsureLoaded() => _ = NotRunning;

    // ---- 1xxx: komunikacja z działającą aplikacją (potok IPC) ----
    public static readonly ErrorCode NotRunning = new("DSM1001", "NotRunning", "ipc", ExitCodes.NotRunning,
        "No running Dismantle instance answered on the command pipe.",
        "Start it with `dismantle start` (or run Dismantle.exe) and retry. With --config-dir, the instance must use the same folder.");
    public static readonly ErrorCode NotResponding = new("DSM1002", "NotResponding", "ipc", ExitCodes.Timeout,
        "Dismantle is running but did not answer in time.",
        "The UI thread may be busy or blocked (e.g. a modal dialog). Retry with a longer --timeout, check `dismantle logs tail`, or restart with `dismantle quit` + `dismantle start`.");
    public static readonly ErrorCode ProtocolError = new("DSM1003", "ProtocolError", "ipc", ExitCodes.Failure,
        "The running instance sent a response the CLI could not read.",
        "The running copy is probably a different version than this CLI. Restart it: `dismantle quit`, then `dismantle start`.");
    public static readonly ErrorCode StartFailed = new("DSM1004", "StartFailed", "ipc", ExitCodes.Failure,
        "Dismantle could not be started.",
        "Check that Dismantle.exe is next to this CLI, then look at `dismantle logs tail --level warn` and `dismantle crashes`.");

    // ---- 2xxx: wiersz poleceń ----
    public static readonly ErrorCode UnknownCommand = new("DSM2001", "UnknownCommand", "cli", ExitCodes.Usage,
        "Unknown command.", "Run `dismantle help` for the list of commands, or `dismantle commands --json` for a machine-readable list.");
    public static readonly ErrorCode MissingArgument = new("DSM2002", "MissingArgument", "cli", ExitCodes.Usage,
        "A required argument is missing.", "Run `dismantle help <command>` to see the usage.");
    public static readonly ErrorCode InvalidArgument = new("DSM2003", "InvalidArgument", "cli", ExitCodes.Usage,
        "An argument has an invalid value.", "Run `dismantle help <command>` to see the accepted values.");
    public static readonly ErrorCode UnknownOption = new("DSM2004", "UnknownOption", "cli", ExitCodes.Usage,
        "Unknown option.", "Run `dismantle help <command>` to see the options of the command.");
    public static readonly ErrorCode DevOnly = new("DSM2005", "DevOnly", "cli", ExitCodes.Usage,
        "This command works only in developer mode.", "Start the app with DISMANTLE_DEV=1 (or `dismantle start --dev`) and pass --dev to the CLI.");
    public static readonly ErrorCode NotFound = new("DSM2006", "NotFound", "cli", ExitCodes.NotFound,
        "The file, folder or report named in the command does not exist.",
        "Check the path or id. Listing commands (`dismantle crashes`, `dismantle config path`) show what exists.");
    public static readonly ErrorCode ConfirmationRequired = new("DSM2007", "ConfirmationRequired", "cli", ExitCodes.Usage,
        "This command replaces or removes data and needs --yes.",
        "Repeat the command with --yes once you are sure.");

    // ---- 3xxx: ustawienia i profile ----
    public static readonly ErrorCode ConfigSyntax = new("DSM3001", "ConfigSyntax", "config", ExitCodes.InvalidData,
        "config.json is not valid JSON.", "Fix the JSON at the reported line and column, or run `dismantle config validate` for all problems. `dismantle config reset` restores defaults.");
    public static readonly ErrorCode ConfigInvalidValue = new("DSM3002", "ConfigInvalidValue", "config", ExitCodes.InvalidData,
        "A setting has a value of the wrong type or out of range.", "Use a value from the allowed range; `dismantle config schema` lists every field with its range.");
    public static readonly ErrorCode ConfigUnknownProperty = new("DSM3003", "ConfigUnknownProperty", "config", ExitCodes.InvalidData,
        "config.json contains a property Dismantle does not know (it is ignored).", "Check the spelling; `dismantle config schema` lists the valid names.");
    public static readonly ErrorCode ConfigWriteFailed = new("DSM3004", "ConfigWriteFailed", "config", ExitCodes.Failure,
        "config.json could not be saved.", "Check that the settings folder exists and is writable (`dismantle config path`), and that no other program locks the file.");
    public static readonly ErrorCode ProfileNotFound = new("DSM3005", "ProfileNotFound", "config", ExitCodes.NotFound,
        "No such profile.", "Refer to profiles by their number (1, 2, …) or exact name; `dismantle profile list` shows them.");
    public static readonly ErrorCode ProfileNameTaken = new("DSM3006", "ProfileNameTaken", "config", ExitCodes.InvalidData,
        "Another profile already has this name.", "Pick a different name; names are compared without regard to letter case.");
    public static readonly ErrorCode LastProfile = new("DSM3007", "LastProfile", "config", ExitCodes.InvalidState,
        "The last profile cannot be deleted.", "Add another profile first (`dismantle profile add <name>`).");
    public static readonly ErrorCode UnknownSetting = new("DSM3008", "UnknownSetting", "config", ExitCodes.Usage,
        "No such setting.", "Run `dismantle config schema` to list all settings and profile fields.");
    public static readonly ErrorCode ConfigReadFailed = new("DSM3009", "ConfigReadFailed", "config", ExitCodes.Failure,
        "config.json could not be read.", "Check that the file exists and is not locked; `dismantle config path` shows where it is.");

    // ---- 4xxx: rozpoznawanie tekstu ----
    public static readonly ErrorCode OcrUnavailable = new("DSM4001", "OcrUnavailable", "ocr", ExitCodes.Unavailable,
        "Windows has no language with text recognition (OCR) installed.", "Add a language in Settings → Time & language → Language & region (its OCR pack installs with it); `dismantle ocr languages` lists what is installed.");
    public static readonly ErrorCode OcrFailed = new("DSM4002", "OcrFailed", "ocr", ExitCodes.Failure,
        "Text recognition failed.", "See the cause below; run `dismantle ocr file <png> --out <dir>` on a saved image to reproduce it without the live screen.");
    public static readonly ErrorCode CaptureFailed = new("DSM4003", "CaptureFailed", "ocr", ExitCodes.Failure,
        "The screen could not be captured.", "This happens on the secure desktop (UAC, lock screen) or with protected content; retry after it is gone.");
    public static readonly ErrorCode ImageLoadFailed = new("DSM4004", "ImageLoadFailed", "ocr", ExitCodes.InvalidData,
        "The image could not be loaded.", "Use a PNG, JPEG or BMP file that exists and is readable.");

    // ---- 5xxx: grafika ----
    public static readonly ErrorCode GpuInitFailed = new("DSM5001", "GpuInitFailed", "render", ExitCodes.Unavailable,
        "The Direct3D 11 device could not be created.", "Update the graphics driver; Dismantle falls back to software rendering (WARP) when possible. `dismantle doctor` checks the GPU.");
    public static readonly ErrorCode RenderFailed = new("DSM5002", "RenderFailed", "render", ExitCodes.Failure,
        "Drawing the overlay failed.", "Dismantle rebuilds the overlay automatically; if it keeps failing, see the cause and `dismantle doctor`.");
    public static readonly ErrorCode GpuDeviceLost = new("DSM5003", "GpuDeviceLost", "render", ExitCodes.Failure,
        "The GPU device was lost (driver update, sleep or a driver crash).", "Usually recovers by itself; if not, restart Dismantle.");

    // ---- 6xxx: klawiatura i mysz ----
    public static readonly ErrorCode KeyboardHookFailed = new("DSM6001", "KeyboardHookFailed", "input", ExitCodes.Unavailable,
        "The global keyboard hook could not be installed; shortcuts do not work.", "Dismantle retries every 2 s. It fails on the secure desktop (UAC, lock screen); if it persists, restart Dismantle.");
    public static readonly ErrorCode MouseHookFailed = new("DSM6002", "MouseHookFailed", "input", ExitCodes.Unavailable,
        "The global mouse hook could not be installed; wheel and drag shortcuts do not work.", "Retry; if it persists, restart Dismantle.");

    // ---- 7xxx: stan aplikacji, elementy ----
    public static readonly ErrorCode UiaFailed = new("DSM7001", "UiaFailed", "uia", ExitCodes.Failure,
        "UI Automation could not read the element under the mouse.", "Some apps do not expose accessibility information; `dismantle uia at <x> <y>` shows what Windows reports.");
    public static readonly ErrorCode InvalidState = new("DSM7002", "InvalidState", "app", ExitCodes.InvalidState,
        "This is not possible in the current state.", "See the message for what has to change first (`dismantle status` shows the current state).");
    public static readonly ErrorCode AutostartFailed = new("DSM7003", "AutostartFailed", "app", ExitCodes.Failure,
        "The autostart entry could not be changed.", "Check access to HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Run (security software may block it).");

    // ---- 8xxx: okna, tłumaczenia ----
    public static readonly ErrorCode WindowFailed = new("DSM8001", "WindowFailed", "ui", ExitCodes.Failure,
        "A Dismantle window could not be opened.", "See the cause; `dismantle ui snapshot <dir>` renders the windows offscreen and usually reproduces the problem.");
    public static readonly ErrorCode TranslationMissing = new("DSM8002", "TranslationMissing", "loc", ExitCodes.InvalidData,
        "A translation file is missing keys or placeholders.", "Compare the file with en.json; `dismantle selftest` lists every difference.");

    // ---- 9xxx: błędy w kodzie ----
    public static readonly ErrorCode Unexpected = new("DSM9001", "Unexpected", "internal", ExitCodes.Internal,
        "An unexpected exception occurred (a bug in Dismantle).", "The origin line points to the code that failed; the crash report (`dismantle crashes show latest`) has the full context.");
    public static readonly ErrorCode AssertionFailed = new("DSM9002", "AssertionFailed", "internal", ExitCodes.Internal,
        "An internal consistency check failed (a bug in Dismantle).", "The expression and location show which assumption was wrong.");
    public static readonly ErrorCode Crash = new("DSM9003", "Crash", "internal", ExitCodes.Internal,
        "Dismantle crashed with an unhandled exception.", "Open the crash report (`dismantle crashes show latest`) - it contains the stack with file:line and the last log entries.");
}

/// <summary>
/// Błąd z pełnym kontekstem: kod z katalogu, czytelny opis, jak naprawić, gdzie w kodzie powstał,
/// dane (wartości, które doprowadziły do błędu) i przyczyna (wyjątek ze stosem).
/// </summary>
public sealed class DismantleError
{
    public string Code { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
    public string? Hint { get; init; }

    /// <summary>Miejsce w kodzie, które zgłosiło błąd: „src/Dismantle/Cli/ProfileCommands.cs:88”.</summary>
    public string? Source { get; init; }
    public string? Member { get; init; }
    public object? Data { get; init; }
    public ExceptionInfo? Cause { get; init; }
    public int ExitCode { get; init; } = ExitCodes.Failure;

    /// <summary>Tekst dla człowieka (CLI na stderr, dziennik).</summary>
    public string Format(bool verbose = false)
    {
        var sb = new StringBuilder();
        sb.Append("error ").Append(Code).Append(' ').Append(Name).Append(": ").AppendLine(Message);
        if (!string.IsNullOrWhiteSpace(Hint)) sb.Append("  hint:  ").AppendLine(Hint);
        if (Source is not null) sb.Append("  at:    ").Append(Source).AppendLine(Member is null ? string.Empty : $" ({Member})");
        if (Data is not null) sb.Append("  data:  ").AppendLine(Json.Compact(Data));
        if (Cause is not null)
        {
            sb.Append("  cause: ").AppendLine(Cause.Summary);
            if (Cause.Origin is not null) sb.Append("  origin: ").AppendLine(Cause.Origin);
            if (verbose) sb.AppendLine(Cause.Format("    "));
        }
        return sb.ToString().TrimEnd();
    }

    public override string ToString() => Format();
}

/// <summary>Wyjątek niosący <see cref="DismantleError"/> - rzucany przez <see cref="Fail"/>.</summary>
public sealed class DismantleException : Exception
{
    public DismantleException(DismantleError error, Exception? inner = null) : base($"{error.Code} {error.Name}: {error.Message}", inner)
    {
        Error = error;
    }

    public DismantleError Error { get; }
}

/// <summary>
/// Szybkie zgłaszanie błędów z kontekstem: <c>throw Fail.Because(ErrorCodes.ProfileNotFound, "…", hint: "…", data: new { name })</c>.
/// Miejsce w kodzie (plik, linia, metoda) dopisuje się samo.
/// </summary>
public static class Fail
{
    public static DismantleException Because(
        ErrorCode code,
        string message,
        string? hint = null,
        object? data = null,
        Exception? cause = null,
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0,
        [CallerMemberName] string member = "")
    {
        return new DismantleException(Error(code, message, hint, data, cause, file, line, member), cause);
    }

    public static DismantleError Error(
        ErrorCode code,
        string message,
        string? hint = null,
        object? data = null,
        Exception? cause = null,
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0,
        [CallerMemberName] string member = "")
    {
        return new DismantleError
        {
            Code = code.Id,
            Name = code.Name,
            Message = message,
            Hint = hint ?? code.Hint,
            Source = SourceInfo.Location(file, line),
            Member = member,
            Data = data,
            Cause = cause is null ? null : ExceptionInfo.From(cause),
            ExitCode = code.ExitCode,
        };
    }

    /// <summary>Dowolny wyjątek jako DismantleError (DismantleException zachowuje swój błąd).</summary>
    public static DismantleError From(Exception ex, string context, [CallerFilePath] string file = "", [CallerLineNumber] int line = 0, [CallerMemberName] string member = "")
    {
        if (ex is DismantleException de) return de.Error;
        var info = ExceptionInfo.From(ex);
        return new DismantleError
        {
            Code = ErrorCodes.Unexpected.Id,
            Name = ErrorCodes.Unexpected.Name,
            Message = $"{context}: {info.Summary}",
            Hint = info.Origin is null ? ErrorCodes.Unexpected.Hint : $"The failure starts at {info.Origin}. {ErrorCodes.Unexpected.Hint}",
            Source = SourceInfo.Location(file, line),
            Member = member,
            Cause = info,
            ExitCode = ExitCodes.Internal,
        };
    }
}

/// <summary>Wspólne ustawienia JSON (CLI, potok, dziennik, raporty awarii).</summary>
public static class Json
{
    public static readonly JsonSerializerOptions Indented = Create(true);
    public static readonly JsonSerializerOptions Lines = Create(false);

    private static JsonSerializerOptions Create(bool indented) => new()
    {
        WriteIndented = indented,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DictionaryKeyPolicy = null,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals,
        ReferenceHandler = System.Text.Json.Serialization.ReferenceHandler.IgnoreCycles,
    };

    /// <summary>Krótki JSON w jednej linii; przy problemach z serializacją - ToString.</summary>
    public static string Compact(object? value)
    {
        if (value is null) return "null";
        try { return JsonSerializer.Serialize(value, Lines); }
        catch (Exception ex) { return $"{value} (not serializable: {ex.GetType().Name})"; }
    }
}
