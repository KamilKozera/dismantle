using System.Globalization;
using System.Runtime.CompilerServices;
using System.IO;
using System.Text;
using System.Text.Json;
using Dismantle.Config;
using Dismantle.Diagnostics;
using Dismantle.Ipc;

namespace Dismantle.Cli;

/// <summary>Gdzie komenda się wykonuje.</summary>
internal enum Target
{
    /// <summary>W procesie CLI (narzędzia, pliki, diagnostyka).</summary>
    Local,
    /// <summary>W działającej aplikacji, przez nazwany potok (stan na żywo).</summary>
    Instance,
    /// <summary>W działającej aplikacji, jeśli działa; inaczej bezpośrednio na config.json.</summary>
    Hybrid,
}

internal sealed class ArgDef
{
    public required string Name { get; init; }
    public required string Help { get; init; }
    public bool Required { get; init; } = true;
    public string[]? Choices { get; init; }
    public bool Variadic { get; init; }
}

internal sealed class OptDef
{
    /// <summary>Nazwa bez kresek, np. "profile" (w wierszu poleceń: --profile).</summary>
    public required string Name { get; init; }
    public string? Short { get; init; }
    public required string Help { get; init; }
    /// <summary>Nazwa wartości w pomocy (null = przełącznik bez wartości).</summary>
    public string? Value { get; init; }
    public string[]? Choices { get; init; }
    public bool IsFlag => Value is null;
}

/// <summary>Definicja komendy: z niej powstają parser, pomoc, `commands --json` i obsługa po stronie aplikacji.</summary>
internal sealed class CommandDef
{
    public required string Path { get; init; }
    public required string Group { get; init; }
    public required string Summary { get; init; }
    public string? Details { get; init; }
    public Target Target { get; init; } = Target.Local;
    public ArgDef[] Args { get; init; } = [];
    public OptDef[] Options { get; init; } = [];
    public string[] Examples { get; init; } = [];
    public bool DevOnly { get; init; }
    public required Func<CommandContext, object?> Run { get; init; }
    /// <summary>Własny tekst wyniku (bez --json). Domyślnie: ogólny wydruk JSON jako „klucz: wartość”.</summary>
    public Func<JsonElement, string>? Text { get; init; }

    public string Usage
    {
        get
        {
            var sb = new StringBuilder("dismantle ").Append(Path);
            foreach (var a in Args)
                sb.Append(' ').Append(a.Required ? $"<{a.Name}>" : $"[{a.Name}]").Append(a.Variadic ? "..." : string.Empty);
            foreach (var o in Options)
                sb.Append(" [--").Append(o.Name).Append(o.IsFlag ? string.Empty : $" <{o.Value}>").Append(']');
            return sb.ToString();
        }
    }
}

/// <summary>Sparsowane argumenty i opcje komendy (wartości tekstowe - typy sprawdzają metody poniżej).</summary>
internal sealed class ParsedArgs
{
    public ParsedArgs(CommandDef command, Dictionary<string, string?>? values = null, List<string>? rest = null)
    {
        Command = command;
        Values = values ?? new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        Rest = rest ?? new List<string>();
    }

    public CommandDef Command { get; }
    public Dictionary<string, string?> Values { get; }
    public List<string> Rest { get; }

    public string? this[string name] => Values.TryGetValue(name, out var v) ? v : null;
    public bool Has(string name) => Values.ContainsKey(name);
    public bool Flag(string name) => Values.TryGetValue(name, out var v) && !(v is "false" or "0" or "no" or "off");

    // Metody poniżej przekazują miejsce wywołania: błąd wskazuje linię komendy, która czyta argument.
    public string Require(string name,
        [CallerFilePath] string file = "", [CallerLineNumber] int line = 0, [CallerMemberName] string member = "") =>
        this[name] is { Length: > 0 } v ? v : throw Fail.Because(ErrorCodes.MissingArgument,
            $"Missing <{name}> for `dismantle {Command.Path}`.", hint: $"Usage: {Command.Usage}", data: new { command = Command.Path, argument = name },
            file: file, line: line, member: member);

