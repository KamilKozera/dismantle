using System.IO;
using System.Windows.Forms;
using Dismantle.Core;
using Dismantle.Diagnostics;
using Dismantle.Input;
using Dismantle.Localization;
using Dismantle.Rendering;
using Dismantle.UI;
using Dismantle.UI.Settings;
using Dismantle.UI.Tour;
using Dismantle.Util;
using Microsoft.Win32;

namespace Dismantle;

/// <summary>Nakładka: okna na monitorach, renderer i jego błędy, zmiany ekranów i zasilania.</summary>
internal sealed partial class DismantleApp
{
    private void RebuildOverlay()
    {
        _renderer?.Dispose();
        _renderer = null;
        foreach (var w in _windows) w.Dispose();
        _windows.Clear();

        var monitors = Monitors.GetAll();
        if (monitors.Count == 0)
        {
            Log.Warn(LogCat.Render, "No monitors reported by Windows; the overlay is not created until the display configuration changes");
            return;
        }
        Log.Debug(LogCat.Render, "Overlay windows created", new
        {
            monitors = monitors.Select(m => new { bounds = $"{m.Bounds.Left:0},{m.Bounds.Top:0} {m.Bounds.Width:0}x{m.Bounds.Height:0}", dpi = m.Dpi, primary = m.IsPrimary }).ToArray(),
        });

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
        // Utrata urządzenia GPU (aktualizacja sterownika, uśpienie) jest normalna - reszta to błąd w kodzie.
        uint hr = unchecked((uint)ex.HResult);
        bool deviceLost = hr is 0x887A0005 or 0x887A0006 or 0x887A0007 or 0x887A0020;
        if (deviceLost)
            Log.Warn(LogCat.Render, $"GPU device lost; rebuilding the overlay (attempt {_renderFailures})", ex: ex, code: ErrorCodes.GpuDeviceLost.Id);
        else
            Diag.Unexpected(ex, LogCat.Render, $"drawing the overlay; rebuilding it (attempt {_renderFailures})", canThrow: false, code: ErrorCodes.RenderFailed);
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
}
