using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Dismantle.Diagnostics;

/// <summary>
/// Wyjątek opisany tak, żeby człowiek i model AI od razu wiedzieli, gdzie szukać:
/// typ, komunikat, HRESULT z nazwą, pierwsza ramka w kodzie Dismantle („origin”) i cały stos z plikami i liniami.
/// </summary>
public sealed class ExceptionInfo
{
    public string Type { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;

    /// <summary>HRESULT z nazwą, jeśli jest znaczący, np. „0x887A0005 DXGI_ERROR_DEVICE_REMOVED”.</summary>
    public string? HResult { get; init; }

    /// <summary>Kod błędu Dismantle (dla DismantleException).</summary>
    public string? Code { get; init; }

    /// <summary>Pierwsze miejsce w kodzie Dismantle na stosie: „src/Dismantle/Text/OcrService.cs:131 in OcrService.Recognize”.</summary>
    public string? Origin { get; init; }

    /// <summary>Ramki stosu: „Dismantle.Text.OcrService.Recognize in src/Dismantle/Text/OcrService.cs:131”.</summary>
    public IReadOnlyList<string> Stack { get; init; } = [];

    /// <summary>Dodatkowe dane z Exception.Data.</summary>
    public IReadOnlyDictionary<string, string>? Data { get; init; }

    public ExceptionInfo? Inner { get; init; }

    /// <summary>Krótko: „ArgumentException: The parameter is incorrect. [0x80070057 E_INVALIDARG]”.</summary>
    public string Summary =>
        $"{ShortType}: {Message}{(HResult is null ? string.Empty : $" [{HResult}]")}";

    [System.Text.Json.Serialization.JsonIgnore]
    public string ShortType => Type.Contains('.') ? Type[(Type.LastIndexOf('.') + 1)..] : Type;

    public static ExceptionInfo From(Exception ex, int depth = 0)
    {
        // Opakowania bez treści - pokaż od razu to, co w środku.
        if (ex is TargetInvocationException { InnerException: { } tie }) return From(tie, depth);
        if (ex is AggregateException { InnerExceptions.Count: 1 } agg) return From(agg.InnerExceptions[0], depth);

        var frames = Frames(ex);
        string? origin = frames.FirstOrDefault(f => f.InOwnCode && f.File is not null) is { } own
            ? $"{own.File}:{own.Line} in {own.ShortMethod}"
            : null;

        Dictionary<string, string>? data = null;
        if (ex.Data.Count > 0)
        {
            data = new Dictionary<string, string>();
            foreach (System.Collections.DictionaryEntry entry in ex.Data)
                data[entry.Key.ToString() ?? "?"] = entry.Value?.ToString() ?? "null";
        }

        return new ExceptionInfo
        {
            Type = ex.GetType().FullName ?? ex.GetType().Name,
            Message = ex.Message,
            HResult = HResults.Describe(ex),
            Code = (ex as DismantleException)?.Error.Code,
            Origin = origin,
            Stack = frames.Select(f => f.ToString()).ToList(),
            Data = data,
            Inner = ex.InnerException is { } inner && depth < 6 ? From(inner, depth + 1) : null,
        };
    }

    /// <summary>Tekst wielowierszowy do dziennika i konsoli (stos ograniczony do <paramref name="maxFrames"/> ramek).</summary>
    public string Format(string indent = "    ", int maxFrames = 12)
    {
        var sb = new System.Text.StringBuilder();
        var e = this;
        bool first = true;
        while (e is not null)
        {
            sb.Append(indent).Append(first ? "exception: " : "caused by: ").AppendLine(e.Summary);
            if (e.Origin is not null) sb.Append(indent).Append("  origin: ").AppendLine(e.Origin);
            foreach (var frame in e.Stack.Take(maxFrames)) sb.Append(indent).Append("  at ").AppendLine(frame);
            if (e.Stack.Count > maxFrames) sb.Append(indent).Append($"  … {e.Stack.Count - maxFrames} more frames").AppendLine();
            if (e.Data is { Count: > 0 })
                sb.Append(indent).Append("  data: ").AppendLine(string.Join(", ", e.Data.Select(kv => $"{kv.Key}={kv.Value}")));
            e = e.Inner;
            first = false;
        }
        return sb.ToString().TrimEnd();
    }

    private sealed record Frame(string Method, string ShortMethod, string? File, int Line, bool InOwnCode)
    {
        public override string ToString() => File is null ? Method : $"{Method} in {File}:{Line}";
    }

    private static List<Frame> Frames(Exception ex)
    {
        var result = new List<Frame>();
        StackFrame[] frames;
        try { frames = new StackTrace(ex, fNeedFileInfo: true).GetFrames(); }
        catch { return result; }
        foreach (var frame in frames)
        {
            var method = frame.GetMethod();
            if (method is null) continue;
            var (full, shortName) = Describe(method);
            var file = frame.GetFileName();
            int line = frame.GetFileLineNumber();
            bool own = method.DeclaringType?.Namespace?.StartsWith("Dismantle", StringComparison.Ordinal) == true;
            result.Add(new Frame(full, shortName, file is null ? null : SourceInfo.Relative(file), line, own));
        }
        return result;
    }

    /// <summary>Czytelna nazwa metody: bez śmieci kompilatora z lambd i metod async.</summary>
    private static (string Full, string Short) Describe(MethodBase method)
    {
        var type = method.DeclaringType;
        string name = method.Name;
        // Metody async / iteratory: Typ.<Metoda>d__12.MoveNext → Typ.Metoda
        if (type is not null && type.Name.StartsWith('<') && type.DeclaringType is not null)
        {
            int end = type.Name.IndexOf('>');
            if (end > 1) name = type.Name[1..end] + (type.Name.Contains("d__") ? " (async)" : string.Empty);
            type = type.DeclaringType;
        }
        // Lambdy: <Metoda>b__12_0 → Metoda (lambda)
        if (name.StartsWith('<') && name.IndexOf('>') is var close and > 1)
            name = name[1..close] + " (lambda)";
        var typeName = type?.FullName?.Replace('+', '.') ?? "?";
        var shortType = type?.Name ?? "?";
        int generic = shortType.IndexOf('`');
        if (generic > 0) shortType = shortType[..generic];
        return ($"{typeName}.{name}", $"{shortType}.{name}");
    }
}

/// <summary>Ścieżki plików źródłowych w postaci względnej do repozytorium (bez prywatnych ścieżek z dysku).</summary>
public static class SourceInfo
{
    /// <summary>„C:\…\src\Dismantle\Text\TextTracker.cs” → „src/Dismantle/Text/TextTracker.cs”.</summary>
    public static string Relative(string path)
    {
        if (string.IsNullOrEmpty(path)) return string.Empty;
        var p = path.Replace('\\', '/');
        foreach (var marker in new[] { "/src/", "/tests/", "/build/" })
        {
            int i = p.LastIndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (i >= 0) return p[(i + 1)..];
        }
        if (p.StartsWith("src/", StringComparison.OrdinalIgnoreCase)) return p;
        int slash = p.LastIndexOf('/');
        return slash >= 0 ? p[(slash + 1)..] : p;
    }