    public int Int(string name, int fallback, int min = int.MinValue, int max = int.MaxValue,
        [CallerFilePath] string file = "", [CallerLineNumber] int line = 0, [CallerMemberName] string member = "")
    {
        var raw = this[name];
        if (raw is null) return fallback;
        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v))
            throw Invalid(name, raw, $"Expected a whole number{Range(min, max)}.", file, line, member);
        if (v < min || v > max) throw Invalid(name, raw, $"Out of range{Range(min, max)}.", file, line, member);
        return v;
    }

    public double Double(string name, double fallback, double min = double.MinValue, double max = double.MaxValue,
        [CallerFilePath] string file = "", [CallerLineNumber] int line = 0, [CallerMemberName] string member = "")
    {
        var raw = this[name];
        if (raw is null) return fallback;
        if (!double.TryParse(raw.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || !double.IsFinite(v))
            throw Invalid(name, raw, $"Expected a number{Range(min, max)}.", file, line, member);
        if (v < min || v > max) throw Invalid(name, raw, $"Out of range{Range(min, max)}.", file, line, member);
        return v;
    }

    public T Enum<T>(string name, T fallback,
        [CallerFilePath] string file = "", [CallerLineNumber] int line = 0, [CallerMemberName] string member = "") where T : struct, System.Enum
    {
        var raw = this[name];
        if (raw is null) return fallback;
        return FieldDef.ParseEnum(typeof(T), raw) is T value
            ? value
            : throw Invalid(name, raw, $"Expected one of: {string.Join(", ", System.Enum.GetNames<T>().Select(FieldDef.Camel))}.{ConfigSchema.DidYouMean(raw, System.Enum.GetNames<T>())}", file, line, member);
    }

    public DismantleException Invalid(string name, string raw, string expected,
        [CallerFilePath] string file = "", [CallerLineNumber] int line = 0, [CallerMemberName] string member = "") =>
        Fail.Because(ErrorCodes.InvalidArgument, $"Invalid value \"{raw}\" for {name} in `dismantle {Command.Path}`. {expected}",
            hint: $"Usage: {Command.Usage}", data: new { command = Command.Path, argument = name, value = raw }, file: file, line: line, member: member);

    private static string Range(double min, double max) =>
        min > double.MinValue / 2 && max < double.MaxValue / 2 ? $" between {min.ToString(CultureInfo.InvariantCulture)} and {max.ToString(CultureInfo.InvariantCulture)}" : string.Empty;
}

/// <summary>Kontekst wykonania: argumenty, działająca aplikacja (gdy komenda idzie przez potok) albo lokalne ustawienia.</summary>
internal sealed class CommandContext
{
    private ConfigStore? _localStore;

    public required ParsedArgs Args { get; init; }
    public DismantleApp? App { get; init; }
    public bool Verbose { get; init; }

    /// <summary>Limit czekania na działającą aplikację (--timeout), np. dla `start` i `quit`.</summary>
    public int Timeout { get; init; } = 5000;

    /// <summary>Czy --timeout podano jawnie (komendy z dłuższym domyślnym czasem, jak `start`, wtedy go słuchają).</summary>
    public bool TimeoutGiven { get; init; }

    /// <summary>Kod wyjścia, gdy wynik jest „poprawny, ale z problemem” (np. walidacja z błędami).</summary>
    public int? ExitCode { get; set; }

    public bool Live => App is not null;

    public DismantleApp RequireApp() => App ?? throw Fail.Because(ErrorCodes.NotRunning,
        $"`dismantle {Args.Command.Path}` needs the running app.", data: new { command = Args.Command.Path });

    /// <summary>Ustawienia: z działającej aplikacji albo wczytane z pliku (bez zmiany pliku do <see cref="Commit"/>).</summary>
    public ConfigStore Store
    {
        get
        {
            if (App is not null) return App.Store;
            if (_localStore is null)
            {
                _localStore = new ConfigStore(new SynchronizationContext());
                _localStore.LoadQuiet(createIfMissing: false);
            }
            return _localStore;
        }
    }

