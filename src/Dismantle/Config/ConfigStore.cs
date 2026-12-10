using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Dismantle.Config;

/// <summary>
/// Wczytuje i zapisuje config.json, a gdy plik zostanie zmieniony z zewnątrz
/// (np. w Notatniku) — wczytuje go ponownie i zgłasza zdarzenie Reloaded.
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
            Save();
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

    /// <summary>Plik został zmieniony z zewnątrz i poprawnie wczytany.</summary>
    public event Action<AppConfig>? Reloaded;

    /// <summary>Plik zmieniony z zewnątrz zawiera błąd (konfiguracja pozostaje bez zmian).</summary>
    public event Action<string>? ReloadFailed;

    public void Load()
    {
        System.IO.Directory.CreateDirectory(Directory);
        MigrateFromOldName();
        if (File.Exists(FilePath))
        {
            try
            {
                var text = File.ReadAllText(FilePath);
                Config = Parse(text, out bool migrated);
                _lastWrittenText = text;
                // Starsza wersja pliku (np. bez profilu "tekst pod myszką") — zapisz od razu po uzupełnieniu.
                if (migrated) Save();
            }
            catch (Exception ex)
            {
                // Zostaw zepsuty plik w spokoju (kopia), zacznij od domyślnych ustawień.
                var backup = FilePath + ".bad-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                try { File.Copy(FilePath, backup, overwrite: true); } catch { /* ignoruj */ }
                Config = AppConfig.CreateDefault();
                Save();
                _ui.Post(_ => ReloadFailed?.Invoke(Localization.Loc.T("error.config.backup", ex.Message, backup)), null);
            }
        }
        else
        {
            Config = AppConfig.CreateDefault();
            Save();
            CreatedNew = true;
        }

        StartWatching();
    }

    /// <summary>Zapisz za chwilę (np. po serii zmian kółkiem myszy).</summary>
    public void RequestSave()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    public void Save()
    {
        _saveTimer.Stop();
        Config.Normalize();
        var text = JsonSerializer.Serialize(Config, JsonOptions);
        if (text == _lastWrittenText && File.Exists(FilePath)) return;

        System.IO.Directory.CreateDirectory(Directory);
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, text);
        _lastWrittenText = text;
        File.Move(tmp, FilePath, overwrite: true);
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
        Config = Parse(snapshot);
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

    private static AppConfig Parse(string text) => Parse(text, out _);

    /// <summary>
    /// Program nazywał się wcześniej "Dimmer" — przenieś jego ustawienia z %APPDATA%\Dimmer,
    /// jeśli nowych jeszcze nie ma (stary folder zostaje nietknięty).
    /// </summary>
    private void MigrateFromOldName()
    {
        if (File.Exists(FilePath) || !Util.AppPaths.IsDefault) return;
        var oldFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Dimmer", "config.json");
        try
        {
            if (File.Exists(oldFile)) File.Copy(oldFile, FilePath);
        }
        catch
        {
            // Nie udało się — zaczniemy od ustawień domyślnych.
        }
    }

    private static AppConfig Parse(string text, out bool migrated)
    {
        var cfg = JsonSerializer.Deserialize<AppConfig>(text, JsonOptions) ?? throw new InvalidDataException("Empty configuration file.");

        // Stara nazwa pola z czasów "Dimmer": dimmerKey → dismantleKey.
        bool renamedKey = false;
        if (!text.Contains("\"dismantleKey\"", StringComparison.OrdinalIgnoreCase) &&
            System.Text.Json.Nodes.JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })?["dimmerKey"] is { } oldKey)
        {
            cfg.DismantleKey = oldKey.GetValue<string>();
            renamedKey = true;
        }

        // Wersje sprzed 4 były tylko po polsku — zostaw użytkownikowi polski zamiast nagłej zmiany na język systemu.
        if (cfg.Version < 4 && (string.IsNullOrWhiteSpace(cfg.Language) || cfg.Language.Equals("auto", StringComparison.OrdinalIgnoreCase)))
            cfg.Language = "pl";

        // Język ustaw przed uzupełnianiem (nowe profile dostają nazwy w języku użytkownika).
        Localization.Loc.Instance.SetLanguage(cfg.Language);

        int version = cfg.Version;
        cfg.Normalize();
        migrated = cfg.Version != version || renamedKey;
        return cfg;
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
    }

    private void ReloadFromDisk()
    {
        string text;
        try
        {
            text = File.ReadAllText(FilePath);
        }
        catch (IOException)
        {
            // Plik jeszcze zapisywany przez edytor — spróbuj ponownie za chwilę.
            _reloadTimer.Start();
            return;
        }
        catch (Exception)
        {
            return;
        }

        if (text == _lastWrittenText) return; // to nasz własny zapis

        try
        {
            var cfg = Parse(text);
            Config = cfg;
            _lastWrittenText = text;
            Reloaded?.Invoke(cfg);
        }
        catch (Exception ex)
        {
            _lastWrittenText = text; // nie zgłaszaj tego samego błędu w kółko
            ReloadFailed?.Invoke(ex.Message);
        }
    }

    public void Dispose()
    {
        if (_saveTimer.Enabled) Save();
        _saveTimer.Dispose();
        _reloadTimer.Dispose();
        _watcher?.Dispose();
    }
}
