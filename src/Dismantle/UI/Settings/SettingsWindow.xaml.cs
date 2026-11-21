using System.IO;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Dismantle.Config;
using Dismantle.Core;
using Dismantle.Input;
using Dismantle.Util;

namespace Dismantle.UI.Settings;

/// <summary>
/// Okno ustawień. Każda zmiana od razu trafia do FocusController (widać ją na ekranie)
/// i zapisuje się w config.json. "Cofnij zmiany" przywraca stan z chwili otwarcia okna.
/// </summary>
public partial class SettingsWindow : Window
{
    private readonly ConfigStore _store;
    private readonly FocusController _controller;
    private readonly Action _onGeneralChanged;
    private readonly Action<AppConfig> _onConfigReplaced;
    private readonly string _snapshot;
    private readonly bool _wasEnabled;
    private Profile? _selected;
    private bool _loading;

    internal SettingsWindow(ConfigStore store, FocusController controller, Action onGeneralChanged, Action<AppConfig> onConfigReplaced, string ocrStatus)
    {
        _store = store;
        _controller = controller;
        _onGeneralChanged = onGeneralChanged;
        _onConfigReplaced = onConfigReplaced;

        ThemeMode = ThemeMode.System;
        InitializeComponent();

        _snapshot = store.TakeSnapshot();
        _wasEnabled = controller.Enabled;

        using (var icon = IconFactory.Create(true, 64))
            Icon = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());

        FillCombo(ModeBox,
            (FocusMode.Spotlight, "Prostokąt za myszką"),
            (FocusMode.Ruler, "Linijka do czytania"),
            (FocusMode.Text, "Tekst pod myszką (linia / zdanie / akapit)"),
            (FocusMode.Element, "Element pod myszką (obrazek, tabela, ramka…)"),
            (FocusMode.ActiveWindow, "Tylko aktywne okno"));
        FillCombo(TextUnitBox,
            (TextUnit.Line, "Linia"),
            (TextUnit.Sentence, "Zdanie"),
            (TextUnit.Paragraph, "Akapit"));
        OcrStatusText.Text = $"Rozpoznawanie tekstu (OCR Windows): {ocrStatus}. Działa lokalnie, nic nie jest wysyłane do internetu.";
        FillCombo(AxisBox,
            (AxisLock.None, "Brak — ruch w każdą stronę"),
            (AxisLock.Vertical, "Tylko w pionie"),
            (AxisLock.Horizontal, "Tylko w poziomie"));
        FillCombo(MonitorsBox,
            (MonitorPolicy.All, "Wszystkie monitory"),
            (MonitorPolicy.CursorMonitor, "Tylko monitor z kursorem"));
        FillCombo(RulerSpanBox,
            (RulerSpan.ActiveWindow, "Szerokość aktywnego okna"),
            (RulerSpan.WindowUnderCursor, "Szerokość okna pod kursorem"),
            (RulerSpan.Monitor, "Cały monitor"));
        foreach (var (value, display) in DismantleKeyHandler.SupportedKeys)
            KeyBox.Items.Add(new ComboBoxItem { Content = display, Tag = value });

        PathText.Text = $"Ustawienia: {store.FilePath}\nDziennik błędów: {Path.Combine(store.Directory, "dismantle.log")}";

        WireEvents();
        LoadAll();

