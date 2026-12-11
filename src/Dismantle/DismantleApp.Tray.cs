using System.Windows.Forms;
using Dismantle.Config;
using Dismantle.Input;
using Dismantle.Localization;
using Dismantle.UI;

namespace Dismantle;

/// <summary>Ikona w zasobniku: wygląd, menu i dymki.</summary>
internal sealed partial class DismantleApp
{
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
            SetDimColor: color =>
            {
                // Ciemny kolor zostaje (np. granat), gdy wybierasz "czarne"; zmienia się tylko przy zmianie jasności.
                if (ColorUtil.IsLight(_controller.Profile.DimColor) == ColorUtil.IsLight(color)) return;
                _controller.SetDimColor(color);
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
}