    /// <summary>Zastosuj i zapisz zmiany ustawień (w aplikacji: odśwież nakładkę, zasobnik, okno ustawień).</summary>
    public void Commit()
    {
        if (App is not null) App.ConfigEdited();
        else Store.Save();
    }
}

/// <summary>Opcje wspólne dla wszystkich komend.</summary>
internal sealed class GlobalOptions
{
    public bool Json { get; set; }
    public bool Quiet { get; set; }
    public bool Verbose { get; set; }
    public bool Help { get; set; }
    public bool NoColor { get; set; }
    public int TimeoutMs { get; set; } = 5000;
    public bool TimeoutGiven { get; set; }
    public string? ConfigDir { get; set; }
    public string? Log { get; set; }

    public static readonly OptDef[] Definitions =
    [
        new() { Name = "json", Help = "Machine-readable output: one JSON object {ok, command, data | error} on stdout." },
        new() { Name = "quiet", Short = "q", Help = "Print nothing on success (errors still go to stderr)." },
        new() { Name = "verbose", Short = "v", Help = "More detail: debug log entries on stderr, full stacks in errors." },
        new() { Name = "timeout", Value = "ms", Help = "How long to wait for the running app (default 5000)." },
        new() { Name = "config-dir", Value = "dir", Help = "Use another settings folder (and the instance that uses it), like DISMANTLE_CONFIG_DIR." },
        new() { Name = "dev", Help = "Developer mode for this CLI process (and `start`): debug logs, fail fast." },
        new() { Name = "log", Value = "spec", Help = "Log levels for this process, e.g. debug or info,ocr=trace." },
        new() { Name = "no-color", Help = "No colors on the console." },
        new() { Name = "help", Short = "h", Help = "Show help for the command." },
    ];

    /// <summary>Wyjmij opcje globalne z argumentów (mogą stać przed albo po komendzie).</summary>
    public static GlobalOptions Extract(List<string> args)
    {
        var g = new GlobalOptions();
        for (int i = 0; i < args.Count; i++)
        {
            var a = args[i];
            string name;
            string? inline = null;
            if (a.StartsWith("--", StringComparison.Ordinal))
            {
                name = a[2..];
                int eq = name.IndexOf('=');
                if (eq >= 0)
                {
                    inline = name[(eq + 1)..];
                    name = name[..eq];
                }
            }
            else if (a is "-q" or "-v" or "-h" or "-?" or "/?") name = a switch { "-q" => "quiet", "-v" => "verbose", _ => "help" };
            else continue;

            string? Value()
            {
                if (inline is not null) return inline;
                if (i + 1 >= args.Count) throw Fail.Because(ErrorCodes.MissingArgument, $"--{name} needs a value.", hint: "Example: --timeout 10000");
                var v = args[i + 1];
                args.RemoveAt(i + 1);
                return v;
            }

            bool known = true;
            switch (name.ToLowerInvariant())
            {
                case "json": g.Json = true; break;
                case "quiet": g.Quiet = true; break;
                case "verbose": g.Verbose = true; break;
                case "help": g.Help = true; break;
                case "dev": break; // obsłużone wcześniej (Dev.Initialize)
                case "no-color": g.NoColor = true; break;
                case "timeout":
                    var t = Value();
                    if (!int.TryParse(t, out var ms) || ms < 100 || ms > 600_000)
                        throw Fail.Because(ErrorCodes.InvalidArgument, $"Invalid --timeout \"{t}\". Expected milliseconds between 100 and 600000.");
                    g.TimeoutMs = ms;
                    g.TimeoutGiven = true;
                    break;
                case "config-dir": g.ConfigDir = Value(); break;
                case "log": g.Log = Value(); break;
                default: known = false; break;
            }
            if (!known) continue;
            args.RemoveAt(i);
            i--;
        }
        return g;
    }
}

