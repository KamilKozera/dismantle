using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Dismantle.Config;
using Dismantle.Diagnostics;
using Dismantle.Input;
using Dismantle.Localization;
using Dismantle.Text;
using Dismantle.Util;

namespace Dismantle.UI.Settings;

/// <summary>Okno ustawień: strony "Klawiatura i mysz" i "Ogólne".</summary>
public partial class SettingsWindow
{
    /// <summary>Listy rozwijane z tekstami w bieżącym języku (zachowują zaznaczenie).</summary>
    private void FillCombos()
    {
        bool prev = _loading;
        _loading = true;
        try
        {
            FillCombo(RulerSpanBox,
                (RulerSpan.ActiveWindow, Loc.T("rulerSpan.ActiveWindow")),
                (RulerSpan.WindowUnderCursor, Loc.T("rulerSpan.WindowUnderCursor")),
                (RulerSpan.Monitor, Loc.T("rulerSpan.Monitor")));
            FillCombo(AxisBox,
                (AxisLock.None, Loc.T("axis.None")),
                (AxisLock.Vertical, Loc.T("axis.Vertical")),
                (AxisLock.Horizontal, Loc.T("axis.Horizontal")));
            FillCombo(MonitorsBox,
                (MonitorPolicy.All, Loc.T("monitors.All")),
                (MonitorPolicy.CursorMonitor, Loc.T("monitors.CursorMonitor")));
            FillCombo(KeyBox, DismantleKeyHandler.SupportedKeys.Select(k => (k.Value, k.Display)).ToArray());

            FillCombo(LanguageBox, Loc.Choices().ToArray());

            var installed = OcrService.InstalledLanguages();
            var autoTag = OcrService.ResolveLanguageTag(null, Loc.Instance.Language);
            var autoName = installed.FirstOrDefault(l => l.Tag == autoTag).Name ?? autoTag ?? "-";
            FillCombo(OcrBox, new[] { ("auto", Loc.T("general.ocr.auto", autoName)) }
                .Concat(installed.Select(l => (l.Tag, l.Name))).ToArray());
            OcrBox.IsEnabled = installed.Count > 0;
            OcrCard.Description = installed.Count == 0
                ? Loc.T("general.ocr.none")
                : Loc.T("general.ocr.installed", string.Join(", ", installed.Select(l => l.Name)));
        }
        finally
        {
            _loading = prev;
        }
    }

    private void BuildShortcuts()
    {
        ShortcutsPanel.Children.Clear();
        var key = KeyName;
        var groups = new (string Title, ShortcutRow[] Rows)[]
        {
            (Loc.T("shortcuts.group.basics"), [Shortcuts.Toggle(key), Shortcuts.Peek(key), Shortcuts.Profile(key)]),
            (Loc.T("shortcuts.group.active"), [Shortcuts.Mode(key), Shortcuts.Next(key), Shortcuts.Axis(key), Shortcuts.Pin(key)]),
            (Loc.T("shortcuts.group.mouse"), [Shortcuts.Wheel(key), Shortcuts.ShiftWheel(key), Shortcuts.Drag(key)]),
        };

        foreach (var (title, rows) in groups)
        {
            ShortcutsPanel.Children.Add(new TextBlock { Style = WpfHost.Style("SectionTitleText"), Text = title });
            foreach (var row in rows) ShortcutsPanel.Children.Add(Shortcuts.Card(row));
        }
        ShortcutsNote.Text = Loc.T("shortcuts.note", key);
    }

    private void LoadGeneral()
    {
        var cfg = Store.Config;
        int vk = DismantleKeyHandler.ParseKey(cfg.DismantleKey);
        foreach (ComboBoxItem item in KeyBox.Items)
        {
            if (DismantleKeyHandler.ParseKey((string)item.Tag) == vk)
            {
                KeyBox.SelectedItem = item;
                break;
            }
        }
        SelectComboTag(LanguageBox, Loc.Languages.Any(l => l.Code == cfg.Language) ? cfg.Language : "auto");
        SelectComboTag(OcrBox, OcrBox.Items.Cast<ComboBoxItem>().Any(i => Equals(i.Tag, cfg.OcrLanguage)) ? cfg.OcrLanguage : "auto");
        HoldRow.SetSilently(cfg.HoldDelayMs);
        FadeRow.SetSilently(cfg.FadeMs);
        StartEnabledCheck.IsChecked = cfg.StartEnabled;
        OsdCheck.IsChecked = cfg.ShowOsd;
        AutostartCheck.IsChecked = Autostart.TryIsEnabled();
    }