    public static string Location(string file, int line) => line > 0 ? $"{Relative(file)}:{line}" : Relative(file);
}

/// <summary>Nazwy najczęstszych kodów HRESULT - „0x887A0005” samo w sobie niewiele mówi.</summary>
public static class HResults
{
    private static readonly Dictionary<uint, (string Name, string Meaning)> Known = new()
    {
        [0x887A0001] = ("DXGI_ERROR_INVALID_CALL", "invalid Direct3D/DXGI call (wrong parameters or state)"),
        [0x887A0002] = ("DXGI_ERROR_NOT_FOUND", "adapter or output not found"),
        [0x887A0004] = ("DXGI_ERROR_UNSUPPORTED", "feature not supported by the graphics driver"),
        [0x887A0005] = ("DXGI_ERROR_DEVICE_REMOVED", "GPU device removed (driver update, crash or sleep)"),
        [0x887A0006] = ("DXGI_ERROR_DEVICE_HUNG", "GPU device hung"),
        [0x887A0007] = ("DXGI_ERROR_DEVICE_RESET", "GPU device reset"),
        [0x887A000A] = ("DXGI_ERROR_WAS_STILL_DRAWING", "GPU busy"),
        [0x887A0020] = ("DXGI_ERROR_DRIVER_INTERNAL_ERROR", "graphics driver internal error"),
        [0x80070005] = ("E_ACCESSDENIED", "access denied"),
        [0x80070057] = ("E_INVALIDARG", "invalid argument"),
        [0x8007000E] = ("E_OUTOFMEMORY", "out of memory"),
        [0x80004005] = ("E_FAIL", "unspecified failure"),
        [0x80004002] = ("E_NOINTERFACE", "interface not supported"),
        [0x80004001] = ("E_NOTIMPL", "not implemented"),
        [0x80004003] = ("E_POINTER", "invalid pointer"),
        [0x8000FFFF] = ("E_UNEXPECTED", "unexpected failure"),
        [0x80070002] = ("ERROR_FILE_NOT_FOUND", "file not found"),
        [0x80070003] = ("ERROR_PATH_NOT_FOUND", "path not found"),
        [0x80070020] = ("ERROR_SHARING_VIOLATION", "file is used by another process"),
        [0x80040201] = ("UIA_E_ELEMENTNOTAVAILABLE", "UI element no longer exists"),
        [0x80040200] = ("UIA_E_ELEMENTNOTENABLED", "UI element is disabled"),
    };

    /// <summary>
    /// Opis HRESULT wyjątku - tylko dla błędów z Windows, COM, Direct3D (SharpGen) i plików.
    /// Zwykłe wyjątki .NET (ArgumentException, InvalidOperationException…) mają kody, które nic nie wnoszą.
    /// </summary>
    public static string? Describe(Exception ex)
    {
        bool fromWindows = ex is ExternalException or System.IO.IOException or UnauthorizedAccessException
            || ex.GetType().FullName?.StartsWith("SharpGen", StringComparison.Ordinal) == true;
        if (!fromWindows) return null;

        uint hr = unchecked((uint)ex.HResult);
        if (Known.TryGetValue(hr, out var known)) return $"0x{hr:X8} {known.Name}: {known.Meaning}";
        if ((hr & 0xFFFF0000) == 0x80130000) return null; // COR_E_* - domyślny kod wyjątku .NET
        if ((hr & 0xFFFF0000) == 0x80070000)
        {
            // Błąd Win32 zapakowany w HRESULT (0x8007xxxx) - opis z systemu.
            var text = new System.ComponentModel.Win32Exception((int)(hr & 0xFFFF)).Message;
            return $"0x{hr:X8} (Win32 {hr & 0xFFFF}): {text}";
        }
        return hr == 0 ? null : $"0x{hr:X8}";
    }

    public static string Win32(int error) =>
        error == 0 ? "no error" : $"Win32 error {error}: {new System.ComponentModel.Win32Exception(error).Message}";
}