/// <summary>Parser: najdłuższa pasująca ścieżka komendy, potem opcje i argumenty pozycyjne.</summary>
internal static class CliParser
{
    public static ParsedArgs Parse(List<string> tokens)
    {
        // 1. Komenda: najdłuższy prefiks słów, który jest znaną komendą.
        int words = tokens.TakeWhile(t => !t.StartsWith('-') || IsNumber(t)).Count();
        CommandDef? def = null;
        int used = 0;
        for (int n = Math.Min(words, 3); n >= 1 && def is null; n--)
        {
            var path = string.Join(' ', tokens.Take(n)).ToLowerInvariant();
            def = Commands.Find(path);
            if (def is not null) used = n;
        }
        if (def is null) throw UnknownCommand(tokens);

        // 2. Opcje i argumenty pozycyjne.
        var parsed = new ParsedArgs(def);
        var positional = new List<string>();
        for (int i = used; i < tokens.Count; i++)
        {
            var t = tokens[i];
            if ((t.StartsWith("--", StringComparison.Ordinal) || (t.StartsWith('-') && t.Length == 2 && char.IsLetter(t[1]))) && !IsNumber(t))
            {
                string name;
                string? inline = null;
                if (t.StartsWith("--", StringComparison.Ordinal))
                {
                    name = t[2..];
                    int eq = name.IndexOf('=');
                    if (eq >= 0)
                    {
                        inline = name[(eq + 1)..];
                        name = name[..eq];
                    }
                }
                else
                {
                    var shortName = t[1..];
                    name = def.Options.FirstOrDefault(o => o.Short == shortName)?.Name ?? shortName;
                }

                var opt = def.Options.FirstOrDefault(o => o.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (opt is null)
                {
                    var names = def.Options.Select(o => o.Name).Concat(GlobalOptions.Definitions.Select(o => o.Name));
                    var close = ConfigSchema.Closest(name, names);
                    throw Fail.Because(ErrorCodes.UnknownOption,
                        $"Unknown option \"{t}\" for `dismantle {def.Path}`.{(close is null ? string.Empty : $" Did you mean \"--{close}\"?")}",
                        hint: $"Usage: {def.Usage}", data: new { command = def.Path, option = t });
                }
                if (opt.IsFlag)
                {
                    parsed.Values[opt.Name] = inline ?? "true";
                    continue;
                }
                string? value = inline;
                if (value is null)
                {
                    if (i + 1 >= tokens.Count)
                        throw Fail.Because(ErrorCodes.MissingArgument, $"Option --{opt.Name} needs a value <{opt.Value}>.", hint: $"Usage: {def.Usage}");
                    value = tokens[++i];
                }
                CheckChoice(def, opt.Name, value, opt.Choices);
                parsed.Values[opt.Name] = value;
                continue;
            }
            positional.Add(t);
        }

