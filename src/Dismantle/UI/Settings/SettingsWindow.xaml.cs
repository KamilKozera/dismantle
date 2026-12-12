using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Dismantle.Config;
using Dismantle.Core;
using Dismantle.Diagnostics;
using Dismantle.Input;
using Dismantle.Localization;
using Dismantle.Util;

namespace Dismantle.UI.Settings;

/// <summary>
/// Okno ustawień w stylu Windows 11: nawigacja po lewej, karty ustawień, podgląd profilu na żywo.
/// Każda zmiana od razu trafia do nakładki i zapisuje się sama; „Cofnij zmiany” wraca do stanu z chwili otwarcia.
/// </summary>
public partial class SettingsWindow : Window
{
    private const double CompactNavWidth = 900;   // poniżej: pasek boczny tylko z ikonami
    private const double StackedProfilesWidth = 740; // poniżej: lista profili nad edycją

    private readonly SettingsHost _host;
    private readonly string _snapshot;
    private readonly Dictionary<string, FrameworkElement> _pages;
    private readonly List<TextBlock> _navLabels = new();
    private readonly Dictionary<FocusMode, RadioButton> _modeTiles = new();
    private Profile? _selected;
    private bool _loading;
    private bool _compactNav;
    private bool _stacked;
    private IntPtr _hwnd;

