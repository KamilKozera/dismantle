using System.Text;
using System.Text.Json;
using Dismantle.Diagnostics;
using Dismantle.Input;
using Dismantle.Localization;

namespace Dismantle.Config;

/// <summary>Jeden problem w config.json: gdzie (ścieżka JSON, linia, kolumna), co nie tak i jak poprawić.</summary>
public sealed class ConfigIssue
{
    public required string Severity { get; init; }   // "error" albo "warning"
    public required string Code { get; init; }       // DSM3001 / DSM3002 / DSM3003
    public required string Path { get; init; }       // $.profiles[1].dimOpacity
    public int Line { get; init; }                   // 1 = pierwsza linia
    public int Column { get; init; }
    public required string Message { get; init; }
    public string? Hint { get; init; }

    public string Location => Line > 0 ? $"line {Line}, column {Column}" : "file";

    public override string ToString() =>
        $"{Severity} {Code} at {Path} ({Location}): {Message}{(Hint is null ? string.Empty : $" Hint: {Hint}")}";
}

/// <summary>Wynik sprawdzenia: lista problemów i (gdy nie ma błędów) wczytana konfiguracja.</summary>
public sealed class ConfigValidation
{
    public List<ConfigIssue> Issues { get; } = new();
    public AppConfig? Config { get; set; }
    public bool IsValid => Issues.All(i => i.Severity != "error");
    public int Errors => Issues.Count(i => i.Severity == "error");
    public int Warnings => Issues.Count(i => i.Severity == "warning");
}

/// <summary>
/// Sprawdza config.json dokładniej niż samo wczytanie: zły JSON (linia i kolumna), złe typy, wartości spoza zakresu
/// (Dismantle po cichu by je przyciął), nieznane pola z podpowiedzią poprawnej nazwy, powtórzone nazwy profili,
/// nieistniejący aktywny profil. Używane przez `dismantle config validate`, przy starcie i przy edycji pliku z zewnątrz.
/// </summary>
public static class ConfigValidator
{
    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static ConfigValidation Validate(string text)
    {
        var result = new ConfigValidation();
        var bytes = Encoding.UTF8.GetBytes(text);
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(bytes, DocumentOptions);
        }
        catch (JsonException ex)
        {
            int line = (int)(ex.LineNumber ?? -1) + 1, col = (int)(ex.BytePositionInLine ?? -1) + 1;
            result.Issues.Add(new ConfigIssue
            {
                Severity = "error",
                Code = ErrorCodes.ConfigSyntax.Id,
                Path = string.IsNullOrEmpty(ex.Path) ? "$" : ex.Path!,
                Line = line,
                Column = col,
                Message = $"Invalid JSON: {CleanJsonMessage(ex.Message)}",
                Hint = $"Look at line {line} (and the end of the line before it): a missing comma, an extra comma, a missing quote or bracket. {Excerpt(text, line)}",
            });
            return result;
        }

        using (doc)
        {
            var positions = MapPositions(bytes);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                Add(result, "error", ErrorCodes.ConfigInvalidValue, "$", positions, $"The file must contain a JSON object {{…}}, not {Kind(root)}.", null);
                return result;
            }

            // Ustawienia ogólne
            var generalNames = ConfigSchema.GeneralFields.Select(f => f.Name).Append("profiles").ToList();
            foreach (var prop in root.EnumerateObject())
            {
                var path = $"$.{prop.Name}";
                if (prop.Name.Equals("profiles", StringComparison.OrdinalIgnoreCase)) continue;
                var field = ConfigSchema.GeneralFields.FirstOrDefault(f => f.Name.Equals(prop.Name, StringComparison.OrdinalIgnoreCase));
                if (field is null)
                {
                    Add(result, "warning", ErrorCodes.ConfigUnknownProperty, path, positions,
                        $"Unknown setting \"{prop.Name}\" (ignored).{ConfigSchema.DidYouMean(prop.Name, generalNames)}",
                        "Valid settings: " + string.Join(", ", generalNames) + ".");
                    continue;
                }
                CheckValue(result, field, prop.Value, path, positions);
            }

