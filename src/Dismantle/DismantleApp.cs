using System.Drawing;
using System.IO;
using System.Windows.Forms;
using Dismantle.Config;
using Dismantle.Core;
using Dismantle.Diagnostics;
using Dismantle.Element;
using Dismantle.Input;
using Dismantle.Ipc;
using Dismantle.Localization;
using Dismantle.Rendering;
using Dismantle.Text;
using Dismantle.UI;
using Dismantle.UI.Settings;
using Dismantle.UI.Tour;
using Dismantle.Util;
using Microsoft.Win32;

namespace Dismantle;

/// <summary>Łączy wszystkie części: konfigurację, nakładkę, klawisz Dismantle, zasobnik, ustawienia i samouczek.</summary>
internal sealed partial class DismantleApp : ApplicationContext
{
    private readonly SynchronizationContext _ui;
    private readonly ConfigStore _store;
    private readonly FocusController _controller;
    private readonly DismantleKeyHandler _keys;
    private readonly object _trackerLock = new();
    private TextTracker? _text;        // powstaje przy pierwszym użyciu trybu tekstu
    private ElementTracker? _element;  // powstaje przy pierwszym użyciu trybu elementu
    private readonly NotifyIcon _tray;
    private readonly ContextMenuStrip _menu = new();
    private readonly ModernMenuRenderer _menuRenderer = new();
    private readonly Osd _osd;
    private readonly Icon _iconOn = IconFactory.Create(true);
    private readonly Icon _iconOff = IconFactory.Create(false);
    private readonly System.Windows.Forms.Timer _rebuildTimer = new() { Interval = 600 };
    private readonly System.Windows.Forms.Timer _resizeOsdTimer = new() { Interval = 60 };
    private readonly RegisteredWaitHandle? _showSettingsWait;
    private readonly RegisteredWaitHandle? _quitWait;

    private List<OverlayWindow> _windows = new();
    private OverlayRenderer? _renderer;
    private SettingsWindow? _settings;
    private TourWindow? _tour;
    private IpcServer? _ipc;
    private System.Windows.Forms.Timer? _peekTimer;
    private int _renderFailures;
    private bool _resizing;