        int p = 0;
        foreach (var arg in def.Args)
        {
            if (arg.Variadic)
            {
                parsed.Rest.AddRange(positional.Skip(p));
                if (parsed.Rest.Count > 0) parsed.Values[arg.Name] = string.Join(' ', parsed.Rest);
                p = positional.Count;
                break;
            }
            if (p < positional.Count)
            {
                CheckChoice(def, arg.Name, positional[p], arg.Choices);
                parsed.Values[arg.Name] = positional[p++];
            }
            else if (arg.Required)
            {
                throw Fail.Because(ErrorCodes.MissingArgument, $"Missing <{arg.Name}> for `dismantle {def.Path}`: {arg.Help}",
                    hint: $"Usage: {def.Usage}{(def.Examples.Length > 0 ? $". Example: {def.Examples[0]}" : string.Empty)}",
                    data: new { command = def.Path, argument = arg.Name });
            }
        }
        if (p < positional.Count)
            throw Fail.Because(ErrorCodes.InvalidArgument, $"Unexpected argument \"{positional[p]}\" for `dismantle {def.Path}`.",
                hint: $"Usage: {def.Usage}", data: new { command = def.Path, extra = positional.Skip(p).ToArray() });
        return parsed;
    }

    private static void CheckChoice(CommandDef def, string name, string value, string[]? choices)
    {
        if (choices is null || choices.Contains(value, StringComparer.OrdinalIgnoreCase)) return;
        throw Fail.Because(ErrorCodes.InvalidArgument,
            $"Invalid value \"{value}\" for {name} in `dismantle {def.Path}`. Expected one of: {string.Join(", ", choices)}.{ConfigSchema.DidYouMean(value, choices)}",
            hint: $"Usage: {def.Usage}", data: new { command = def.Path, argument = name, value, choices });
    }

    private static bool IsNumber(string t) => t.Length > 1 && t[0] == '-' && (char.IsDigit(t[1]) || t[1] == '.');

    private static DismantleException UnknownCommand(List<string> tokens)
    {
        var first = tokens.FirstOrDefault() ?? string.Empty;
        var group = Commands.All.Where(c => c.Path.StartsWith(first + " ", StringComparison.OrdinalIgnoreCase)).ToList();
        if (group.Count > 0 && (tokens.Count == 1 || !Commands.All.Any(c => c.Path.Equals($"{first} {tokens[1]}", StringComparison.OrdinalIgnoreCase))))
        {
            var sub = tokens.Count > 1 ? tokens[1] : null;
            var subs = group.Select(c => c.Path[(first.Length + 1)..].Split(' ')[0]).Distinct().ToList();
            return Fail.Because(ErrorCodes.UnknownCommand,
                sub is null
                    ? $"`dismantle {first}` needs a subcommand: {string.Join(", ", subs)}."
                    : $"Unknown subcommand \"{sub}\" for `dismantle {first}`. Available: {string.Join(", ", subs)}.{ConfigSchema.DidYouMean(sub, subs)}",
                hint: $"Run `dismantle help {first}` for details.", data: new { command = string.Join(' ', tokens.Take(2)), available = subs });
        }
        var candidates = Commands.All.Select(c => c.Path).Concat(Commands.All.Select(c => c.Path.Split(' ')[0])).Distinct();
        var guess = string.Join(' ', tokens.TakeWhile(t => !t.StartsWith('-')).Take(2));
        return Fail.Because(ErrorCodes.UnknownCommand, $"Unknown command \"{guess}\".{ConfigSchema.DidYouMean(guess, candidates)}",
            data: new { command = guess });
    }
}

/// <summary>Wydruk wyników i błędów: tekst dla ludzi albo jeden obiekt JSON dla narzędzi.</summary>
internal static class CliOutput
{
    private static TextWriter? s_out, s_err;

    /// <summary>Wyjście wyników (domyślnie Console.Out - Program.PrepareConsole ustawia kodowanie).</summary>
    public static TextWriter Out { get => s_out ?? Console.Out; set => s_out = value; }
    public static TextWriter Err { get => s_err ?? Console.Error; set => s_err = value; }

    public static void Success(CommandDef def, JsonElement? data, GlobalOptions g, int exitCode)
    {
        if (g.Json)
        {
            var envelope = new Dictionary<string, object?>
            {
                ["ok"] = exitCode == ExitCodes.Ok,
                ["command"] = def.Path,
                ["exitCode"] = exitCode,
                ["data"] = data,
            };
            Out.WriteLine(JsonSerializer.Serialize(envelope, Json.Indented));
            return;
        }
        if (g.Quiet && exitCode == ExitCodes.Ok) return;
        var text = data is null || data.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
            ? "ok"
            : data.Value.ValueKind == JsonValueKind.Array && data.Value.GetArrayLength() == 0
                ? "(none)"
                : def.Text?.Invoke(data.Value) ?? TextRender.Render(data.Value);
        if (!string.IsNullOrEmpty(text)) Out.WriteLine(text);
    }

    public static void Failure(string? command, DismantleError error, GlobalOptions g)
    {
        if (g.Json)
        {
            var envelope = new Dictionary<string, object?>
            {
                ["ok"] = false,
                ["command"] = command,
                ["exitCode"] = error.ExitCode,
                ["error"] = error,
            };
            Out.WriteLine(JsonSerializer.Serialize(envelope, Json.Indented));
            return;
        }
        bool colored = !g.NoColor && !Console.IsErrorRedirected;
        if (colored) Console.ForegroundColor = ConsoleColor.Red;
        Err.WriteLine(error.Format(g.Verbose));
        if (colored) Console.ResetColor();
    }
}

/// <summary>Ogólny wydruk JSON jako tekst: obiekty „klucz: wartość”, tablice obiektów jako tabele.</summary>
internal static class TextRender
{
    public static string Render(JsonElement e)
    {
        var sb = new StringBuilder();
        Write(sb, e, 0);
        return sb.ToString().TrimEnd();
    }

