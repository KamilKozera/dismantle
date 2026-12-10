using System.ComponentModel;
using System.Globalization;
using System.Text.Json;

namespace Dismantle.Localization;

/// <summary>
/// Tłumaczenia interfejsu. Teksty są w plikach Localization/&lt;język&gt;.json (klucz → tekst),
/// wbudowanych w program. Brakujący klucz bierze tekst angielski, a jeśli i tego nie ma - sam klucz.
/// <para>
/// Zmiana języka działa od razu: okna WPF wiążą teksty przez indeksator (<c>{l:T klucz}</c>),
/// a reszta (menu, podpowiedzi) czyta je przy każdym wyświetleniu.
/// </para>
/// </summary>
public sealed class Loc : INotifyPropertyChanged
{
    /// <summary>Obsługiwane języki: kod, nazwa w tym języku.</summary>
    public static readonly IReadOnlyList<(string Code, string NativeName)> Languages =
    [
        ("en", "English"),
        ("pl", "Polski"),
        ("de", "Deutsch"),
        ("fr", "Français"),
        ("es", "Español"),
        ("it", "Italiano"),
        ("ru", "Русский"),
    ];

    public static Loc Instance { get; } = new();

    private readonly Dictionary<string, Dictionary<string, string>> _cache = new();
    private Dictionary<string, string> _strings = new();
    private Dictionary<string, string> _fallback = new();

    private Loc()
    {
        _fallback = Load("en");
        _strings = _fallback;
        Language = "en";
    }

    /// <summary>Aktualny kod języka (np. "pl").</summary>
    public string Language { get; private set; }

    public CultureInfo Culture => CultureInfo.GetCultureInfo(Language);

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Wywoływane po zmianie języka (np. żeby odbudować menu).</summary>
    public event Action? LanguageChanged;

    /// <summary>Tekst dla klucza w bieżącym języku.</summary>
    public string this[string key] =>
        _strings.TryGetValue(key, out var s) ? s :
        _fallback.TryGetValue(key, out var f) ? f : key;

    /// <summary>Skrót: Loc.T("tray.settings").</summary>
    public static string T(string key) => Instance[key];

    /// <summary>Tekst z parametrami: Loc.T("osd.profile", 2, "Linijka").</summary>
    public static string T(string key, params object?[] args)
    {
        try { return string.Format(Instance.Culture, Instance[key], args); }
        catch (FormatException ex)
        {
            // Zły placeholder w tłumaczeniu ({1} przy jednym argumencie itp.) - błąd w pliku <język>.json.
            Diagnostics.Diag.Unexpected(ex, Diagnostics.LogCat.Loc,
                $"formatting translation \"{key}\" in {Instance.Language}.json", new { key, text = Instance[key], arguments = args.Length },
                canThrow: false, code: Diagnostics.ErrorCodes.TranslationMissing);
            return Instance[key];
        }
    }

    /// <summary>Języki do listy wyboru: najpierw "auto" (język Windows, z jego nazwą), potem wszystkie obsługiwane.</summary>
    public static IReadOnlyList<(string Code, string Display)> Choices()
    {
        var system = Languages.FirstOrDefault(l => l.Code == Resolve("auto")).NativeName ?? "English";
        return [("auto", T("general.language.auto", system)), .. Languages.Select(l => (l.Code, l.NativeName))];
    }

    /// <summary>"auto" albo nieobsługiwany kod → język systemu (jeśli go obsługujemy) albo angielski.</summary>
    public static string Resolve(string? code)
    {
        if (!string.IsNullOrWhiteSpace(code) && !code.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            var c = code.Trim().ToLowerInvariant();
            if (Languages.Any(l => l.Code == c)) return c;
        }
        var system = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.ToLowerInvariant();
        return Languages.Any(l => l.Code == system) ? system : "en";
    }

    /// <summary>Wszystkie teksty jednego języka, bez zastępowania angielskimi (selftest: porównanie kluczy i placeholderów).</summary>
    internal static IReadOnlyDictionary<string, string> StringsFor(string code) => Instance.Load(code);

    public void SetLanguage(string? code)
    {
        var resolved = Resolve(code);
        if (resolved == Language && _strings.Count > 0) return;
        _strings = Load(resolved);
        Language = resolved;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Language)));
        LanguageChanged?.Invoke();
    }

    private Dictionary<string, string> Load(string code)
    {
        lock (_cache)
        {
            if (_cache.TryGetValue(code, out var cached)) return cached;
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            try
            {
                using var stream = typeof(Loc).Assembly.GetManifestResourceStream($"Dismantle.Localization.{code}.json");
                if (stream is not null)
                {
                    var doc = JsonSerializer.Deserialize<Dictionary<string, string>>(stream, new JsonSerializerOptions
                    {
                        ReadCommentHandling = JsonCommentHandling.Skip,
                        AllowTrailingCommas = true,
                    });
                    if (doc is not null)
                        foreach (var (k, v) in doc)
                            result[k] = v;
                }
            }
            catch (Exception ex)
            {
                Diagnostics.Diag.Unexpected(ex, Diagnostics.LogCat.Loc, $"loading the embedded translation Localization/{code}.json",
                    canThrow: false, code: Diagnostics.ErrorCodes.TranslationMissing);
            }
            _cache[code] = result;
            return result;
        }
    }
}