    public DismantleApp(bool startEnabled, bool showTour, EventWaitHandle? showSettingsSignal, EventWaitHandle? quitSignal)
    {
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        Dev.UiContext = _ui;
        CrashReporter.StateProvider = () => State();
        CrashReporter.Cleanup = () =>
        {
            if (_tray is not null) _tray.Visible = false;
        };

        // Język: przy pierwszym uruchomieniu po instalacji ten wybrany w instalatorze, inaczej angielski; potem z ustawień.
        var installLanguage = TakeInstallLanguage();
        Loc.Instance.SetLanguage(installLanguage ?? "en");

        _store = new ConfigStore(_ui);
        _store.Load();
        if (_store.CreatedNew && installLanguage is not null)
        {
            _store.Config.Language = installLanguage;
            _store.Save();
        }
        Loc.Instance.SetLanguage(_store.Config.Language);
        // Nieprzemianowane domyślne profile mają nazwy w języku programu (np. ustawienia z czasów innego języka).
        if (_store.Config.TranslateDefaultProfileNames()) _store.Save();
        _store.Reloaded += OnConfigReloaded;
        _store.ReloadFailed += msg => ShowBalloon(Loc.T("error.config.title"), msg + "\n" + Loc.T("error.config.kept"), ToolTipIcon.Warning);

        var cfg = _store.Config;
        _controller = new FocusController(cfg);
        if (startEnabled) _controller.SetEnabled(true);

        // Tekst (OCR) i element (UI Automation) pod myszką: wątki w tle, tworzone dopiero przy pierwszym użyciu.
        _controller.SetTextSource(() => _text?.Current);
        _controller.SetElementSource(() => _element?.Current);
        _controller.Changed += () =>
        {
            _renderer?.Wake();
            EnsureTrackers();
            _text?.Wake();
            _element?.Wake();
        };
        EnsureTrackers();

        _osd = new Osd();
        _ = _osd.Handle;

        _menu.Opening += (_, _) => BuildMenu(_menu);
        _tray = new NotifyIcon { Icon = _iconOff, Visible = true, ContextMenuStrip = _menu };
        _tray.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) DoAction(DismantleAction.Toggle, -1);
        };
        _tray.BalloonTipClicked += (_, _) => OpenSettings();

        _keys = new DismantleKeyHandler(_ui, cfg.DismantleKey, cfg.HoldDelayMs)
        {
            IsOverlayVisible = () => _controller.EffectiveVisible,
            CanDragResize = () => _controller.CanResize,
            CanNavigateText = () => _controller.IsTextModeVisible || _controller.IsElementModeVisible,
        };
        _keys.Action += DoAction;
        _keys.HoldChanged += held =>
        {
            _controller.SetInvertHeld(held);
            _tour?.NotifyHold(held);
        };
        _keys.Wheel += (notches, shift) =>
        {
            if (Wheel(notches, shift) is { } feedback) Osd(feedback);
        };
        _keys.DragResize += OnDragResize;
        _keys.KeyboardHookFailed += error =>
        {
            Log.Error(LogCat.Input, $"Keyboard shortcuts are not working: the hook failed 5 times ({HResults.Win32(error)})",
                data: new { win32Error = error }, code: ErrorCodes.KeyboardHookFailed.Id);
            ShowBalloon("Dismantle", Loc.T("error.hook", error), ToolTipIcon.Warning);
        };
        _resizeOsdTimer.Tick += (_, _) => Osd(_controller.SizeFeedback);

        _rebuildTimer.Tick += (_, _) =>
        {
            _rebuildTimer.Stop();
            RebuildOverlay();
        };
        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;

        if (showSettingsSignal is not null)
        {
            // Ponowne uruchomienie Dismantle.exe otwiera ustawienia w już działającej kopii.
            _showSettingsWait = ThreadPool.RegisterWaitForSingleObject(showSettingsSignal,
                (_, _) => _ui.Post(_ => OpenSettings(), null), null, Timeout.Infinite, executeOnlyOnce: false);
        }
        if (quitSignal is not null)
        {
            // "Dismantle.exe --quit" (używa go instalator): zamknij się porządnie, zapisując ustawienia.
            _quitWait = ThreadPool.RegisterWaitForSingleObject(quitSignal,
                (_, _) => _ui.Post(_ => ExitThread(), null), null, Timeout.Infinite, executeOnlyOnce: true);
        }

        Loc.Instance.LanguageChanged += UpdateTray;

        RebuildOverlay();
        UpdateTray();

        // Wiersz poleceń (dismantle.com / Dismantle.exe <komenda>) rozmawia z tą kopią przez nazwany potok.
        try
        {
            _ipc = new IpcServer(request => Cli.CliApp.HandleRemote(request, this));
            _ipc.Start();
        }
        catch (Exception ex)
        {
            Diag.Unexpected(ex, LogCat.Ipc, "starting the command pipe for the CLI");
        }

        Log.Info(LogCat.App, "Dismantle started", new
        {
            version = BuildInfo.Describe(),
            pid = Environment.ProcessId,
            settingsFolder = AppPaths.Directory,
            dev = Dev.Describe(),
            log = LogSettings.Describe(),
            monitors = _windows.Count,
            language = Loc.Instance.Language,
            profile = _controller.Profile.Name,
            mode = _controller.Mode,
            enabled = _controller.Enabled,
        });

        // Po starcie oddaj systemowi pamięć użytą przy uruchamianiu (program zwykle tylko czeka w zasobniku).
        MemoryTrimmer.TrimSoon(8000);

        // Pierwsze uruchomienie (albo pierwsze po aktualizacji): krótki samouczek.
        if (showTour || _store.CreatedNew || !cfg.TourCompleted)
            _ui.Post(_ => OpenTour(), null);
    }

    /// <summary>Język wybrany w instalatorze (plik install-language.txt) - odczytaj i usuń.</summary>
    private static string? TakeInstallLanguage()
    {
        try
        {
            var path = AppPaths.InstallLanguage;
            if (!File.Exists(path)) return null;
            var code = File.ReadAllText(path).Trim().ToLowerInvariant();
            File.Delete(path);
            Log.Info(LogCat.Config, "Language chosen in the installer", new { code });
            return Loc.Languages.Any(l => l.Code == code) ? code : null;
        }
        catch (Exception ex)
        {
            Log.Warn(LogCat.Config, "Could not read install-language.txt left by the installer", new { path = AppPaths.InstallLanguage }, ex);
            return null;
        }
    }

    protected override void ExitThreadCore()
    {
        Log.Info(LogCat.App, "Dismantle is closing", new { uptimeSeconds = Math.Round((DateTimeOffset.Now - StartedAt).TotalSeconds) });
        _ipc?.Dispose();
        _peekTimer?.Dispose();
        Loc.Instance.LanguageChanged -= UpdateTray;
        _tour?.Close();
        _settings?.Close();
        _showSettingsWait?.Unregister(null);
        _quitWait?.Unregister(null);
        SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        _keys.Dispose();
        _text?.Dispose();
        _element?.Dispose();
        _renderer?.Dispose();
        _renderer = null;
        foreach (var w in _windows) w.Dispose();
        _windows.Clear();
        _store.Dispose();
        _tray.Visible = false;
        _tray.Dispose();
        _menu.Dispose();
        _osd.Dispose();
        _rebuildTimer.Dispose();
        _resizeOsdTimer.Dispose();
        base.ExitThreadCore();
    }
}
