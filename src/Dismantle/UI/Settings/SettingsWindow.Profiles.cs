using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Dismantle.Config;
using Dismantle.Localization;
using Dismantle.UI.Controls;

namespace Dismantle.UI.Settings;

/// <summary>Okno ustawień: strona profili (lista, edytor, dodawanie, usuwanie, kolejność).</summary>
public partial class SettingsWindow
{
    /// <summary>Wybór trybu: pięć kompaktowych przycisków (ikona i nazwa); opis wybranego trybu jest pod spodem.</summary>
    private void BuildModeTiles()
    {
        foreach (var mode in ModeButtons.Order)
        {
            var tile = ModeButtons.Create(mode);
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
            bool light = ColorUtil.IsLight(p.DimColor);
            DimBlack.IsChecked = !light;
            DimWhite.IsChecked = light;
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

    private void UpdateButtons()
    {
        var cfg = Store.Config;
        int idx = _selected is null ? -1 : cfg.Profiles.IndexOf(_selected);
        DeleteButton.IsEnabled = cfg.Profiles.Count > 1 && idx >= 0;
        UpButton.IsEnabled = idx > 0;
        DownButton.IsEnabled = idx >= 0 && idx < cfg.Profiles.Count - 1;
        DuplicateButton.IsEnabled = idx >= 0;
    }

    /// <summary>Czarne albo białe przyciemnienie. Ciemny kolor (np. granat) zostaje, gdy wybierasz "czarne".</summary>
    private void SetDimTone(string color)
    {
        if (_loading || _selected is null || ColorUtil.IsLight(_selected.DimColor) == ColorUtil.IsLight(color)) return;
        EditProfile(p => p.DimColor = color);
        DimColorRow.SetSilently(color);
    }

    /// <summary>Przełącznik czarne/białe zgodny z kolorem wybranym w sekcji Więcej.</summary>
    private void SyncDimTone()
    {
        if (_selected is null) return;
        bool prev = _loading;
        _loading = true;
        try
        {
            bool light = ColorUtil.IsLight(_selected.DimColor);
            DimBlack.IsChecked = !light;
            DimWhite.IsChecked = light;
        }
        finally
        {
            _loading = prev;
        }
    }

    private void SetUnit(TextUnit unit)
    {
        if (_loading) return;
        EditProfile(p => p.TextUnit = unit);
        RefreshList();
    }

    private void EditProfile(Action<Profile> change)
    {
        if (_loading || _selected is null) return;
        var p = _selected;
        Controller.Edit(_ => change(p));
        Store.RequestSave();
        Preview.Refresh();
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

    private void WireProfileEvents()
    {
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
        DimColorRow.ValueCommitted += (_, v) =>
        {
            EditProfile(p => p.DimColor = v);
            SyncDimTone();
        };
        DimBlack.Checked += (_, _) => SetDimTone(ColorUtil.Black);
        DimWhite.Checked += (_, _) => SetDimTone(ColorUtil.White);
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
    }
}
