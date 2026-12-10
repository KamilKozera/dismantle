using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Dismantle.Config;
using Dismantle.Core;
using Dismantle.Input;
using Dismantle.Localization;
using Dismantle.Text;
using Dismantle.UI.Controls;
using Dismantle.Util;
using Dismantle.Diagnostics;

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

        using (var icon = IconFactory.Create(true, 64))
        {
            var source = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            Icon = source;
            BrandIcon.Source = source;
            AboutIcon.Source = source;
        }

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

    // ---------------- Z zewnątrz ----------------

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

    // ---------------- Budowanie widoku ----------------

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

    /// <summary>Wybór trybu: pięć kompaktowych przycisków (ikona i nazwa); opis wybranego trybu jest pod spodem.</summary>
    private void BuildModeTiles()
    {
        foreach (var mode in new[] { FocusMode.Spotlight, FocusMode.Ruler, FocusMode.Text, FocusMode.Element, FocusMode.ActiveWindow })
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var icon = new ModeIcon { Mode = mode, Width = 18, Height = 18, Margin = new Thickness(0, 0, 8, 0) };
            icon.SetResourceReference(ModeIcon.ForegroundProperty, "AccentTextFillColorPrimaryBrush");
            row.Children.Add(icon);
            var name = WpfHost.Text($"mode.{mode}");
            name.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(name);

            var tile = new RadioButton
            {
                Style = WpfHost.Style("ModeTileStyle"),
                Content = row,
                Tag = mode,
                Width = double.NaN,
                Margin = new Thickness(0, 0, 6, 6),
                Padding = new Thickness(0),
            };
            tile.Localized(ToolTipProperty, $"mode.{mode}.short");
            System.Windows.Automation.AutomationProperties.SetLabeledBy(tile, name);
            tile.Checked += (_, _) =>
            {
                if (_loading) return;
                EditProfile(p => p.Mode = mode);
                UpdateModeUi();
                RefreshList();
                _host.GeneralChanged();
            };
            _modeTiles[mode] = tile;
            ModeTiles.Children.Add(tile);
        }
    }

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

            var system = Loc.Languages.FirstOrDefault(l => l.Code == Loc.Resolve("auto")).NativeName ?? "English";
            FillCombo(LanguageBox, new[] { ("auto", Loc.T("general.language.auto", system)) }
                .Concat(Loc.Languages.Select(l => (l.Code, l.NativeName))).ToArray());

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
        var groups = new (string Title, (string Title, string? Desc, string[] Keys)[] Rows)[]
        {
            (Loc.T("shortcuts.group.basics"),
            [
                (Loc.T("shortcut.toggle"), Loc.T("shortcut.toggle.desc"), [key]),
                (Loc.T("shortcut.peek"), Loc.T("shortcut.peek.desc"), [key, "~" + Loc.T("key.hold")]),
                (Loc.T("shortcut.profile"), Loc.T("shortcut.profile.desc"), [key, "1…9"]),
            ]),
            (Loc.T("shortcuts.group.active"),
            [
                (Loc.T("shortcut.mode"), Loc.T("shortcut.mode.desc"), [key, "M"]),
                (Loc.T("shortcut.next"), Loc.T("shortcut.next.desc"), [key, "↓", "/", "↑"]),
                (Loc.T("shortcut.axis"), Loc.T("shortcut.axis.desc"), [key, "B"]),
                (Loc.T("shortcut.pin"), Loc.T("shortcut.pin.desc"), [key, "P"]),
            ]),
            (Loc.T("shortcuts.group.mouse"),
            [
                (Loc.T("shortcut.wheel"), Loc.T("shortcut.wheel.desc"), [key, "@wheel"]),
                (Loc.T("shortcut.shiftWheel"), Loc.T("shortcut.shiftWheel.desc"), [key, "Shift", "@wheel"]),
                (Loc.T("shortcut.drag"), Loc.T("shortcut.drag.desc"), [key, "@drag"]),
            ]),
        };

        foreach (var (title, rows) in groups)
        {
            ShortcutsPanel.Children.Add(new TextBlock { Style = WpfHost.Style("SectionTitleText"), Text = title });
            for (int i = 0; i < rows.Length; i++)
            {
                var card = ShortcutCard(rows[i].Title, rows[i].Desc, rows[i].Keys);
                ShortcutsPanel.Children.Add(card);
            }
        }
        ShortcutsNote.Text = Loc.T("shortcuts.note", key);
    }

    private static SettingsCard ShortcutCard(string title, string? description, string[] keys) => new()
    {
        Header = title,
        Description = description,
        Action = KeyVisual.Combo(keys),
        Margin = new Thickness(0, 0, 0, 4),
        MinHeight = 56,
        CompactWidth = 560,
    };

    // ---------------- Wczytywanie ----------------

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

    private void RefreshList()
    {
        var cfg = Store.Config;
        bool prev = _loading;
        _loading = true;
        try
        {
            ProfileList.Items.Clear();
            HomeProfileBox.Items.Clear();
            var key = KeyName;
            for (int i = 0; i < cfg.Profiles.Count; i++)
            {
                var p = cfg.Profiles[i];
                ProfileList.Items.Add(new ListBoxItem { Content = ProfileRow(p, i, key), Tag = p });
                HomeProfileBox.Items.Add(new ComboBoxItem { Content = p.Name, Tag = p });
            }
            if (_selected is not null) ProfileList.SelectedIndex = cfg.Profiles.IndexOf(_selected);
            SelectComboTag(HomeProfileBox, Controller.Profile);
        }
        finally
        {
            _loading = prev;
        }
        ProfilesSubtitle.Text = Loc.T("profiles.subtitle", KeyName);
    }

    private static FrameworkElement ProfileRow(Profile p, int index, string key)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = new ModeIcon { Mode = p.Mode, Width = 20, Height = 20, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(ModeIcon.ForegroundProperty, "AccentTextFillColorPrimaryBrush");
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(new TextBlock { Text = p.Name, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis });
        // Druga linia (tryb) tylko wtedy, gdy mówi coś więcej niż nazwa ("Spotlight / Spotlight" to powtórka).
        if (!string.Equals(p.DisplayDescription.Trim(), p.Name.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            var desc = new TextBlock { Text = p.DisplayDescription, Style = WpfHost.Style("SecondaryText"), TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
            texts.Children.Add(desc);
        }
        Grid.SetColumn(texts, 1);
        grid.Children.Add(icon);
        grid.Children.Add(texts);

        if (index < 9)
        {
            var number = KeyVisual.Key((index + 1).ToString());
            number.Margin = new Thickness(8, 0, 0, 0);
            number.VerticalAlignment = VerticalAlignment.Center;
            number.ToolTip = $"{key} + {index + 1}";
            Grid.SetColumn(number, 2);
            grid.Children.Add(number);
        }
        return grid;
    }

    private void LoadProfile()
    {
        var p = _selected;
        if (p is null) return;
        bool prev = _loading;
        _loading = true;
        try
        {
            if (!NameBox.IsKeyboardFocused) NameBox.Text = p.Name;
            foreach (var (mode, tile) in _modeTiles) tile.IsChecked = mode == p.Mode;
            UnitLine.IsChecked = p.TextUnit == TextUnit.Line;
            UnitSentence.IsChecked = p.TextUnit == TextUnit.Sentence;
            UnitParagraph.IsChecked = p.TextUnit == TextUnit.Paragraph;
            WidthRow.SetSilently(p.Width);
            HeightRow.SetSilently(p.Height);
            OffsetXRow.SetSilently(p.OffsetX);
            OffsetYRow.SetSilently(p.OffsetY);
            OpacityRow.SetSilently(Math.Round(p.DimOpacity * 100));
            DimColorRow.SetSilently(p.DimColor);
            RadiusRow.SetSilently(p.CornerRadius);
            FeatherRow.SetSilently(p.Feather);
            BorderWidthRow.SetSilently(p.BorderWidth);
            GlowRow.SetSilently(p.Glow);
            BorderOpacityRow.SetSilently(Math.Round(p.BorderOpacity * 100));
            BorderColorRow.SetSilently(p.BorderColor);
            SmoothingRow.SetSilently(Math.Round(p.Smoothing * 1000));
            DeadZoneRow.SetSilently(p.DeadZone);
            TextPaddingRow.SetSilently(p.TextPadding);
            SelectComboTag(AxisBox, p.AxisLock);
            SelectComboTag(MonitorsBox, p.Monitors);
            SelectComboTag(RulerSpanBox, p.RulerSpan);
            Preview.Profile = p;
        }
        finally
        {
            _loading = prev;
        }
        UpdateModeUi();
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
        try { AutostartCheck.IsChecked = Autostart.IsEnabled; }
        catch (Exception ex)
        {
            Log.Warn(LogCat.App, "Could not read the autostart entry from the registry", ex: ex, code: ErrorCodes.AutostartFailed.Id);
            AutostartCheck.IsChecked = false;
        }
    }

    private void UpdateModeUi()
    {
        var mode = _selected?.Mode ?? FocusMode.Spotlight;
        bool pointer = mode is FocusMode.Text or FocusMode.Element;
        bool follows = mode is FocusMode.Spotlight or FocusMode.Ruler;

        ModeDescription.Text = Loc.T($"mode.{mode}.long", KeyName);

        // Najważniejsze: jednostka tekstu, rozmiar (prostokąt, linijka) i siła przyciemnienia.
        UnitPanel.Visibility = UnitDivider.Visibility = Show(mode == FocusMode.Text);
        MoveSizeRows(follows ? EssentialsPanel : pointer ? FallbackSizeHost : null);
        WidthRow.Visibility = HeightDivider.Visibility = Show(mode != FocusMode.Ruler);
        SizeDivider.Visibility = Show(follows);

        // Więcej: reszta, zależnie od trybu.
        TextPaddingRow.Visibility = PaddingDivider.Visibility = FallbackSizeHost.Visibility = Show(pointer);
        OffsetXRow.Visibility = OffsetXDivider.Visibility = Show(mode == FocusMode.Spotlight);
        OffsetYRow.Visibility = OffsetYDivider.Visibility = Show(follows);
        RulerSpanPanel.Visibility = RulerSpanDivider.Visibility = Show(mode == FocusMode.Ruler);
        DeadZoneRow.Visibility = DeadZoneDivider.Visibility = Show(mode != FocusMode.ActiveWindow);
        AxisPanel.Visibility = AxisDivider.Visibility = Show(follows);
    }

    /// <summary>
    /// Szerokość i wysokość: w trybie prostokąta i linijki to podstawowe ustawienia, w trybach tekstu i elementu tylko
    /// zapas (gdy pod myszką nic nie ma), więc trafiają do sekcji "Więcej". W trybie aktywnego okna ich nie ma.
    /// </summary>
    private void MoveSizeRows(Panel? target)
    {
        if (SizeRows.Parent is Panel current && !ReferenceEquals(current, target))
            current.Children.Remove(SizeRows);
        if (target is not null && SizeRows.Parent is null)
        {
            if (ReferenceEquals(target, EssentialsPanel)) target.Children.Insert(target.Children.IndexOf(OpacityRow), SizeRows);
            else target.Children.Add(SizeRows);
        }
        SizeRows.Visibility = Show(target is not null);
    }

    private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private void UpdateButtons()
    {
        var cfg = Store.Config;
        int idx = _selected is null ? -1 : cfg.Profiles.IndexOf(_selected);
        DeleteButton.IsEnabled = cfg.Profiles.Count > 1 && idx >= 0;
        UpButton.IsEnabled = idx > 0;
        DownButton.IsEnabled = idx >= 0 && idx < cfg.Profiles.Count - 1;
        DuplicateButton.IsEnabled = idx >= 0;
    }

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

    // ---------------- Układ zależny od szerokości okna ----------------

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

    // ---------------- Zdarzenia ----------------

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

        // Profile
        ProfileList.SelectionChanged += (_, _) =>
        {
            if (_loading || ProfileList.SelectedItem is not ListBoxItem { Tag: Profile p }) return;
            SelectAndActivate(p, refreshList: false);
        };
        NameBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) RenameSelected(); };
        NameBox.LostKeyboardFocus += (_, _) => RenameSelected();

        UnitLine.Checked += (_, _) => SetUnit(TextUnit.Line);
        UnitSentence.Checked += (_, _) => SetUnit(TextUnit.Sentence);
        UnitParagraph.Checked += (_, _) => SetUnit(TextUnit.Paragraph);

        WidthRow.ValueCommitted += (_, v) => EditProfile(p => p.Width = v);
        HeightRow.ValueCommitted += (_, v) => EditProfile(p => p.Height = v);
        OffsetXRow.ValueCommitted += (_, v) => EditProfile(p => p.OffsetX = v);
        OffsetYRow.ValueCommitted += (_, v) => EditProfile(p => p.OffsetY = v);
        OpacityRow.ValueCommitted += (_, v) => EditProfile(p => p.DimOpacity = v / 100.0);
        DimColorRow.ValueCommitted += (_, v) => EditProfile(p => p.DimColor = v);
        RadiusRow.ValueCommitted += (_, v) => EditProfile(p => p.CornerRadius = v);
        FeatherRow.ValueCommitted += (_, v) => EditProfile(p => p.Feather = v);
        BorderWidthRow.ValueCommitted += (_, v) => EditProfile(p =>
        {
            p.BorderWidth = v;
            if (v > 0 && p.BorderOpacity <= 0) p.BorderOpacity = 0.9;
        });
        GlowRow.ValueCommitted += (_, v) => EditProfile(p =>
        {
            p.Glow = v;
            if (v > 0 && p.BorderOpacity <= 0) p.BorderOpacity = 0.9;
        });
        BorderOpacityRow.ValueCommitted += (_, v) => EditProfile(p => p.BorderOpacity = v / 100.0);
        BorderColorRow.ValueCommitted += (_, v) => EditProfile(p => p.BorderColor = v);
        SmoothingRow.ValueCommitted += (_, v) => EditProfile(p => p.Smoothing = v / 1000.0);
        DeadZoneRow.ValueCommitted += (_, v) => EditProfile(p => p.DeadZone = v);
        TextPaddingRow.ValueCommitted += (_, v) => EditProfile(p => p.TextPadding = v);
        AxisBox.SelectionChanged += (_, _) =>
        {
            if (AxisBox.SelectedItem is ComboBoxItem { Tag: AxisLock a }) EditProfile(p => p.AxisLock = a);
        };
        MonitorsBox.SelectionChanged += (_, _) =>
        {
            if (MonitorsBox.SelectedItem is ComboBoxItem { Tag: MonitorPolicy m }) EditProfile(p => p.Monitors = m);
        };
        RulerSpanBox.SelectionChanged += (_, _) =>
        {
            if (RulerSpanBox.SelectedItem is ComboBoxItem { Tag: RulerSpan r }) EditProfile(p => p.RulerSpan = r);
        };

        AddButton.Click += (_, _) => AddProfile(new Profile { Name = UniqueName(Loc.T("profiles.newName")) });
        DuplicateButton.Click += (_, _) =>
        {
            if (_selected is null) return;
            var copy = _selected.Clone();
            copy.Name = UniqueName(Loc.T("profiles.copyName", _selected.Name));
            AddProfile(copy, Store.Config.Profiles.IndexOf(_selected) + 1);
        };
        DeleteButton.Click += (_, _) => DeleteSelected();
        UpButton.Click += (_, _) => MoveSelected(-1);
        DownButton.Click += (_, _) => MoveSelected(+1);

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
            EditGeneral(cfg => cfg.Language = code);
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

    private void SetUnit(TextUnit unit)
    {
        if (_loading) return;
        EditProfile(p => p.TextUnit = unit);
        RefreshList();
    }

    // ---------------- Edycja ----------------

    private void EditProfile(Action<Profile> change)
    {
        if (_loading || _selected is null) return;
        var p = _selected;
        Controller.Edit(_ => change(p));
        Store.RequestSave();
        Preview.Refresh();
        Status(Loc.T("settings.saved"));
    }

    private void EditGeneral(Action<AppConfig> change)
    {
        if (_loading) return;
        Controller.Edit(change);
        Store.RequestSave();
        _host.GeneralChanged();
        Status(Loc.T("settings.saved"));
    }

    private void RenameSelected()
    {
        if (_loading || _selected is null) return;
        var p = _selected;
        var name = NameBox.Text.Trim();
        if (name.Length == 0 || name == p.Name)
        {
            NameBox.Text = p.Name;
            return;
        }
        name = UniqueName(name, except: p);
        Controller.Edit(cfg =>
        {
            bool active = cfg.ActiveProfile == p.Name;
            p.Name = name;
            if (active) cfg.ActiveProfile = name;
        });
        Store.RequestSave();
        NameBox.Text = name;
        RefreshList();
        _host.GeneralChanged();
        Status(Loc.T("settings.saved"));
    }

    private void AddProfile(Profile profile, int index = -1)
    {
        Controller.Edit(cfg =>
        {
            if (index < 0 || index > cfg.Profiles.Count) cfg.Profiles.Add(profile);
            else cfg.Profiles.Insert(index, profile);
        });
        SelectAndActivate(profile);
        ShowPage("profiles");
        NameBox.Focus();
        NameBox.SelectAll();
    }

    private void DeleteSelected()
    {
        var cfg = Store.Config;
        if (_selected is null || cfg.Profiles.Count <= 1) return;
        var answer = MessageBox.Show(this, Loc.T("profiles.delete.confirm", _selected.Name), "Dismantle", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        var p = _selected;
        int idx = cfg.Profiles.IndexOf(p);
        Controller.Edit(c => c.Profiles.Remove(p));
        SelectAndActivate(cfg.Profiles[Math.Clamp(idx - 1, 0, cfg.Profiles.Count - 1)]);
        Status(Loc.T("profiles.deleted", p.Name));
    }

    private void MoveSelected(int delta)
    {
        if (_selected is null) return;
        var p = _selected;
        Controller.Edit(cfg =>
        {
            int i = cfg.Profiles.IndexOf(p);
            int j = i + delta;
            if (i < 0 || j < 0 || j >= cfg.Profiles.Count) return;
            cfg.Profiles.RemoveAt(i);
            cfg.Profiles.Insert(j, p);
        });
        Store.RequestSave();
        RefreshList();
        UpdateButtons();
        _host.GeneralChanged();
    }

    private void SelectAndActivate(Profile p, bool refreshList = true)
    {
        _selected = p;
        Controller.SelectProfile(p, enable: false);
        Store.RequestSave();
        if (refreshList) RefreshList();
        else
        {
            bool prev = _loading;
            _loading = true;
            SelectComboTag(HomeProfileBox, p);
            _loading = prev;
        }
        LoadProfile();
        UpdateButtons();
        _host.GeneralChanged();
        RefreshState();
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

    private string UniqueName(string baseName, Profile? except = null)
    {
        var names = new HashSet<string>(Store.Config.Profiles.Where(p => !ReferenceEquals(p, except)).Select(p => p.Name), StringComparer.OrdinalIgnoreCase);
        if (!names.Contains(baseName)) return baseName;
        for (int n = 2; ; n++)
        {
            var candidate = $"{baseName} {n}";
            if (!names.Contains(candidate)) return candidate;
        }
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

    // ---------------- Pomocnicze ----------------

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
