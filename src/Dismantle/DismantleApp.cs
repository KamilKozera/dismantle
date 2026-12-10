using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using Dismantle.Config;
using Dismantle.Core;
using Dismantle.Element;
using Dismantle.Input;
using Dismantle.Rendering;
using Dismantle.Text;
using Dismantle.UI;
using Dismantle.UI.Settings;
using Dismantle.Util;
using Microsoft.Win32;

namespace Dismantle;

/// <summary>Łączy wszystkie części: konfigurację, nakładkę, klawisz Dismantle, zasobnik i okno ustawień.</summary>
internal sealed class DismantleApp : ApplicationContext
{
    private readonly SynchronizationContext _ui;
    private readonly ConfigStore _store;
    private readonly FocusController _controller;
    private readonly DismantleKeyHandler _keys;
    private readonly TextTracker _text;
    private readonly ElementTracker _element;
    private readonly NotifyIcon _tray;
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
    private int _renderFailures;
    private bool _resizing;

    public DismantleApp(bool startEnabled, EventWaitHandle? showSettingsSignal, EventWaitHandle? quitSignal)
    {
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();

        // WPF (okno ustawień) w aplikacji WinForms: jeden obiekt Application dla motywu Fluent.
        if (System.Windows.Application.Current is null)
        {
            _ = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            System.Windows.Application.Current!.ThemeMode = System.Windows.ThemeMode.System;
        }

        _store = new ConfigStore(_ui);
        _store.Load();
        Autostart.MigrateFromOldName();
        _store.Reloaded += OnConfigReloaded;
        _store.ReloadFailed += msg => ShowBalloon("Błąd w config.json", msg + "\nUżywam poprzednich ustawień.", ToolTipIcon.Warning);

        var cfg = _store.Config;
        _controller = new FocusController(cfg);
        if (startEnabled) _controller.SetEnabled(true);

        // Tekst pod myszką: OCR w osobnym wątku, wynik czyta renderer.
        _text = new TextTracker(() => _controller.GetTextRequest(), () => _controller.NotifyTextChanged());
        _controller.SetTextSource(() => _text.Current);

        // Element pod myszką: UI Automation w osobnym wątku.
        _element = new ElementTracker(() => _controller.GetElementRequest(), () => _controller.NotifyTextChanged());
        _controller.SetElementSource(() => _element.Current);

        _controller.Changed += () =>
        {
            _renderer?.Wake();
            _text.Wake();
            _element.Wake();
        };
        if (!_text.OcrAvailable) Log.Write($"OCR niedostępny: {_text.OcrDescription}");

        _osd = new Osd();
        _ = _osd.Handle;

        _tray = new NotifyIcon { Icon = _iconOff, Visible = true, ContextMenuStrip = new ContextMenuStrip() };
        _tray.ContextMenuStrip.Opening += (_, _) => BuildMenu(_tray.ContextMenuStrip);
        _tray.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) DoAction(DismantleAction.Toggle, -1);
        };

        _keys = new DismantleKeyHandler(_ui, cfg.DismantleKey, cfg.HoldDelayMs)
        {
            IsOverlayVisible = () => _controller.EffectiveVisible,
            CanDragResize = () => _controller.CanResize,
            CanNavigateText = () => _controller.IsTextModeVisible || _controller.IsElementModeVisible,
        };
        _keys.Action += DoAction;
        _keys.HoldChanged += held => _controller.SetInvertHeld(held);
        _keys.Wheel += (notches, shift) =>
        {
            if (!shift && _controller.IsElementModeVisible)
            {
                // Element: kółko w górę — większy element (rodzic), w dół — mniejszy.
                var description = _element.ChangeLevel(notches);
                if (description is not null) Osd(description);
                return;
            }
            var text = _controller.AdjustWithWheel(notches, shift);
            if (text is null) return;
            _store.RequestSave();
            _settings?.RefreshValues();
            Osd(text);
        };
        _keys.DragResize += OnDragResize;
        _keys.KeyboardHookFailed += error => ShowBalloon("Dismantle",
            $"Skróty klawiszowe chwilowo nie działają (błąd Windows {error}). Dismantle spróbuje ponownie; ikona w zasobniku działa normalnie.",
            ToolTipIcon.Warning);
        _resizeOsdTimer.Tick += (_, _) => Osd(_controller.SizeText);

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

        RebuildOverlay();
        UpdateTray();

        if (_store.CreatedNew)
        {
            var key = DismantleKeyHandler.KeyDisplayName(cfg.DismantleKey);
            ShowBalloon("Dismantle działa w zasobniku",
                $"{key} — włącz/wyłącz. Przytrzymaj {key} — zerknij.\nUstawienia: prawy klik na ikonie.",
                ToolTipIcon.Info);
            _ui.Post(_ => OpenSettings(), null);
        }
    }

    // ---------------- Akcje ----------------

    private void DoAction(DismantleAction action, int profileIndex)
    {
        switch (action)
        {
            case DismantleAction.Toggle:
            {
                bool on = _controller.Toggle();
                Osd(on ? $"Dismantle: {_controller.Profile.Name}" : "Dismantle wyłączony");
                break;
            }
            case DismantleAction.Profile:
            {
                var p = _controller.SelectProfile(profileIndex);
                if (p is null)
                {
                    Osd($"Brak profilu {profileIndex + 1}");
                    break;
                }
                _store.RequestSave();
                _settings?.RefreshValues();
                Osd($"{profileIndex + 1}. {p.Name}");
                break;
            }
            case DismantleAction.NextMode:
            {
                var m = _controller.NextMode();
                Osd(m == FocusMode.Text
                    ? $"Tryb: {Profile.ModeName(m)} ({Profile.UnitName(_controller.Profile.TextUnit).ToLowerInvariant()})"
                    : $"Tryb: {Profile.ModeName(m)}");
                if (m == FocusMode.Text && !_text.OcrAvailable)
                    ShowBalloon("Brak rozpoznawania tekstu", "W Windows nie ma zainstalowanego języka OCR. Dodaj język w Ustawienia → Czas i język → Język.", ToolTipIcon.Warning);
                break;
            }
            case DismantleAction.NextText:
            case DismantleAction.PreviousText:
            {
                int dir = action == DismantleAction.NextText ? +1 : -1;
                if (_controller.Mode == FocusMode.Element) _element.Navigate(dir);
                else _text.Navigate(dir);
                break;
            }
            case DismantleAction.ToggleAxisLock:
            {
                var a = _controller.ToggleAxisLock();
                Osd(a == AxisLock.None ? "Blokada osi: wyłączona" : "Blokada osi: tylko w pionie");
                break;
            }
            case DismantleAction.ToggleFreeze:
            {
                bool f = _controller.ToggleFrozen();
                Osd(f ? "Przypięte w miejscu" : "Odpięte — podąża za myszką");
                break;
            }
        }
        UpdateTray();
    }

    private void OnDragResize(bool start)
    {
        if (start)
        {
            _resizing = _controller.BeginResize();
            if (_resizing)
            {
                Osd(_controller.SizeText);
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
        Osd(_controller.SizeText);
    }

    private void Osd(string text)
    {
        if (_store.Config.ShowOsd) _osd.ShowMessage(text);
    }

    private void OnConfigReloaded(AppConfig cfg)
    {
        ApplyConfig(cfg);
        _settings?.ReloadFromStore();
        Osd("Wczytano nowe ustawienia");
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
        _keys.Configure(cfg.DismantleKey, cfg.HoldDelayMs);
        UpdateTray();
    }

    // ---------------- Okno ustawień ----------------

    private void OpenSettings()
    {
        if (_settings is not null)
        {
            if (_settings.WindowState == System.Windows.WindowState.Minimized)
                _settings.WindowState = System.Windows.WindowState.Normal;
            _settings.Activate();
            return;
        }

        try
        {
            var window = new SettingsWindow(_store, _controller, OnGeneralSettingsChanged, ApplyConfig, _text.OcrDescription);
            System.Windows.Forms.Integration.ElementHost.EnableModelessKeyboardInterop(window);
            window.Closed += (_, _) =>
            {
                _settings = null;
                UpdateTray();
            };
            _settings = window;
            window.Show();
            window.Activate();
        }
        catch (Exception ex)
        {
            Log.Write($"Nie udało się otworzyć ustawień: {ex}");
            ShowBalloon("Nie udało się otworzyć ustawień", ex.Message, ToolTipIcon.Error);
        }
    }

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
        Log.Write($"Błąd renderowania: {ex}");
        if (_renderFailures > 5)
        {
            ShowBalloon("Dismantle: problem z grafiką", ex.Message, ToolTipIcon.Error);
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
        var text = $"Dismantle — {(on ? "włączony" : "wyłączony")}\n{_controller.Profile.Name} · {Profile.ModeName(_controller.Mode)}";
        _tray.Text = text.Length > 127 ? text[..127] : text;
    }

    private void BuildMenu(ContextMenuStrip menu)
    {
        menu.Items.Clear();
        var cfg = _store.Config;
        var key = DismantleKeyHandler.KeyDisplayName(cfg.DismantleKey);

        var settings = new ToolStripMenuItem("Ustawienia…");
        settings.Font = new Font(settings.Font, FontStyle.Bold);
        settings.Click += (_, _) => OpenSettings();
        menu.Items.Add(settings);
        menu.Items.Add(new ToolStripSeparator());

        var enabled = new ToolStripMenuItem("Przyciemnianie włączone") { Checked = _controller.Enabled, ShortcutKeyDisplayString = key };
        enabled.Click += (_, _) => DoAction(DismantleAction.Toggle, -1);
        menu.Items.Add(enabled);

        var profiles = new ToolStripMenuItem("Profil");
        for (int i = 0; i < cfg.Profiles.Count; i++)
        {
            int index = i;
            var p = cfg.Profiles[i];
            var item = new ToolStripMenuItem($"{i + 1}. {p.Name}")
            {
                Checked = ReferenceEquals(p, _controller.Profile),
                ShortcutKeyDisplayString = i < 9 ? $"{key}+{i + 1}" : null,
            };
            item.Click += (_, _) => DoAction(DismantleAction.Profile, index);
            profiles.DropDownItems.Add(item);
        }
        menu.Items.Add(profiles);

        var modes = new ToolStripMenuItem("Tryb") { ShortcutKeyDisplayString = $"{key}+M" };
        foreach (var mode in Enum.GetValues<FocusMode>())
        {
            var item = new ToolStripMenuItem(Profile.ModeName(mode)) { Checked = _controller.Mode == mode };
            item.Click += (_, _) =>
            {
                _controller.SetMode(mode);
                _controller.SetEnabled(true);
                UpdateTray();
            };
            modes.DropDownItems.Add(item);
        }
        menu.Items.Add(modes);

        var opacity = new ToolStripMenuItem("Przyciemnienie");
        foreach (var value in new[] { 0.4, 0.55, 0.7, 0.8, 0.9 })
        {
            var item = new ToolStripMenuItem($"{value * 100:0}%") { Checked = Math.Abs(_controller.Profile.DimOpacity - value) < 0.026 };
            item.Click += (_, _) =>
            {
                _controller.SetDimOpacity(value);
                _store.RequestSave();
                _settings?.RefreshValues();
            };
            opacity.DropDownItems.Add(item);
        }
        menu.Items.Add(opacity);

        var axis = new ToolStripMenuItem("Blokada osi (tylko w pionie)") { Checked = _controller.AxisLock != AxisLock.None, ShortcutKeyDisplayString = $"{key}+B" };
        axis.Click += (_, _) => DoAction(DismantleAction.ToggleAxisLock, -1);
        menu.Items.Add(axis);

        var freeze = new ToolStripMenuItem("Przypnij fragment w miejscu") { Checked = _controller.Frozen, Enabled = _controller.EffectiveVisible, ShortcutKeyDisplayString = $"{key}+P" };
        freeze.Click += (_, _) => DoAction(DismantleAction.ToggleFreeze, -1);
        menu.Items.Add(freeze);

        menu.Items.Add(new ToolStripSeparator());

        var exit = new ToolStripMenuItem("Zakończ");
        exit.Click += (_, _) => ExitThread();
        menu.Items.Add(exit);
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
        _settings?.Close();
        _showSettingsWait?.Unregister(null);
        _quitWait?.Unregister(null);
        SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        _keys.Dispose();
        _text.Dispose();
        _element.Dispose();
        _renderer?.Dispose();
        _renderer = null;
        foreach (var w in _windows) w.Dispose();
        _windows.Clear();
        _store.Dispose();
        _tray.Visible = false;
        _tray.Dispose();
        _osd.Dispose();
        _rebuildTimer.Dispose();
        _resizeOsdTimer.Dispose();
        base.ExitThreadCore();
    }
}