            // Profile
            var profileNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (root.TryGetProperty("profiles", out var profiles) || TryGetCaseInsensitive(root, "profiles", out profiles))
            {
                if (profiles.ValueKind != JsonValueKind.Array)
                {
                    Add(result, "error", ErrorCodes.ConfigInvalidValue, "$.profiles", positions, $"\"profiles\" must be an array [ … ], not {Kind(profiles)}.", null);
                }
                else
                {
                    int i = 0;
                    var fieldNames = ConfigSchema.ProfileFields.Select(f => f.Name).ToList();
                    foreach (var profile in profiles.EnumerateArray())
                    {
                        var ppath = $"$.profiles[{i}]";
                        if (profile.ValueKind != JsonValueKind.Object)
                        {
                            Add(result, "error", ErrorCodes.ConfigInvalidValue, ppath, positions, $"Each profile must be an object {{…}}, not {Kind(profile)}.", null);
                            i++;
                            continue;
                        }
                        foreach (var prop in profile.EnumerateObject())
                        {
                            var path = $"{ppath}.{prop.Name}";
                            var field = ConfigSchema.ProfileFields.FirstOrDefault(f => f.Name.Equals(prop.Name, StringComparison.OrdinalIgnoreCase));
                            if (field is null)
                            {
                                Add(result, "warning", ErrorCodes.ConfigUnknownProperty, path, positions,
                                    $"Unknown profile field \"{prop.Name}\" (ignored).{ConfigSchema.DidYouMean(prop.Name, fieldNames)}",
                                    "Valid fields: " + string.Join(", ", fieldNames) + ".");
                                continue;
                            }
                            CheckValue(result, field, prop.Value, path, positions);
                        }
                        if (TryGetCaseInsensitive(profile, "name", out var nameElement) && nameElement.ValueKind == JsonValueKind.String)
                        {
                            var name = nameElement.GetString()!.Trim();
                            if (profileNames.TryGetValue(name, out var firstPath))
                                Add(result, "warning", ErrorCodes.ConfigInvalidValue, $"{ppath}.name", positions,
                                    $"Profile name \"{name}\" is already used at {firstPath}; Dismantle will rename this one to \"{name} 2\".",
                                    "Give every profile a unique name.");
                            else profileNames[name] = $"{ppath}.name";
                        }
                        i++;
                    }
                    if (i == 0)
                        Add(result, "warning", ErrorCodes.ConfigInvalidValue, "$.profiles", positions, "There are no profiles; Dismantle will add the default ones.", null);
                }
            }