    private static void Write(StringBuilder sb, JsonElement e, int indent)
    {
        var pad = new string(' ', indent);
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
            {
                var props = e.EnumerateObject().ToList();
                int width = props.Count == 0 ? 0 : props.Max(p => p.Name.Length);
                foreach (var p in props)
                {
                    if (IsScalar(p.Value) || IsScalarArray(p.Value))
                        sb.Append(pad).Append(p.Name.PadRight(width)).Append("  ").AppendLine(Scalar(p.Value));
                    else if (p.Value.ValueKind == JsonValueKind.Array && p.Value.GetArrayLength() == 0)
                        sb.Append(pad).Append(p.Name.PadRight(width)).AppendLine("  (none)");
                    else
                    {
                        sb.Append(pad).Append(p.Name).AppendLine(":");
                        Write(sb, p.Value, indent + 2);
                    }
                }
                break;
            }
            case JsonValueKind.Array:
                if (Table(e) is { } table)
                {
                    foreach (var line in table.Split('\n')) sb.Append(pad).AppendLine(line.TrimEnd('\r'));
                    break;
                }
                foreach (var item in e.EnumerateArray())
                {
                    if (IsScalar(item)) sb.Append(pad).Append("- ").AppendLine(Scalar(item));
                    else
                    {
                        var nested = new StringBuilder();
                        Write(nested, item, indent + 2);
                        var text = nested.ToString();
                        sb.Append(pad).Append("- ").Append(text.TrimStart()).AppendLine();
                    }
                }
                break;
            default:
                sb.Append(pad).AppendLine(Scalar(e));
                break;
        }
    }

    /// <summary>Tablica płaskich obiektów → tabela z nagłówkiem (null, gdy się nie da).</summary>
    public static string? Table(JsonElement array, int maxColumnWidth = 60)
    {
        var rows = array.EnumerateArray().ToList();
        if (rows.Count == 0 || rows.Any(r => r.ValueKind != JsonValueKind.Object)) return null;
        // Kolumny w kolejności pól (pola pomijane, gdy null, wstawiane za swoim poprzednikiem - stała kolejność).
        var columns = new List<string>();
        foreach (var r in rows)
        {
            string? previous = null;
            foreach (var p in r.EnumerateObject())
            {
                if (!columns.Contains(p.Name)) columns.Insert(previous is null ? 0 : columns.IndexOf(previous) + 1, p.Name);
                previous = p.Name;
            }
        }
        if (columns.Count > 8) return null;
        if (rows.Any(r => r.EnumerateObject().Any(p => !IsScalar(p.Value) && !IsScalarArray(p.Value)))) return null;
        var cells = rows.Select(r => columns.Select(c => r.TryGetProperty(c, out var v) ? Truncate(Scalar(v), maxColumnWidth) : string.Empty).ToList()).ToList();
        var widths = columns.Select((c, i) => Math.Max(c.Length, cells.Max(row => row[i].Length))).ToList();
        var sb = new StringBuilder();
        sb.AppendLine(string.Join("  ", columns.Select((c, i) => c.ToUpperInvariant().PadRight(widths[i]))).TrimEnd());
        foreach (var row in cells) sb.AppendLine(string.Join("  ", row.Select((v, i) => v.PadRight(widths[i]))).TrimEnd());
        return sb.ToString().TrimEnd();
    }

    public static bool IsScalar(JsonElement e) => e.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array);

    private static bool IsScalarArray(JsonElement e) =>
        e.ValueKind == JsonValueKind.Array && e.GetArrayLength() > 0 && e.EnumerateArray().All(IsScalar);

    public static string Scalar(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.String => e.GetString() ?? string.Empty,
        JsonValueKind.Null => "-",
        JsonValueKind.True => "yes",
        JsonValueKind.False => "no",
        JsonValueKind.Array => string.Join(", ", e.EnumerateArray().Select(Scalar)),
        _ => e.GetRawText(),
    };

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    public static string Str(this JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) ? Scalar(v) : string.Empty;
}