        SourceInitialized += (_, _) =>
        {
            _controller.SetBrightWindows([new WindowInteropHelper(this).Handle]);
            ApplyPreview();
        };
        Closed += (_, _) =>
        {
            _controller.SetBrightWindows([]);
            if (PreviewCheck.IsChecked == true) _controller.SetEnabled(_wasEnabled);
            _store.Save();
        };
    }

    // ---------------- Publiczne: odświeżanie z zewnątrz ----------------

    /// <summary>Konfiguracja została podmieniona (np. edycja config.json) — wczytaj wszystko od nowa.</summary>
    internal void ReloadFromStore() => LoadAll();

    /// <summary>Rozmiar zmieniony kółkiem lub przeciąganiem — odśwież suwaki.</summary>
    internal void RefreshValues()
    {
        var active = _controller.Profile;
        if (!ReferenceEquals(active, _selected))
        {
            LoadAll();
            return;
        }
        LoadProfile();
    }

    // ---------------- Wczytywanie ----------------

    private void LoadAll()
    {
        _loading = true;
        try
        {
            var cfg = _store.Config;
            _selected = cfg.Profiles.FirstOrDefault(p => ReferenceEquals(p, _controller.Profile)) ?? cfg.GetActiveProfile();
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
    }

    private void RefreshList()
    {
        var cfg = _store.Config;
        bool prev = _loading;
        _loading = true;
        try
        {
            ProfileList.Items.Clear();
            for (int i = 0; i < cfg.Profiles.Count; i++)
            {
                var p = cfg.Profiles[i];
                var panel = new StackPanel { Margin = new Thickness(2, 3, 2, 3) };
                panel.Children.Add(new TextBlock { Text = $"{i + 1}.  {p.Name}", FontSize = 14 });
                panel.Children.Add(new TextBlock { Text = p.DisplayDescription, FontSize = 12, Opacity = 0.65, Margin = new Thickness(22, 0, 0, 0) });
                ProfileList.Items.Add(new ListBoxItem { Content = panel, Tag = p });
            }
            if (_selected is not null)
                ProfileList.SelectedIndex = cfg.Profiles.IndexOf(_selected);
        }
        finally
        {
            _loading = prev;
        }

        var key = DismantleKeyHandler.KeyDisplayName(cfg.DismantleKey);
        ProfileHint.Text = $"Numer na liście = skrót: {key} + numer. Zaznaczony profil jest aktywny.";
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
            SelectCombo(ModeBox, p.Mode);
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
            SelectCombo(AxisBox, p.AxisLock);
            SelectCombo(MonitorsBox, p.Monitors);
            SelectCombo(RulerSpanBox, p.RulerSpan);
            SelectCombo(TextUnitBox, p.TextUnit);
            TextPaddingRow.SetSilently(p.TextPadding);
        }
        finally
        {
            _loading = prev;
        }
        UpdateModeUi();
    }

    private void LoadGeneral()
    {
        var cfg = _store.Config;
        int vk = DismantleKeyHandler.ParseKey(cfg.DismantleKey);
        foreach (ComboBoxItem item in KeyBox.Items)
        {
            if (DismantleKeyHandler.ParseKey((string)item.Tag) == vk)
            {
                KeyBox.SelectedItem = item;
                break;
            }
        }
        HoldRow.SetSilently(cfg.HoldDelayMs);
        FadeRow.SetSilently(cfg.FadeMs);
        StartEnabledCheck.IsChecked = cfg.StartEnabled;
        OsdCheck.IsChecked = cfg.ShowOsd;
        try { AutostartCheck.IsChecked = Autostart.IsEnabled; }
        catch { AutostartCheck.IsChecked = false; }
    }

    private void UpdateModeUi()
    {
        var mode = _selected?.Mode ?? FocusMode.Spotlight;
        bool spotlight = mode == FocusMode.Spotlight;
        bool text = mode == FocusMode.Text;
        bool pointer = mode is FocusMode.Text or FocusMode.Element;
        bool follows = mode is FocusMode.Spotlight or FocusMode.Ruler;
        WidthRow.IsEnabled = spotlight || pointer;
        HeightRow.IsEnabled = follows || pointer;
        OffsetXRow.IsEnabled = spotlight;
        OffsetYRow.IsEnabled = follows;
        DeadZoneRow.IsEnabled = follows || pointer;
        AxisBox.IsEnabled = follows;
        RulerSpanBox.IsEnabled = mode == FocusMode.Ruler;
        TextSection.IsEnabled = pointer;
        TextSection.Opacity = pointer ? 1 : 0.55;
        TextUnitBox.IsEnabled = text;
        ModeHint.Text = mode switch
        {
            FocusMode.Spotlight => "Jasny prostokąt podąża za myszką. Rozmiar zmienisz też bez okna: prawy Ctrl + przeciągnij myszą.",
            FocusMode.Ruler => "Poziomy pas na szerokość okna — idealny do czytania linijka po linijce. Wysokość: prawy Ctrl + kółko.",
            FocusMode.Text => "Dismantle rozpoznaje tekst na ekranie i rozjaśnia linię, zdanie albo akapit pod kursorem — w każdym programie, także w PDF-ach i na slajdach. Gdy pod kursorem nie ma tekstu, pokazuje zwykły prostokąt (rozmiar niżej).",
            FocusMode.Element => "Jasny zostaje element pod kursorem: akapit, obrazek, tabela, punkt listy, przycisk. Prawy Ctrl + kółko w górę — większy element (np. komórka → wiersz → tabela), w dół — mniejszy. Prawy Ctrl + ↓ / ↑ — sąsiedni element. Działa w przeglądarkach, Wordzie i większości programów.",
            _ => "Jasne zostaje tylko okno, w którym pracujesz. Siła przyciemnienia: prawy Ctrl + kółko.",
        };
    }

    private void UpdateButtons()
    {
        var cfg = _store.Config;
        int idx = _selected is null ? -1 : cfg.Profiles.IndexOf(_selected);
        DeleteButton.IsEnabled = cfg.Profiles.Count > 1 && idx >= 0;
        UpButton.IsEnabled = idx > 0;
        DownButton.IsEnabled = idx >= 0 && idx < cfg.Profiles.Count - 1;
        DuplicateButton.IsEnabled = idx >= 0;
    }

    private void BuildShortcuts()
    {
        var key = DismantleKeyHandler.KeyDisplayName(_store.Config.DismantleKey);
        (string Combo, string Description)[] rows =
        [
            (key, "krótko — włącz / wyłącz przyciemnianie"),
            ($"{key} (przytrzymaj)", "zerknij na cały ekran; gdy wyłączone — przyciemnij na chwilę"),
            ($"{key} + 1…9", "wybierz profil (i włącz)"),
            ($"{key} + M", "następny tryb: prostokąt → linijka → tekst → element → aktywne okno"),
            ($"{key} + ↓ / ↑", "tekst: następna / poprzednia linia, zdanie albo akapit; element: sąsiedni element (bez ruszania myszą)"),
            ($"{key} + B", "blokada osi — prostokąt rusza się tylko w pionie"),
            ($"{key} + P", "przypnij jasny fragment w miejscu / odepnij"),
            ($"{key} + przeciągnij myszą", "rozciągnij fragment: w prawo — szerzej, w lewo — węziej, w dół — wyżej, w górę — niżej"),
            ($"{key} + kółko", "wysokość; tekst: w górę — większy kawałek (linia → zdanie → akapit); element: w górę — większy element (komórka → tabela); „aktywne okno” — siła przyciemnienia"),
            ($"{key} + Shift + kółko", "szerokość (w linijce, trybie tekstu i elementu — siła przyciemnienia)"),
            ("Lewy klik na ikonie", "włącz / wyłącz"),
        ];

        ShortcutsGrid.Children.Clear();
        ShortcutsGrid.RowDefinitions.Clear();
        for (int i = 0; i < rows.Length; i++)
        {
            ShortcutsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var combo = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 4, 10, 4),
                Margin = new Thickness(0, 4, 0, 4),
                HorizontalAlignment = HorizontalAlignment.Left,
                Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(40, 128, 128, 128)),
                Child = new TextBlock { Text = rows[i].Combo, FontWeight = FontWeights.SemiBold, FontSize = 14 },
            };
            var desc = new TextBlock { Text = rows[i].Description, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, FontSize = 14 };
            Grid.SetRow(combo, i);
            Grid.SetRow(desc, i);
            Grid.SetColumn(desc, 2);
            ShortcutsGrid.Children.Add(combo);
            ShortcutsGrid.Children.Add(desc);
        }

        ShortcutsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var note = new TextBlock
        {
            Text = "M, B, P, kółko i przeciąganie działają tylko wtedy, gdy przyciemnienie jest włączone — inaczej Ctrl+B/M/P i Ctrl+klik działają w programach normalnie. Inne skróty z Ctrl (np. Ctrl+C) zawsze działają normalnie.",
            Opacity = 0.7,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 16, 0, 0),
            MaxWidth = 720,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        Grid.SetRow(note, rows.Length);
        Grid.SetColumnSpan(note, 3);
        ShortcutsGrid.Children.Add(note);
    }

    // ---------------- Zdarzenia ----------------

    private void WireEvents()
    {
        ProfileList.SelectionChanged += (_, _) =>
        {
            if (_loading || ProfileList.SelectedItem is not ListBoxItem { Tag: Profile p }) return;
            _selected = p;
            _controller.SelectProfile(p, enable: PreviewCheck.IsChecked == true);
            _store.RequestSave();
            LoadProfile();
            UpdateButtons();
            _onGeneralChanged();
        };

        NameBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) RenameSelected(); };
        NameBox.LostKeyboardFocus += (_, _) => RenameSelected();

        ModeBox.SelectionChanged += (_, _) =>
        {
            if (_loading || ModeBox.SelectedItem is not ComboBoxItem { Tag: FocusMode m }) return;
            EditProfile(p => p.Mode = m);
            UpdateModeUi();
            RefreshList();
            _onGeneralChanged();
        };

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
        TextUnitBox.SelectionChanged += (_, _) =>
        {
            if (_loading || TextUnitBox.SelectedItem is not ComboBoxItem { Tag: TextUnit u }) return;
            EditProfile(p => p.TextUnit = u);
            RefreshList();
        };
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

        AddButton.Click += (_, _) => AddProfile(new Profile { Name = UniqueName("Nowy profil") });
        DuplicateButton.Click += (_, _) =>
        {
            if (_selected is null) return;
            var copy = _selected.Clone();
            copy.Name = UniqueName(_selected.Name + " (kopia)");
            AddProfile(copy, _store.Config.Profiles.IndexOf(_selected) + 1);
        };
        DeleteButton.Click += (_, _) => DeleteSelected();
        UpButton.Click += (_, _) => MoveSelected(-1);
        DownButton.Click += (_, _) => MoveSelected(+1);

        KeyBox.SelectionChanged += (_, _) =>
        {
            if (_loading || KeyBox.SelectedItem is not ComboBoxItem { Tag: string key }) return;
            EditGeneral(cfg => cfg.DismantleKey = key);
            BuildShortcuts();
            RefreshList();
        };
        HoldRow.ValueCommitted += (_, v) => EditGeneral(cfg => cfg.HoldDelayMs = (int)v);
        FadeRow.ValueCommitted += (_, v) => EditGeneral(cfg => cfg.FadeMs = (int)v);
        StartEnabledCheck.Click += (_, _) => EditGeneral(cfg => cfg.StartEnabled = StartEnabledCheck.IsChecked == true);
        OsdCheck.Click += (_, _) => EditGeneral(cfg => cfg.ShowOsd = OsdCheck.IsChecked == true);
        AutostartCheck.Click += (_, _) =>
        {
            try
            {
                Autostart.Set(AutostartCheck.IsChecked == true);
                Status(AutostartCheck.IsChecked == true ? "Dismantle będzie uruchamiany razem z Windowsem" : "Autostart wyłączony");
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "Nie udało się zmienić autostartu", MessageBoxButton.OK, MessageBoxImage.Warning);
                AutostartCheck.IsChecked = !AutostartCheck.IsChecked;
            }
        };

        PreviewCheck.Click += (_, _) => ApplyPreview();

        RevertButton.Click += (_, _) =>
        {
            var cfg = _store.RestoreSnapshot(_snapshot);
            _selected = null;
            _onConfigReplaced(cfg);
            LoadAll();
            ApplyPreview();
            Status("Przywrócono ustawienia z chwili otwarcia okna");
        };
        OpenFileButton.Click += (_, _) => OpenConfigFile();
        CloseButton.Click += (_, _) => Close();
    }

    private void ApplyPreview()
    {
        _controller.SetEnabled(PreviewCheck.IsChecked == true || _wasEnabled);
        _onGeneralChanged();
    }

    // ---------------- Edycja ----------------

    private void EditProfile(Action<Profile> change)
    {
        if (_loading || _selected is null) return;
        var p = _selected;
        _controller.Edit(_ => change(p));
        _store.RequestSave();
        Status("Zapisano automatycznie");
    }

    private void EditGeneral(Action<AppConfig> change)
    {
        if (_loading) return;
        _controller.Edit(change);
        _store.RequestSave();
        _onGeneralChanged();
        Status("Zapisano automatycznie");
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
        _controller.Edit(cfg =>
        {
            bool active = cfg.ActiveProfile == p.Name;
            p.Name = name;
            if (active) cfg.ActiveProfile = name;
        });
        _store.RequestSave();
        NameBox.Text = name;
        RefreshList();
        _onGeneralChanged();
        Status("Zapisano automatycznie");
    }

    private void AddProfile(Profile profile, int index = -1)
    {
        _controller.Edit(cfg =>
        {
            if (index < 0 || index > cfg.Profiles.Count) cfg.Profiles.Add(profile);
            else cfg.Profiles.Insert(index, profile);
        });
        SelectAndActivate(profile);
        NameBox.Focus();
        NameBox.SelectAll();
    }

    private void DeleteSelected()
    {
        var cfg = _store.Config;
        if (_selected is null || cfg.Profiles.Count <= 1) return;
        var answer = MessageBox.Show(this, $"Usunąć profil „{_selected.Name}”?", "Dismantle", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        var p = _selected;
        int idx = cfg.Profiles.IndexOf(p);
        _controller.Edit(c => c.Profiles.Remove(p));
        SelectAndActivate(cfg.Profiles[Math.Clamp(idx - 1, 0, cfg.Profiles.Count - 1)]);
    }

    private void MoveSelected(int delta)
    {
        if (_selected is null) return;
        var p = _selected;
        _controller.Edit(cfg =>
        {
            int i = cfg.Profiles.IndexOf(p);
            int j = i + delta;
            if (i < 0 || j < 0 || j >= cfg.Profiles.Count) return;
            cfg.Profiles.RemoveAt(i);
            cfg.Profiles.Insert(j, p);
        });
        _store.RequestSave();
        RefreshList();
        UpdateButtons();
        _onGeneralChanged();
    }

    private void SelectAndActivate(Profile p)
    {
        _selected = p;
        _controller.SelectProfile(p, enable: PreviewCheck.IsChecked == true);
        _store.RequestSave();
        _loading = true;
        try { RefreshList(); }
        finally { _loading = false; }
        LoadProfile();
        UpdateButtons();
        _onGeneralChanged();
    }

    private string UniqueName(string baseName, Profile? except = null)
    {
        var names = new HashSet<string>(_store.Config.Profiles.Where(p => !ReferenceEquals(p, except)).Select(p => p.Name), StringComparer.OrdinalIgnoreCase);
        if (!names.Contains(baseName)) return baseName;
        for (int n = 2; ; n++)
        {
            var candidate = $"{baseName} {n}";
            if (!names.Contains(candidate)) return candidate;
        }
    }

    private void OpenConfigFile()
    {
        _store.Save();
        try
        {
            Process.Start(new ProcessStartInfo(_store.FilePath) { UseShellExecute = true });
        }
        catch
        {
            Process.Start(new ProcessStartInfo("notepad.exe", $"\"{_store.FilePath}\"") { UseShellExecute = true });
        }
    }

    private void Status(string text) => StatusText.Text = $"{text} · {DateTime.Now:HH:mm:ss}";

    // ---------------- Pomocnicze ----------------

    private static void FillCombo<T>(ComboBox box, params (T Value, string Display)[] items) where T : notnull
    {
        foreach (var (value, display) in items)
            box.Items.Add(new ComboBoxItem { Content = display, Tag = value });
    }

    private static void SelectCombo(ComboBox box, object value)
    {
        foreach (ComboBoxItem item in box.Items)
        {
            if (Equals(item.Tag, value))
            {
                box.SelectedItem = item;
                return;
            }
        }
    }
}
