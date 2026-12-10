using System.IO;
using System.Windows.Forms;
using Dismantle.Config;
using Dismantle.Core;
using Dismantle.Diagnostics;
using Dismantle.Element;
using Dismantle.Input;
using Dismantle.Ipc;
using Dismantle.Localization;
using Dismantle.Text;
using Dismantle.UI.Settings;
using Dismantle.UI.Tour;
using Dismantle.Util;
using Microsoft.Win32;

namespace Dismantle;

/// <summary>Akcje z klawiatury i menu, śledzenie tekstu i elementów, zmiany ustawień.</summary>
internal sealed partial class DismantleApp
{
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
}
