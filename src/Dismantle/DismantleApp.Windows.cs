using System.IO;
using System.Windows.Forms;
using Dismantle.Core;
using Dismantle.Diagnostics;
using Dismantle.Element;
using Dismantle.Input;
using Dismantle.Localization;
using Dismantle.Text;
using Dismantle.UI;
using Dismantle.UI.Settings;
using Dismantle.UI.Tour;
using Dismantle.Util;

namespace Dismantle;

/// <summary>Okna WPF: ustawienia i samouczek.</summary>
internal sealed partial class DismantleApp
{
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
            Log.Info(LogCat.Ui, "Settings window opened", new { page });
        }
        catch (Exception ex)
        {
            ShowBalloon(Loc.T("error.settings.title"), ex.Message, ToolTipIcon.Error);
            Diag.Unexpected(ex, LogCat.Ui, "opening the settings window", new { page }, code: ErrorCodes.WindowFailed);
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
            Log.Info(LogCat.Ui, "Quick tour opened", new { firstTime });
        }
        catch (Exception ex)
        {
            ShowBalloon(Loc.T("error.settings.title"), ex.Message, ToolTipIcon.Error);
            Diag.Unexpected(ex, LogCat.Ui, "opening the quick tour", code: ErrorCodes.WindowFailed);
        }
    }

    /// <summary>
    /// WPF (okno ustawień, samouczek) w aplikacji WinForms: jeden obiekt Application dla motywu Fluent.
    /// Tworzony dopiero przy pierwszym otwarciu okna - dzięki temu program w zasobniku zajmuje mniej pamięci.
    /// </summary>
    private static void EnsureWpf() => WpfHost.Ensure();
}