    private void EditGeneral(Action<AppConfig> change)
    {
        if (_loading) return;
        Controller.Edit(change);
        Store.RequestSave();
        _host.GeneralChanged();
        Status(Loc.T("settings.saved"));
    }

    private void ResetToDefaults()
    {
        var answer = MessageBox.Show(this, Loc.T("general.reset.confirm"), "Dismantle", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;
        var old = Store.Config;
        var cfg = AppConfig.CreateDefault();
        cfg.Language = old.Language;
        cfg.OcrLanguage = old.OcrLanguage;
        cfg.TourCompleted = old.TourCompleted;
        cfg = Store.Replace(cfg);
        _selected = null;
        _host.ConfigReplaced(cfg);
        LoadAll();
        Status(Loc.T("general.reset.done"));
    }

    private void OpenConfigFile()
    {
        Store.Save();
        try
        {
            Process.Start(new ProcessStartInfo(Store.FilePath) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Info(LogCat.Ui, "No program is associated with .json files; opening config.json in Notepad", new { reason = ex.Message });
            Process.Start(new ProcessStartInfo("notepad.exe", $"\"{Store.FilePath}\"") { UseShellExecute = true });
        }
    }

    private void WireGeneralEvents()
    {
        // Skróty
        KeyBox.SelectionChanged += (_, _) =>
        {
            if (_loading || KeyBox.SelectedItem is not ComboBoxItem { Tag: string key }) return;
            EditGeneral(cfg => cfg.DismantleKey = key);
            BuildShortcuts();
            RefreshList();
            UpdateModeUi();
            RefreshState();
        };
        HoldRow.ValueCommitted += (_, v) => EditGeneral(cfg => cfg.HoldDelayMs = (int)v);

        // Ogólne
        LanguageBox.SelectionChanged += (_, _) =>
        {
            if (_loading || LanguageBox.SelectedItem is not ComboBoxItem { Tag: string code }) return;
            EditGeneral(cfg =>
            {
                cfg.Language = code;
                cfg.TranslateDefaultProfileNames();
            });
        };
        OcrBox.SelectionChanged += (_, _) =>
        {
            if (_loading || OcrBox.SelectedItem is not ComboBoxItem { Tag: string tag }) return;
            EditGeneral(cfg => cfg.OcrLanguage = tag);
        };
        OcrAddButton.Click += (_, _) => OpenUri("ms-settings:regionlanguage");
        FadeRow.ValueCommitted += (_, v) => EditGeneral(cfg => cfg.FadeMs = (int)v);
        StartEnabledCheck.Click += (_, _) => EditGeneral(cfg => cfg.StartEnabled = StartEnabledCheck.IsChecked == true);
        OsdCheck.Click += (_, _) => EditGeneral(cfg => cfg.ShowOsd = OsdCheck.IsChecked == true);
        AutostartCheck.Click += (_, _) =>
        {
            try
            {
                Autostart.Set(AutostartCheck.IsChecked == true);
                Status(Loc.T(AutostartCheck.IsChecked == true ? "general.autostart.on" : "general.autostart.off"));
            }
            catch (Exception ex)
            {
                Log.Warn(LogCat.App, "Could not change the autostart entry", new { enable = AutostartCheck.IsChecked == true }, ex, ErrorCodes.AutostartFailed.Id);
                MessageBox.Show(this, ex.Message, Loc.T("general.autostart.error"), MessageBoxButton.OK, MessageBoxImage.Warning);
                AutostartCheck.IsChecked = !AutostartCheck.IsChecked;
            }
        };
        OpenFolderButton.Click += (_, _) => OpenUri(Store.Directory);
        EditConfigButton.Click += (_, _) => OpenConfigFile();
        ResetButton.Click += (_, _) => ResetToDefaults();
        OpenLogButton.Click += (_, _) =>
        {
            if (File.Exists(AppPaths.LogFile)) OpenUri(AppPaths.LogFile);
            else OpenUri(Store.Directory);
        };
    }
}
