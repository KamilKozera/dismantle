using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dismantle.Diagnostics;

namespace Dismantle.Config;

/// <summary>
/// Wczytuje i zapisuje config.json, a gdy plik zostanie zmieniony z zewnątrz
/// (np. w Notatniku albo przez model AI) - wczytuje go ponownie i zgłasza zdarzenie Reloaded.
/// Błędy w pliku są opisywane dokładnie (ścieżka JSON, linia, kolumna, podpowiedź) przez <see cref="ConfigValidator"/>.
/// Wszystkie zdarzenia są wywoływane w wątku UI.
/// </summary>
public sealed class ConfigStore : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly SynchronizationContext _ui;
    private readonly System.Windows.Forms.Timer _saveTimer;
    private readonly System.Windows.Forms.Timer _reloadTimer;
    private FileSystemWatcher? _watcher;
    private string? _lastWrittenText;

    public ConfigStore(SynchronizationContext ui)
    {
        _ui = ui;
        Directory = Util.AppPaths.Directory;
        FilePath = Path.Combine(Directory, "config.json");

        _saveTimer = new System.Windows.Forms.Timer { Interval = 800 };
        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            try { Save(); }
            catch (DismantleException ex) { Log.Problem(LogLevel.Error, LogCat.Config, ex.Error); }
        };

        _reloadTimer = new System.Windows.Forms.Timer { Interval = 300 };
        _reloadTimer.Tick += (_, _) =>
        {
            _reloadTimer.Stop();
            ReloadFromDisk();
        };
    }

    public string Directory { get; }
    public string FilePath { get; }
    public AppConfig Config { get; private set; } = AppConfig.CreateDefault();

    /// <summary>Plik konfiguracji został właśnie utworzony (pierwsze uruchomienie).</summary>
    public bool CreatedNew { get; private set; }

    /// <summary>Tylko do odczytu: Save nic nie zapisuje (np. zrzuty okien `ui snapshot` na prawdziwych ustawieniach).</summary>
    public bool ReadOnly { get; set; }

    /// <summary>Plik został zmieniony z zewnątrz i poprawnie wczytany.</summary>
    public event Action<AppConfig>? Reloaded;

    /// <summary>Plik zmieniony z zewnątrz zawiera błąd (konfiguracja pozostaje bez zmian). Argument: czytelny opis.</summary>
    public event Action<string>? ReloadFailed;

    /// <summary>Wczytanie przy starcie aplikacji (z kopią zepsutego pliku i obserwowaniem zmian).</summary>
    public void Load()
    {
        System.IO.Directory.CreateDirectory(Directory);
        if (File.Exists(FilePath))
        {
            string text = string.Empty;
            try
            {
                text = File.ReadAllText(FilePath);
                Config = Parse(text, out bool normalized, applyLanguage: true);
                _lastWrittenText = text;
                ReportWarnings(text);
                Log.Info(LogCat.Config, "Settings loaded", new { path = FilePath, profiles = Config.Profiles.Count, active = Config.ActiveProfile, language = Config.Language, normalized });
                // Plik z innym numerem formatu: zapisz go od razu w bieżącym formacie.
                if (normalized) Save();
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or NotSupportedException or IOException)
            {
                // Zostaw zepsuty plik w spokoju (kopia), zacznij od domyślnych ustawień.
                var backup = FilePath + ".bad-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                try { File.Copy(FilePath, backup, overwrite: true); }
                catch (Exception copyFailure) { Log.Warn(LogCat.Config, "Could not back up the damaged config.json", new { backup }, copyFailure); }
                var problem = ex is IOException ? ex.Message : ConfigValidator.Summarize(ConfigValidator.Validate(text));
                Log.Error(LogCat.Config, $"config.json is invalid; starting with default settings. {problem}", ex,
                    new { path = FilePath, backup }, ErrorCodes.ConfigSyntax.Id);
                Config = AppConfig.CreateDefault();
                Save();
                _ui.Post(_ => ReloadFailed?.Invoke(Localization.Loc.T("error.config.backup", problem, backup)), null);
            }
        }
        else
        {
            Config = AppConfig.CreateDefault();
            Save();
            CreatedNew = true;
            Log.Info(LogCat.Config, "No settings yet; default settings created", new { path = FilePath });
        }

        StartWatching();
    }

    /// <summary>
    /// Wczytanie dla CLI (bez obserwowania pliku, bez zmiany języka interfejsu). Brak pliku → ustawienia domyślne
    /// (zapisane tylko przy <paramref name="createIfMissing"/>). Zły plik → DismantleException z dokładnym opisem.
    /// </summary>
    public void LoadQuiet(bool createIfMissing)
    {
        if (!File.Exists(FilePath))
        {
            Config = AppConfig.CreateDefault();
            CreatedNew = true;
            if (createIfMissing) Save();
            return;
        }
        string text;
        try { text = File.ReadAllText(FilePath); }
        catch (Exception ex)
        {
            throw Fail.Because(ErrorCodes.ConfigReadFailed, $"config.json could not be read: {ex.Message}", data: new { path = FilePath }, cause: ex);
        }
        var validation = ConfigValidator.Validate(text);
        if (!validation.IsValid || validation.Config is null)
        {
            var first = validation.Issues.First(i => i.Severity == "error");
            throw Fail.Because(ErrorCodes.ConfigSyntax.Id == first.Code ? ErrorCodes.ConfigSyntax : ErrorCodes.ConfigInvalidValue,
                $"config.json has {validation.Errors} error(s). First: {first.Path} ({first.Location}): {first.Message}",
                hint: (first.Hint is null ? string.Empty : first.Hint + " ") + "Run `dismantle config validate` for the full list.",
                data: new { path = FilePath, issues = validation.Issues });
        }
        Config = validation.Config;
        _lastWrittenText = text;
    }

    /// <summary>Zapisz za chwilę (np. po serii zmian kółkiem myszy).</summary>
    public void RequestSave()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    /// <summary>Zapisz teraz (atomowo: plik tymczasowy, potem podmiana). Błąd → DismantleException DSM3004 z przyczyną.</summary>
    public void Save()
    {
        _saveTimer.Stop();
        if (ReadOnly)
        {
            Log.Trace(LogCat.Config, "Read-only settings store: not saved");
            return;
        }
        Config.Normalize();
        var text = JsonSerializer.Serialize(Config, JsonOptions);
        if (text == _lastWrittenText && File.Exists(FilePath)) return;

        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, text);
            _lastWrittenText = text;
            File.Move(tmp, FilePath, overwrite: true);
            Log.Debug(LogCat.Config, "Settings saved", new { path = FilePath, bytes = text.Length });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw Fail.Because(ErrorCodes.ConfigWriteFailed, $"config.json could not be saved: {ex.Message}",
                data: new { path = FilePath }, cause: ex);
        }
    }

    /// <summary>Zapamiętaj obecny stan (do "Cofnij zmiany").</summary>
    public string TakeSnapshot()
    {
        Config.Normalize();
        return JsonSerializer.Serialize(Config, JsonOptions);
    }

    /// <summary>Przywróć stan zapamiętany przez TakeSnapshot i zapisz go.</summary>
    public AppConfig RestoreSnapshot(string snapshot)
    {
        Config = Parse(snapshot, out _, applyLanguage: true);
        Save();
        return Config;
    }

    /// <summary>Podmień całą konfigurację (np. „Przywróć domyślne”) i zapisz.</summary>
    public AppConfig Replace(AppConfig config)
    {
        config.Normalize();
        Config = config;
        Save();
        return Config;
    }

    /// <summary>Wczytaj plik teraz, nawet jeśli nie zmienił się od ostatniego zapisu (komenda `dismantle config reload`).</summary>
    public void ReloadNow()
    {
        _lastWrittenText = null;
        ReloadFromDisk();
    }

    /// <summary>Konfiguracja w postaci JSON (tak jak w pliku).</summary>
    public string Serialize() => ToJson(Config);

    /// <summary>Dowolna konfiguracja w postaci JSON pliku config.json (selftest, CLI).</summary>
    public static string ToJson(AppConfig config) => JsonSerializer.Serialize(config, JsonOptions);

    /// <summary>
    /// config.json z dysku albo null (brak pliku albo błąd - zapisany w dzienniku jako spodziewany, z celem odczytu).
    /// Dla narzędzi, którym wystarczą ustawienia "jeśli są" (diagnostyka, OCR z CLI).
    /// </summary>
    public static AppConfig? TryReadFile(string purpose)
    {
        try
        {
            return File.Exists(Util.AppPaths.Config) ? ParseText(File.ReadAllText(Util.AppPaths.Config)) : null;
        }
        catch (Exception ex)
        {
            Diag.Expected(ex, LogCat.Config, $"reading config.json for {purpose} (defaults used)");
            return null;
        }
    }

    /// <summary>Odczyt tekstu config.json bez efektów ubocznych (do walidacji i CLI).</summary>
    public static AppConfig ParseText(string text) => Parse(text, out _, applyLanguage: false);

    private static AppConfig Parse(string text, out bool normalized, bool applyLanguage)
    {
        var cfg = JsonSerializer.Deserialize<AppConfig>(text, JsonOptions) ?? throw new InvalidDataException("config.json is empty (it contains only null).");

        // Język ustaw przed uzupełnianiem (brakujące profile dostają nazwy w języku użytkownika).
        if (applyLanguage) Localization.Loc.Instance.SetLanguage(cfg.Language);

        int version = cfg.Version;
        cfg.Normalize();
        normalized = cfg.Version != version;
        return cfg;
    }

    /// <summary>Ostrzeżenia z walidacji (nieznane pola, wartości spoza zakresu) - do dziennika, żeby nie ginęły po cichu.</summary>
    private static void ReportWarnings(string text)
    {
        try
        {
            var validation = ConfigValidator.Validate(text);
            foreach (var issue in validation.Issues)
                Log.Warn(LogCat.Config, $"config.json: {issue.Path} ({issue.Location}): {issue.Message}", new { hint = issue.Hint }, code: issue.Code);
        }
        catch (Exception ex)
        {
            Diag.Unexpected(ex, LogCat.Config, "validating config.json", canThrow: false);
        }
    }

    private void StartWatching()
    {
        _watcher = new FileSystemWatcher(Directory, Path.GetFileName(FilePath))
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
            EnableRaisingEvents = true,
        };
        FileSystemEventHandler onChange = (_, _) => _ui.Post(_ =>
        {
            _reloadTimer.Stop();
            _reloadTimer.Start();
        }, null);
        _watcher.Changed += onChange;
        _watcher.Created += onChange;
        _watcher.Renamed += (_, _) => onChange(null!, null!);
        _watcher.Error += (_, e) => Log.Warn(LogCat.Config, "Watching config.json for changes failed; external edits may be missed until restart", ex: e.GetException());
    }

    private void ReloadFromDisk()
    {
        string text;
        try
        {
            text = File.ReadAllText(FilePath);
        }
        catch (IOException ex)
        {
            // Plik jeszcze zapisywany przez edytor - spróbuj ponownie za chwilę.
            Diag.Expected(ex, LogCat.Config, "config.json is still being written; retrying");
            _reloadTimer.Start();
            return;
        }
        catch (Exception ex)
        {
            Log.Warn(LogCat.Config, "Could not read config.json after it changed", new { path = FilePath }, ex, ErrorCodes.ConfigReadFailed.Id);
            return;
        }

        if (text == _lastWrittenText) return; // to nasz własny zapis

        var validation = ConfigValidator.Validate(text);
        if (!validation.IsValid || validation.Config is null)
        {
            _lastWrittenText = text; // nie zgłaszaj tego samego błędu w kółko
            var problem = ConfigValidator.Summarize(validation);
            Log.Warn(LogCat.Config, $"config.json was changed on disk but is invalid; keeping the previous settings. {problem}",
                new { path = FilePath, issues = validation.Issues }, code: ErrorCodes.ConfigSyntax.Id);
            ReloadFailed?.Invoke(problem);
            return;
        }

        foreach (var issue in validation.Issues)
            Log.Warn(LogCat.Config, $"config.json: {issue.Path} ({issue.Location}): {issue.Message}", new { hint = issue.Hint }, code: issue.Code);

        var cfg = Parse(text, out _, applyLanguage: true);
        Config = cfg;
        _lastWrittenText = text;
        Log.Info(LogCat.Config, "Settings reloaded after an external change", new { profiles = cfg.Profiles.Count, active = cfg.ActiveProfile });
        Reloaded?.Invoke(cfg);
    }

    public void Dispose()
    {
        if (_saveTimer.Enabled)
        {
            try { Save(); }
            catch (DismantleException ex) { Log.Problem(LogLevel.Error, LogCat.Config, ex.Error); }
        }
        _saveTimer.Dispose();
        _reloadTimer.Dispose();
        _watcher?.Dispose();
    }
}