            if (TryGetCaseInsensitive(root, "activeProfile", out var active) && active.ValueKind == JsonValueKind.String
                && profileNames.Count > 0 && !profileNames.ContainsKey(active.GetString()!.Trim()))
            {
                Add(result, "warning", ErrorCodes.ProfileNotFound, "$.activeProfile", positions,
                    $"Active profile \"{active.GetString()}\" does not exist; the first profile will be used.{ConfigSchema.DidYouMean(active.GetString()!, profileNames.Keys)}",
                    $"Profiles: {string.Join(", ", profileNames.Keys.Select(n => $"\"{n}\""))}.");
            }
        }

        // Pełne wczytanie (to samo co aplikacja) - gdy nie było błędów.
        if (result.IsValid)
        {
            try
            {
                result.Config = ConfigStore.ParseText(text);
            }
            catch (Exception ex)
            {
                result.Issues.Add(new ConfigIssue
                {
                    Severity = "error",
                    Code = ErrorCodes.ConfigInvalidValue.Id,
                    Path = ex is JsonException je && je.Path is not null ? je.Path : "$",
                    Line = ex is JsonException j1 && j1.LineNumber is { } l ? (int)l + 1 : 0,
                    Column = ex is JsonException j2 && j2.BytePositionInLine is { } c ? (int)c + 1 : 0,
                    Message = CleanJsonMessage(ex.Message),
                });
            }
        }
        return result;
    }

    /// <summary>Krótki, czytelny opis pierwszego błędu (do powiadomienia przy wczytywaniu).</summary>
    public static string Summarize(ConfigValidation validation)
    {
        var first = validation.Issues.FirstOrDefault(i => i.Severity == "error") ?? validation.Issues.FirstOrDefault();
        if (first is null) return "config.json is valid.";
        var more = validation.Issues.Count - 1;
        return $"{first.Path} ({first.Location}): {first.Message}{(more > 0 ? $" (+{more} more - run `dismantle config validate`)" : string.Empty)}";
    }

    private static void CheckValue(ConfigValidation result, FieldDef field, JsonElement value, string path, Dictionary<string, (int, int)> positions)
    {
        string expected = $"Expected {field.Accepts}.";
        switch (field.Kind)
        {
            case FieldKind.Number:
            case FieldKind.Integer:
                if (value.ValueKind != JsonValueKind.Number)
                {
                    var hint = value.ValueKind == JsonValueKind.String ? "Write the number without quotes or units, e.g. 0.75 or 760." : null;
                    Add(result, "error", ErrorCodes.ConfigInvalidValue, path, positions, $"{field.Name} must be a number, not {Kind(value)}. {expected}", hint);
                    return;
                }
                var number = value.GetDouble();
                if (field.Kind == FieldKind.Integer && Math.Abs(number - Math.Round(number)) > 1e-9)
                    Add(result, "error", ErrorCodes.ConfigInvalidValue, path, positions, $"{field.Name} must be a whole number, not {number}. {expected}", null);
                else if (number < field.Min || number > field.Max)
                    Add(result, "warning", ErrorCodes.ConfigInvalidValue, path, positions,
                        $"{field.Name} = {number} is out of range and will be clamped to {Math.Clamp(number, field.Min, field.Max)}. {expected}",
                        $"{field.Name}: {field.Description}");
                return;
            case FieldKind.Bool:
                if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    Add(result, "error", ErrorCodes.ConfigInvalidValue, path, positions, $"{field.Name} must be true or false, not {Kind(value)}.", null);
                return;
            default:
                if (value.ValueKind == JsonValueKind.Number && field.Kind == FieldKind.Enum && Enum.IsDefined(field.EnumType!, value.GetInt32()))
                    return; // liczby w miejscu nazw też są akceptowane
                if (value.ValueKind != JsonValueKind.String)
                {
                    Add(result, "error", ErrorCodes.ConfigInvalidValue, path, positions, $"{field.Name} must be a string, not {Kind(value)}. {expected}", null);
                    return;
                }
                var text = value.GetString()!;
                switch (field.Kind)
                {
                    case FieldKind.Enum when FieldDef.ParseEnum(field.EnumType!, text) is null:
                        Add(result, "error", ErrorCodes.ConfigInvalidValue, path, positions,
                            $"\"{text}\" is not a valid {field.Name}. {expected}{ConfigSchema.DidYouMean(text, Enum.GetNames(field.EnumType!))}", field.Description);
                        break;
                    case FieldKind.Color when !ColorUtil.TryParse(text, out _):
                        Add(result, "warning", ErrorCodes.ConfigInvalidValue, path, positions,
                            $"\"{text}\" is not a color; the default will be used. Expected #RRGGBB, e.g. #000000.", null);
                        break;
                    case FieldKind.Language when !text.Equals("auto", StringComparison.OrdinalIgnoreCase) && Loc.Languages.All(l => !l.Code.Equals(text, StringComparison.OrdinalIgnoreCase)):
                        Add(result, "warning", ErrorCodes.ConfigInvalidValue, path, positions,
                            $"Language \"{text}\" is not supported; the Windows display language will be used. {expected}", null);
                        break;
                    case FieldKind.Key when !DismantleKeyHandler.IsAllowedKey(text):
                        Add(result, "warning", ErrorCodes.ConfigInvalidValue, path, positions,
                            $"\"{text}\" cannot be the Dismantle key (unknown, or used for typing); Right Ctrl will be used. {expected}", null);
                        break;
                    case FieldKind.Text when string.IsNullOrWhiteSpace(text) && field.Name == "name":
                        Add(result, "warning", ErrorCodes.ConfigInvalidValue, path, positions, "A profile name is empty; Dismantle will name it \"Profile\".", null);
                        break;
                }
                return;
        }
    }

    private static void Add(ConfigValidation result, string severity, ErrorCode code, string path, Dictionary<string, (int Line, int Column)> positions, string message, string? hint)
    {
        positions.TryGetValue(path, out var pos);
        result.Issues.Add(new ConfigIssue { Severity = severity, Code = code.Id, Path = path, Line = pos.Line, Column = pos.Column, Message = message, Hint = hint });
    }

    private static bool TryGetCaseInsensitive(JsonElement obj, string name, out JsonElement value)
    {
        foreach (var p in obj.EnumerateObject())
        {
            if (p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                value = p.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    private static string Kind(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.String => $"the string \"{e.GetString()}\"",
        JsonValueKind.Number => $"the number {e.GetRawText()}",
        JsonValueKind.True or JsonValueKind.False => $"the boolean {e.GetRawText()}",
        JsonValueKind.Null => "null",
        JsonValueKind.Array => "an array",
        JsonValueKind.Object => "an object",
        _ => e.ValueKind.ToString(),
    };

    private static string CleanJsonMessage(string message)
    {
        // Komunikaty System.Text.Json kończą się „Path: $ | LineNumber: 3 | BytePositionInLine: 5.” - położenie podajemy osobno.
        int cut = message.IndexOf(" Path:", StringComparison.Ordinal);
        if (cut < 0) cut = message.IndexOf(" LineNumber:", StringComparison.Ordinal);
        return (cut > 0 ? message[..cut] : message).Trim();
    }

    private static string Excerpt(string text, int line)
    {
        var lines = text.Split('\n');
        if (line < 1 || line > lines.Length) return string.Empty;
        var start = Math.Max(1, line - 1);
        var sb = new StringBuilder("Near: ");
        for (int l = start; l <= Math.Min(lines.Length, line); l++)
            sb.Append($"[{l}] {lines[l - 1].TrimEnd('\r').Trim()}  ");
        return sb.ToString().TrimEnd();
    }

    /// <summary>Ścieżka JSON każdej wartości → (linia, kolumna) jej początku (1 = pierwsza).</summary>
    private static Dictionary<string, (int Line, int Column)> MapPositions(byte[] utf8)
    {
        var map = new Dictionary<string, (int, int)>(StringComparer.Ordinal);
        var lineStarts = new List<int> { 0 };
        for (int i = 0; i < utf8.Length; i++)
            if (utf8[i] == (byte)'\n') lineStarts.Add(i + 1);

        (int, int) Position(long offset)
        {
            int idx = lineStarts.BinarySearch((int)offset);
            if (idx < 0) idx = ~idx - 1;
            return (idx + 1, (int)offset - lineStarts[idx] + 1);
        }

        var reader = new Utf8JsonReader(utf8, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var stack = new Stack<(bool IsArray, string Path, int Index)>();
        string? pendingProperty = null;
        long pendingOffset = 0;
        try
        {
            while (reader.Read())
            {
                switch (reader.TokenType)
                {
                    case JsonTokenType.PropertyName:
                        pendingProperty = reader.GetString();
                        pendingOffset = reader.TokenStartIndex;
                        break;
                    case JsonTokenType.StartObject:
                    case JsonTokenType.StartArray:
                    {
                        var path = ValuePath(stack, ref pendingProperty, out long at, reader.TokenStartIndex, pendingOffset);
                        map.TryAdd(path, Position(at));
                        stack.Push((reader.TokenType == JsonTokenType.StartArray, path, 0));
                        break;
                    }
                    case JsonTokenType.EndObject:
                    case JsonTokenType.EndArray:
                        if (stack.Count > 0) stack.Pop();
                        AdvanceIndex(stack);
                        break;
                    default:
                    {
                        var path = ValuePath(stack, ref pendingProperty, out long at, reader.TokenStartIndex, pendingOffset);
                        map.TryAdd(path, Position(at));
                        AdvanceIndex(stack);
                        break;
                    }
                }
            }
        }
        catch (JsonException)
        {
            // Składnię zgłasza JsonDocument.Parse - tu tylko mapa położeń.
        }
        return map;
    }

    private static string ValuePath(Stack<(bool IsArray, string Path, int Index)> stack, ref string? property, out long at, long tokenStart, long propertyOffset)
    {
        if (stack.Count == 0)
        {
            at = tokenStart;
            return "$";
        }
        var top = stack.Peek();
        if (top.IsArray)
        {
            at = tokenStart;
            return $"{top.Path}[{top.Index}]";
        }
        at = propertyOffset;
        var path = $"{top.Path}.{property}";
        property = null;
        return path;
    }

    private static void AdvanceIndex(Stack<(bool IsArray, string Path, int Index)> stack)
    {
        if (stack.Count == 0) return;
        var top = stack.Pop();
        stack.Push(top.IsArray ? (top.IsArray, top.Path, top.Index + 1) : top);
    }
}