    internal SettingsWindow(SettingsHost host)
    {
        _host = host;
        InitializeComponent();
        _snapshot = Store.TakeSnapshot();

        // Ikona okna ze wszystkimi rozmiarami, a logo w nagłówku i w "O programie" rysowane w pikselach ekranu
        // (od nowa po zmianie skali, np. po przeniesieniu okna na inny monitor).
        Icon = IconFactory.WindowIcon();
        UpdateLogos();
        Loaded += (_, _) => UpdateLogos();
        DpiChanged += (_, _) => UpdateLogos();

        _pages = new()
        {
            ["home"] = HomePage,
            ["profiles"] = ProfilesPage,
            ["shortcuts"] = ShortcutsPage,
            ["general"] = GeneralPage,
            ["about"] = AboutPage,
        };

        BuildNavigation();
        BuildModeTiles();
        WireEvents();
        LoadAll();
        ShowPage("home");

        var version = typeof(SettingsWindow).Assembly.GetName().Version ?? new Version(1, 0, 0);
        VersionText.Text = Loc.T("about.version", $"{version.Major}.{version.Minor}.{version.Build}");
        FolderText.Text = AppPaths.Display(Store.Directory);
        LogCard.Description = AppPaths.Display(AppPaths.LogFile);

        Loc.Instance.LanguageChanged += OnLanguageChanged;
        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            Controller.AddBrightWindow(_hwnd);
        };
        Closed += (_, _) =>
        {
            Loc.Instance.LanguageChanged -= OnLanguageChanged;
            Controller.RemoveBrightWindow(_hwnd);
            Store.Save();
        };
        SizeChanged += (_, _) => UpdateResponsive();
        ProfilesPage.SizeChanged += (_, _) => UpdateResponsive();
    }

    private ConfigStore Store => _host.Store;
    private FocusController Controller => _host.Controller;
    private string KeyName => DismantleKeyHandler.KeyDisplayName(Store.Config.DismantleKey);

    /// <summary>Pokaż stronę: home, profiles, shortcuts, general, about.</summary>
    internal void ShowPage(string page)
    {
        if (!_pages.ContainsKey(page)) page = "home";
        foreach (var (key, element) in _pages)
            element.Visibility = key == page ? Visibility.Visible : Visibility.Collapsed;
        foreach (ListBoxItem item in NavList.Items)
        {
            if ((string)item.Tag == page && !item.IsSelected)
            {
                bool prev = _loading;
                _loading = true;
                item.IsSelected = true;
                _loading = prev;
            }
        }
        UpdateResponsive();
    }

    /// <summary>Konfiguracja została podmieniona (np. edycja config.json) - wczytaj wszystko od nowa.</summary>
    internal void ReloadFromStore() => LoadAll();

    /// <summary>Rozmiar albo profil zmieniony skrótem - odśwież wartości.</summary>
    internal void RefreshValues()
    {
        var active = Controller.Profile;
        if (!ReferenceEquals(active, _selected))
        {
            LoadAll();
            return;
        }
        LoadProfile();
    }

    /// <summary>Włączono / wyłączono przyciemnianie albo zmieniono tryb (np. klawiszem).</summary>
    internal void RefreshState()
    {
        bool on = Controller.Enabled;
        HeroToggle.IsChecked = on;
        ScreenToggle.IsChecked = on;
        HeroIcon.Mode = Controller.Mode;
        var p = Controller.Profile;
        HeroTitle.Text = Loc.T(on ? "home.hero.on" : "home.hero.off");
        HeroText.Text = on
            ? Loc.T("home.hero.on.desc", p.Name, Profile.ModeName(Controller.Mode), KeyName)
            : Loc.T("home.hero.off.desc", KeyName);
        if (!ReferenceEquals(HomeProfileBox.SelectedItem is ComboBoxItem { Tag: Profile sel } ? sel : null, p))
        {
            bool prev = _loading;
            _loading = true;
            SelectComboTag(HomeProfileBox, p);
            _loading = prev;
        }
    }

    private void UpdateLogos()
    {
        double scale = System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleX;
        BrandIcon.Source = IconFactory.ForWpf(26, scale);
        AboutIcon.Source = IconFactory.ForWpf(64, scale);
    }

    private void BuildNavigation()
    {
        (string Key, string Glyph)[] pages =
        [
            ("home", Glyphs.Home),
            ("profiles", Glyphs.Profiles),
            ("shortcuts", Glyphs.Keyboard),
            ("general", Glyphs.Settings),
            ("about", Glyphs.Info),
        ];
        foreach (var (key, glyph) in pages)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new TextBlock { Style = WpfHost.Style("IconText"), Text = glyph, FontSize = 16, Width = 20 });
            var label = WpfHost.Text($"nav.{key}");
            label.Margin = new Thickness(14, 0, 0, 0);
            label.VerticalAlignment = VerticalAlignment.Center;
            label.FontSize = 14;
            _navLabels.Add(label);
            row.Children.Add(label);
            var item = new ListBoxItem { Content = row, Tag = key };
            item.Localized(ToolTipProperty, $"nav.{key}");
            ToolTipService.SetIsEnabled(item, false);
            System.Windows.Automation.AutomationProperties.SetLabeledBy(item, label);
            NavList.Items.Add(item);
        }
    }

    private void LoadAll()
    {
        _loading = true;
        try
        {
            var cfg = Store.Config;
            _selected = cfg.Profiles.FirstOrDefault(p => ReferenceEquals(p, Controller.Profile)) ?? cfg.GetActiveProfile();
            FillCombos();
            RefreshList();
            LoadProfile();
            LoadGeneral();
            BuildShortcuts();
        }
        finally
        {
            _loading = false;
        }
        UpdateButtons();
        RefreshState();
    }

    private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private void OnLanguageChanged()
    {
        // Teksty z {l:T …} zmieniają się same; tu odbuduj to, co jest składane w kodzie.
        bool prev = _loading;
        _loading = true;
        try
        {
            FillCombos();
            LoadGeneral();
            RefreshList();
            if (_selected is not null && !NameBox.IsKeyboardFocused) NameBox.Text = _selected.Name; // domyślne nazwy idą za językiem
            BuildShortcuts();
            SelectComboTag(AxisBox, _selected?.AxisLock ?? AxisLock.None);
            SelectComboTag(MonitorsBox, _selected?.Monitors ?? MonitorPolicy.All);
            SelectComboTag(RulerSpanBox, _selected?.RulerSpan ?? RulerSpan.ActiveWindow);
        }
        finally
        {
            _loading = prev;
        }
        UpdateModeUi();
        RefreshState();
        var version = typeof(SettingsWindow).Assembly.GetName().Version ?? new Version(1, 0, 0);
        VersionText.Text = Loc.T("about.version", $"{version.Major}.{version.Minor}.{version.Build}");
    }

    private void UpdateResponsive()
    {
        bool compactNav = ActualWidth > 0 && ActualWidth < CompactNavWidth;
        if (compactNav != _compactNav)
        {
            _compactNav = compactNav;
            NavColumn.Width = new GridLength(compactNav ? 64 : 256);
            BrandText.Visibility = Show(!compactNav);
            UndoText.Visibility = Show(!compactNav);
            StatusText.Visibility = Show(!compactNav);
            UndoButton.HorizontalContentAlignment = compactNav ? HorizontalAlignment.Center : HorizontalAlignment.Left;
            foreach (var label in _navLabels) label.Visibility = Show(!compactNav);
            foreach (ListBoxItem item in NavList.Items)
            {
                ToolTipService.SetIsEnabled(item, compactNav);
                item.Padding = compactNav ? new Thickness(12, 0, 8, 0) : new Thickness(14, 0, 10, 0);
            }
        }

        double pageWidth = ProfilesPage.ActualWidth > 0 ? ProfilesPage.ActualWidth : ActualWidth - NavColumn.Width.Value;
        bool stacked = pageWidth < StackedProfilesWidth;
        if (stacked == _stacked) return;
        _stacked = stacked;
        if (stacked)
        {
            ListRow.Height = GridLength.Auto;
            EditorRow.Height = new GridLength(1, GridUnitType.Star);
            Grid.SetColumnSpan(ListPanel, 3);
            ListPanel.MaxHeight = 236;
            ListPanel.Margin = new Thickness(0, 0, 16, 12);
            Grid.SetRow(EditorScroller, 2);
            Grid.SetColumn(EditorScroller, 0);
            Grid.SetColumnSpan(EditorScroller, 3);
            ListColumn.Width = new GridLength(0);
            GapColumn.Width = new GridLength(0);
        }
        else
        {
            ListRow.Height = new GridLength(1, GridUnitType.Star);
            EditorRow.Height = new GridLength(0);
            Grid.SetColumnSpan(ListPanel, 1);
            ListPanel.MaxHeight = double.PositiveInfinity;
            ListPanel.Margin = new Thickness(0, 0, 0, 24);
            Grid.SetRow(EditorScroller, 1);
            Grid.SetColumn(EditorScroller, 2);
            Grid.SetColumnSpan(EditorScroller, 1);
            ListColumn.Width = new GridLength(264);
            GapColumn.Width = new GridLength(20);
        }
    }

    private void WireEvents()
    {
        NavList.SelectionChanged += (_, _) =>
        {
            if (_loading || NavList.SelectedItem is not ListBoxItem { Tag: string page }) return;
            ShowPage(page);
        };

        // Start
        HeroToggle.Click += (_, _) => SetDimming(HeroToggle.IsChecked == true);
        ScreenToggle.Click += (_, _) => SetDimming(ScreenToggle.IsChecked == true);
        HomeProfileBox.SelectionChanged += (_, _) =>
        {
            if (_loading || HomeProfileBox.SelectedItem is not ComboBoxItem { Tag: Profile p }) return;
            SelectAndActivate(p);
        };
        HomeEditButton.Click += (_, _) => ShowPage("profiles");
        AllShortcutsButton.Click += (_, _) => ShowPage("shortcuts");
        HomeTourButton.Click += (_, _) => _host.OpenTour();

        WireProfileEvents();

        WireGeneralEvents();

        UndoButton.Click += (_, _) =>
        {
            var cfg = Store.RestoreSnapshot(_snapshot);
            _selected = null;
            _host.ConfigReplaced(cfg);
            LoadAll();
            Status(Loc.T("settings.undone"));
        };
    }

    private void SetDimming(bool on)
    {
        Controller.SetEnabled(on);
        _host.GeneralChanged();
        RefreshState();
    }

    private static void OpenUri(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warn(LogCat.Ui, "Could not open a file, folder or settings page", new { target }, ex);
        }
    }

    private void Status(string text) => StatusText.Text = $"{text} · {DateTime.Now:HH:mm}";

    private static void FillCombo<T>(ComboBox box, params (T Value, string Display)[] items) where T : notnull
    {
        var selected = (box.SelectedItem as ComboBoxItem)?.Tag;
        box.Items.Clear();
        foreach (var (value, display) in items)
            box.Items.Add(new ComboBoxItem { Content = display, Tag = value });
        if (selected is not null) SelectComboTag(box, selected);
    }

    private static void SelectComboTag(ComboBox box, object value)
    {
        foreach (ComboBoxItem item in box.Items)
        {
            if (Equals(item.Tag, value) || ReferenceEquals(item.Tag, value))
            {
                box.SelectedItem = item;
                return;
            }
        }
    }
}
