using System.IO;
using Dismantle.Config;
using Dismantle.Core;
using Dismantle.Diagnostics;
using Dismantle.Element;
using Dismantle.Input;
using Dismantle.Localization;
using Dismantle.Rendering;
using Dismantle.Text;
using Dismantle.UI.Settings;
using Dismantle.UI.Tour;
using Dismantle.Util;

namespace Dismantle;

/// <summary>API dla wiersza poleceń: wywoływane w wątku UI przez Cli.CliApp.HandleRemote (komendy `dismantle ...`).</summary>
internal sealed partial class DismantleApp
{
    internal DateTimeOffset StartedAt { get; } = DateTimeOffset.Now;
    internal SynchronizationContext Ui => _ui;
    internal FocusController Controller => _controller;
    internal ConfigStore Store => _store;
    internal DismantleKeyHandler Keys => _keys;
    internal TextTracker? TextTracker => _text;
    internal ElementTracker? ElementTracker => _element;
    internal OverlayRenderer? Renderer => _renderer;
    internal bool SettingsOpen => _settings is not null;
    internal bool TourOpen => _tour is not null;

    /// <summary>Ta sama akcja co z klawiatury (z podpowiedzią na ekranie).</summary>
    internal void Act(DismantleAction action, int profileIndex = -1) => DoAction(action, profileIndex);

    internal void ShowSettings(string? page) => OpenSettings(page);
    internal void ShowTour() => OpenTour();

    /// <summary>Podpowiedź na ekranie - także gdy podpowiedzi są wyłączone w ustawieniach (wywołanie jawne).</summary>
    internal void ShowHint(Feedback feedback) => _osd.ShowMessage(feedback.Title, feedback.Subtitle, feedback.Mode, feedback.Glyph);

    /// <summary>Włącz / wyłącz przyciemnianie (z podpowiedzią, jak klawiszem). Zwraca, czy coś się zmieniło.</summary>
    internal bool SetDimming(bool on)
    {
        if (_controller.Enabled == on) return false;
        DoAction(DismantleAction.Toggle, -1);
        return true;
    }

    /// <summary>Tryb na żywo (jak z menu w zasobniku) - bez zmiany zapisanego profilu.</summary>
    internal void SetMode(FocusMode mode)
    {
        _controller.SetMode(mode);
        UpdateTray();
    }

    /// <summary>Kółko z klawiszem Dismantle: rozmiar, jednostka tekstu, siła przyciemnienia albo poziom elementu.</summary>
    internal Feedback? Wheel(double notches, bool shift)
    {
        if (!shift && _controller.IsElementModeVisible)
        {
            // Element: kółko w górę - większy element (rodzic), w dół - mniejszy.
            return _element?.ChangeLevel(notches);
        }
        if (_controller.AdjustWithWheel(notches, shift) is not { } feedback) return null;
        _store.RequestSave();
        _settings?.RefreshValues();
        return feedback;
    }

    /// <summary>Zerknięcie na <paramref name="ms"/> ms (jak przytrzymanie klawisza Dismantle).</summary>
    internal void Peek(int ms)
    {
        _peekTimer?.Dispose();
        _controller.SetInvertHeld(true);
        _peekTimer = new System.Windows.Forms.Timer { Interval = Math.Max(50, ms) };
        _peekTimer.Tick += (_, _) =>
        {
            _peekTimer?.Stop();
            _controller.SetInvertHeld(false);
        };
        _peekTimer.Start();
    }

    /// <summary>Ustawienia zmienione z CLI: zastosuj w nakładce, zasobniku i oknie ustawień, potem zapisz.</summary>
    internal void ConfigEdited()
    {
        _controller.ApplyConfig(_store.Config);
        OnGeneralSettingsChanged();
        _settings?.ReloadFromStore();
        _store.Save();
    }

    /// <summary>Wczytaj config.json teraz (np. po edycji pliku przez model AI). Zwraca wynik walidacji.</summary>
    internal ConfigValidation ReloadConfig()
    {
        var validation = ConfigValidator.Validate(File.ReadAllText(_store.FilePath));
        if (validation.IsValid) _store.ReloadNow();
        return validation;
    }

    /// <summary>Zakończ za chwilę (żeby odpowiedź na komendę `quit` zdążyła wrócić do CLI).</summary>
    internal void QuitSoon()
    {
        var timer = new System.Windows.Forms.Timer { Interval = 250 };
        timer.Tick += (_, _) =>
        {
            timer.Dispose();
            ExitThread();
        };
        timer.Start();
    }

    /// <summary>Pełny stan do `dismantle state` i raportów awarii.</summary>
    internal object State()
    {
        var process = System.Diagnostics.Process.GetCurrentProcess();
        var cfg = _store.Config;
        var active = _controller.Profile;
        return new
        {
            app = new
            {
                version = BuildInfo.Describe(),
                pid = Environment.ProcessId,
                uptimeSeconds = Math.Round((DateTimeOffset.Now - StartedAt).TotalSeconds),
                settingsFolder = AppPaths.Directory,
                dev = Dev.Describe(),
                log = LogSettings.Describe(),
                language = Loc.Instance.Language,
            },
            profile = new
            {
                number = cfg.Profiles.IndexOf(active) + 1,
                name = active.Name,
                mode = active.Mode,
                unit = active.TextUnit,
                count = cfg.Profiles.Count,
            },
            dimming = _controller.Stats,
            windows = new { settings = SettingsOpen, tour = TourOpen, overlays = _windows.Count },
            render = _renderer?.Stats,
            text = _text?.Stats,
            element = _element?.Stats,
            input = _keys.Stats,
            ipc = _ipc?.Stats,
            process = new
            {
                workingSetMb = Math.Round(process.WorkingSet64 / 1048576.0, 1),
                privateMb = Math.Round(process.PrivateMemorySize64 / 1048576.0, 1),
                managedHeapMb = Math.Round(GC.GetTotalMemory(false) / 1048576.0, 1),
                gcCollections = new[] { GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2) },
                threads = process.Threads.Count,
                handles = process.HandleCount,
                cpuSeconds = Math.Round(process.TotalProcessorTime.TotalSeconds, 2),
            },
        };
    }
}
