using System.Drawing;
using System.IO;
using System.Windows.Forms;
using Dismantle.Config;
using Dismantle.Core;
using Dismantle.Element;
using Dismantle.Input;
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
internal sealed class DismantleApp : ApplicationContext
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
    private int _renderFailures;
    private bool _resizing;

    public DismantleApp(bool startEnabled, bool showTour, EventWaitHandle? showSettingsSignal, EventWaitHandle? quitSignal)
    {
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();

        // Język: przy pierwszym uruchomieniu po instalacji — ten wybrany w instalatorze, potem z ustawień.
        var installLanguage = TakeInstallLanguage();
        Loc.Instance.SetLanguage(installLanguage ?? "auto");

        _store = new ConfigStore(_ui);
        _store.Load();
        if (_store.CreatedNew && installLanguage is not null)
        {
            _store.Config.Language = installLanguage;
            _store.Save();
        }
        Loc.Instance.SetLanguage(_store.Config.Language);
        Autostart.MigrateFromOldName();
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
            if (!shift && _controller.IsElementModeVisible)
            {
                // Element: kółko w górę — większy element (rodzic), w dół — mniejszy.
                if (_element?.ChangeLevel(notches) is { } level) Osd(level);
                return;
            }
            if (_controller.AdjustWithWheel(notches, shift) is not { } feedback) return;
            _store.RequestSave();
            _settings?.RefreshValues();
            Osd(feedback);
        };
        _keys.DragResize += OnDragResize;
        _keys.KeyboardHookFailed += error => ShowBalloon("Dismantle", Loc.T("error.hook", error), ToolTipIcon.Warning);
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

        // Po starcie oddaj systemowi pamięć użytą przy uruchamianiu (program zwykle tylko czeka w zasobniku).
        MemoryTrimmer.TrimSoon(8000);

        // Pierwsze uruchomienie (albo pierwsze po aktualizacji): krótki samouczek.
        if (showTour || _store.CreatedNew || !cfg.TourCompleted)
            _ui.Post(_ => OpenTour(), null);
    }

    /// <summary>Język wybrany w instalatorze (plik install-language.txt) — odczytaj i usuń.</summary>
    private static string? TakeInstallLanguage()
    {
        try
        {
            var path = AppPaths.InstallLanguage;
            if (!File.Exists(path)) return null;
            var code = File.ReadAllText(path).Trim().ToLowerInvariant();
            File.Delete(path);
            return Loc.Languages.Any(l => l.Code == code) ? code : null;
        }
        catch
        {
            return null;
        }
    }

    // ---------------- Akcje ----------------

    private void DoAction(DismantleAction action, int profileIndex)
    {
        var key = DismantleKeyHandler.KeyDisplayName(_store.Config.DismantleKey);
        switch (action)
        {
            case DismantleAction.Toggle:
            {
                bool on = _controller.Toggle();
                var p = _controller.Profile;
                Osd(on
                    ? new Feedback(Loc.T("osd.on"), p.Name, _controller.Mode)
                    : new Feedback(Loc.T("osd.off"), Loc.T("osd.off.hint", key), Glyph: Glyphs.Brightness));
                break;
            }
            case DismantleAction.Profile:
            {
                var p = _controller.SelectProfile(profileIndex);
                if (p is null)
                {
                    Osd(new Feedback(Loc.T("osd.noProfile", profileIndex + 1), Loc.T("osd.noProfile.hint"), Glyph: Glyphs.Info));
                    break;
                }
                _store.RequestSave();
                _settings?.RefreshValues();
                Osd(new Feedback(p.Name, Loc.T("osd.profile", profileIndex + 1, Profile.ModeName(p.Mode)), p.Mode));
                break;
            }
            case DismantleAction.NextMode:
            {
                var m = _controller.NextMode();
                var subtitle = m == FocusMode.Text
                    ? Loc.T("osd.modeHint.Text", Profile.UnitName(_controller.Profile.TextUnit), key)
                    : Loc.T($"osd.modeHint.{m}", key);
                Osd(new Feedback(Profile.ModeName(m), subtitle, m));
                break;
            }
            case DismantleAction.NextText:
            case DismantleAction.PreviousText:
            {
                int dir = action == DismantleAction.NextText ? +1 : -1;
                if (_controller.Mode == FocusMode.Element) _element?.Navigate(dir);
                else _text?.Navigate(dir);
                break;
            }
            case DismantleAction.ToggleAxisLock:
            {
                var a = _controller.ToggleAxisLock();
                Osd(a == AxisLock.None
                    ? new Feedback(Loc.T("osd.axis.off"), Loc.T("osd.axis.off.hint"), Glyph: Glyphs.Unlock)
                    : new Feedback(Loc.T("osd.axis.on"), Loc.T("osd.axis.on.hint"), Glyph: Glyphs.Lock));
                break;
            }
            case DismantleAction.ToggleFreeze:
            {
                bool f = _controller.ToggleFrozen();
                Osd(f
                    ? new Feedback(Loc.T("osd.pin.on"), Loc.T("osd.pin.on.hint"), Glyph: Glyphs.Pin)
                    : new Feedback(Loc.T("osd.pin.off"), Loc.T("osd.pin.off.hint"), Glyph: Glyphs.Unpin));
                break;
            }
        }
        UpdateTray();
    }

    /// <summary>Utwórz wątek OCR / UI Automation dopiero, gdy jego tryb jest używany (oszczędza pamięć i wątki).</summary>
    private void EnsureTrackers()
    {
        var mode = _controller.Mode;
        if (mode == FocusMode.Text && _text is null)
        {
            lock (_trackerLock)
            {
                if (_text is null)
                {
                    var tracker = new TextTracker(() => _controller.GetTextRequest(), () => _controller.NotifyTextChanged());
                    tracker.OcrUnavailable += () => _ui.Post(_ =>
                        ShowBalloon(Loc.T("error.ocr.title"), Loc.T("error.ocr.text"), ToolTipIcon.Warning), null);
                    _text = tracker;
                }
            }
        }
        if (mode == FocusMode.Element && _element is null)
        {
            lock (_trackerLock)
            {
                _element ??= new ElementTracker(() => _controller.GetElementRequest(), () => _controller.NotifyTextChanged());
            }
        }
    }

    private void OnDragResize(bool start)
    {
        if (start)
        {
            _resizing = _controller.BeginResize();
            if (_resizing)
            {
                Osd(_controller.SizeFeedback);
                _resizeOsdTimer.Start();
            }
            return;
        }

        if (!_resizing) return;
        _resizing = false;
        _resizeOsdTimer.Stop();
        _controller.EndResize();
        _store.RequestSave();
        _settings?.RefreshValues();
        Osd(_controller.SizeFeedback);
    }

    private void Osd(Feedback feedback)
    {
        if (_store.Config.ShowOsd) _osd.ShowMessage(feedback.Title, feedback.Subtitle, feedback.Mode, feedback.Glyph);
    }

    private void OnConfigReloaded(AppConfig cfg)
    {
        ApplyConfig(cfg);
        _settings?.ReloadFromStore();
        Osd(new Feedback(Loc.T("osd.reloaded"), "config.json", Glyph: Glyphs.Refresh));
    }

    /// <summary>Cała konfiguracja podmieniona (plik zmieniony z zewnątrz albo "Cofnij zmiany").</summary>
    private void ApplyConfig(AppConfig cfg)
    {
        _controller.ApplyConfig(cfg);
        OnGeneralSettingsChanged();
    }

    private void OnGeneralSettingsChanged()
    {
        var cfg = _store.Config;
        Loc.Instance.SetLanguage(cfg.Language);
        _keys.Configure(cfg.DismantleKey, cfg.HoldDelayMs);
        UpdateTray();
    }

    // ---------------- Okna: ustawienia i samouczek ----------------

    private void OpenSettings() => OpenSettings(null);

    private void OpenSettings(string? page)
    {
        if (_settings is not null)
        {
            if (_settings.WindowState == System.Windows.WindowState.Minimized)
                _settings.WindowState = System.Windows.WindowState.Normal;
            if (page is not null) _settings.ShowPage(page);
            _settings.Activate();
            return;
        }

        try
        {
            EnsureWpf();
            var window = new SettingsWindow(new SettingsHost(_store, _controller, OnGeneralSettingsChanged, ApplyConfig, () => OpenTour()));
            System.Windows.Forms.Integration.ElementHost.EnableModelessKeyboardInterop(window);
            window.Closed += (_, _) =>
            {
                _settings = null;
                UpdateTray();
                MemoryTrimmer.TrimSoon(1500);
            };
            _settings = window;
            if (page is not null) window.ShowPage(page);
            window.Show();
            window.Activate();
        }
        catch (Exception ex)
        {
            Log.Write($"Could not open settings: {ex}");
            ShowBalloon(Loc.T("error.settings.title"), ex.Message, ToolTipIcon.Error);
        }
    }

    private void OpenTour()
    {
        if (_tour is not null)
        {
            _tour.Activate();
            return;
        }

        try
        {
            EnsureWpf();
            bool firstTime = !_store.Config.TourCompleted;
            var tour = new TourWindow(new SettingsHost(_store, _controller, OnGeneralSettingsChanged, ApplyConfig, () => { }), page => OpenSettings(page));
            System.Windows.Forms.Integration.ElementHost.EnableModelessKeyboardInterop(tour);
            tour.Closed += (_, _) =>
            {
                _tour = null;
                if (!_store.Config.TourCompleted)
                {
                    _store.Config.TourCompleted = true;
                    _store.Save();
                }
                UpdateTray();
                if (firstTime)
                {
                    // Pierwszy raz: powiedz, gdzie szukać programu po zamknięciu samouczka.
                    var key = DismantleKeyHandler.KeyDisplayName(_store.Config.DismantleKey);
                    ShowBalloon(Loc.T("balloon.tray.title"), Loc.T("balloon.tray.text", key), ToolTipIcon.Info);
                }
                MemoryTrimmer.TrimSoon(1500);
            };
            _tour = tour;
            tour.Show();
            tour.Activate();
        }
        catch (Exception ex)
        {
            Log.Write($"Could not open the tour: {ex}");
            ShowBalloon(Loc.T("error.settings.title"), ex.Message, ToolTipIcon.Error);
        }
    }

    /// <summary>
    /// WPF (okno ustawień, samouczek) w aplikacji WinForms: jeden obiekt Application dla motywu Fluent.
    /// Tworzony dopiero przy pierwszym otwarciu okna — dzięki temu program w zasobniku zajmuje mniej pamięci.
    /// </summary>
    private static void EnsureWpf() => WpfHost.Ensure();

    // ---------------- Nakładka ----------------

    private void RebuildOverlay()
    {
        _renderer?.Dispose();
        _renderer = null;
        foreach (var w in _windows) w.Dispose();
        _windows.Clear();

        var monitors = Monitors.GetAll();
        if (monitors.Count == 0) return;

        _windows = monitors.Select(m => new OverlayWindow(m)).ToList();
        _controller.SetMonitors(monitors);
        _controller.SetOwnWindows(_windows.Select(w => w.Handle).Append(_osd.Handle));

        var renderer = new OverlayRenderer(_controller, _windows);
        renderer.Failed += ex => _ui.Post(_ => OnRenderFailed(ex), null);
        _renderer = renderer;
        renderer.Start();
    }

    private void OnRenderFailed(Exception ex)
    {
        _renderFailures++;
        Log.Write($"Render error: {ex}");
        if (_renderFailures > 5)
        {
            ShowBalloon(Loc.T("error.graphics.title"), ex.Message, ToolTipIcon.Error);
            return;
        }
        _rebuildTimer.Stop();
        _rebuildTimer.Start();
    }

    private void OnDisplayChanged(object? sender, EventArgs e) => _ui.Post(_ =>
    {
        _renderFailures = 0;
        _rebuildTimer.Stop();
        _rebuildTimer.Start();
    }, null);

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume) OnDisplayChanged(sender, e);
    }

    // ---------------- Zasobnik ----------------

    private void UpdateTray()
    {
        bool on = _controller.Enabled;
        _tray.Icon = on ? _iconOn : _iconOff;
        var p = _controller.Profile;
        var text = Loc.T(on ? "tray.tooltip.on" : "tray.tooltip.off", p.Name, Profile.ModeName(_controller.Mode));
        _tray.Text = text.Length > 127 ? text[..127] : text;
        _settings?.RefreshState();
        _tour?.RefreshState();
    }

    private void BuildMenu(ContextMenuStrip menu)
    {
        var cfg = _store.Config;
        var state = new TrayMenuState(
            On: _controller.Enabled,
            Visible: _controller.EffectiveVisible,
            Active: _controller.Profile,
            Mode: _controller.Mode,
            Profiles: cfg.Profiles,
            KeyName: DismantleKeyHandler.KeyDisplayName(cfg.DismantleKey),
            Axis: _controller.AxisLock,
            Frozen: _controller.Frozen);
        var actions = new TrayMenuActions(
            Toggle: () => DoAction(DismantleAction.Toggle, -1),
            SelectProfile: index => DoAction(DismantleAction.Profile, index),
            SetMode: mode =>
            {
                _controller.SetMode(mode);
                _controller.SetEnabled(true);
                UpdateTray();
            },
            SetOpacity: value =>
            {
                _controller.SetDimOpacity(value);
                _store.RequestSave();
                _settings?.RefreshValues();
            },
            ToggleAxis: () => DoAction(DismantleAction.ToggleAxisLock, -1),
            TogglePin: () => DoAction(DismantleAction.ToggleFreeze, -1),
            OpenSettings: OpenSettings,
            OpenTour: OpenTour,
            Quit: ExitThread);
        TrayMenu.Populate(menu, _menuRenderer, state, actions);
    }

    private void ShowBalloon(string title, string text, ToolTipIcon icon)
    {
        _tray.BalloonTipTitle = title;
        _tray.BalloonTipText = text.Length > 250 ? text[..250] : text;
        _tray.BalloonTipIcon = icon;
        _tray.ShowBalloonTip(5000);
    }

    // ---------------- Zamykanie ----------------

    protected override void ExitThreadCore()
    {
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
