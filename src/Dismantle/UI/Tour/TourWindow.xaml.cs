using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Dismantle.Config;
using Dismantle.Input;
using Dismantle.Localization;
using Dismantle.UI.Controls;
using Dismantle.UI.Settings;
using Dismantle.Util;
using Dismantle.Diagnostics;

namespace Dismantle.UI.Tour;

/// <summary>
/// Krótki samouczek (5 kroków): powitanie i język, klawisz Dismantle (do wypróbowania od razu),
/// tryby z podglądem, regulacja bez menu, na koniec autostart i podpowiedzi.
/// Pokazuje się sam przy pierwszym uruchomieniu; później z menu w zasobniku albo z ustawień.
/// </summary>
public partial class TourWindow : Window
{
    private readonly SettingsHost _host;
    private readonly Action<string?> _openSettings;
    private readonly FrameworkElement[] _pages;
    private readonly List<Border> _dots = new();
    private readonly Dictionary<FocusMode, Profile> _samples;
    private readonly Dictionary<FocusMode, RadioButton> _modeButtons = new();
    private int _page;
    private bool _loading;
    private bool _lastEnabled;
    private bool _tapDone;
    private bool _holdDone;
    private IntPtr _hwnd;

    internal TourWindow(SettingsHost host, Action<string?> openSettings)
    {
        _host = host;
        _openSettings = openSettings;
        InitializeComponent();

        using (var icon = IconFactory.Create(true, 64))
            Icon = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());

        _pages = [WelcomePage, KeyPage, ModesPage, AdjustPage, DonePage];
        _samples = AppConfig.CreateDefaultProfiles()
            .GroupBy(p => p.Mode)
            .ToDictionary(g => g.Key, g => g.First());
        _lastEnabled = host.Controller.Enabled;

        // Powitanie: „czytanie” zdanie po zdaniu - to, co Dismantle robi najlepiej.
        WelcomePreview.Profile = _samples.TryGetValue(FocusMode.Text, out var text) ? text : new Profile { Mode = FocusMode.Text };
        WelcomePreview.UnitOverride = TextUnit.Sentence;
        BuildDots();
        BuildModeButtons();
        FillLanguages();
        LoadToggles();
        Localize();
        SelectMode(FocusMode.Text);

        LanguageBox.SelectionChanged += (_, _) =>
        {
            if (_loading || LanguageBox.SelectedItem is not ComboBoxItem { Tag: string code }) return;
            _host.Controller.Edit(cfg => cfg.Language = code);
            _host.Store.RequestSave();
            _host.GeneralChanged();
        };
        AutostartCheck.Click += (_, _) =>
        {
            try { Autostart.Set(AutostartCheck.IsChecked == true); }
            catch (Exception ex)
            {
                Log.Warn(LogCat.App, "Could not change the autostart entry from the tour", new { enable = AutostartCheck.IsChecked == true }, ex, ErrorCodes.AutostartFailed.Id);
                AutostartCheck.IsChecked = !AutostartCheck.IsChecked;
            }
        };
        OsdCheck.Click += (_, _) =>
        {
            _host.Controller.Edit(cfg => cfg.ShowOsd = OsdCheck.IsChecked == true);
            _host.Store.RequestSave();
        };
        SettingsButton.Click += (_, _) =>
        {
            _openSettings("home");
            Close();
        };
        BackButton.Click += (_, _) => Go(_page - 1);
        NextButton.Click += (_, _) =>
        {
            if (_page == _pages.Length - 1) Close();
            else Go(_page + 1);
        };
        SkipButton.Click += (_, _) => Close();
        PreviewKeyDown += OnKey;

        Loc.Instance.LanguageChanged += OnLanguageChanged;
        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            _host.Controller.AddBrightWindow(_hwnd);
        };
        Closed += (_, _) =>
        {
            Loc.Instance.LanguageChanged -= OnLanguageChanged;
            _host.Controller.RemoveBrightWindow(_hwnd);
            _host.Store.Save();
        };

        Go(0, animate: false);
    }

    // ---------------- Z zewnątrz ----------------

    /// <summary>Przyciemnianie włączone / wyłączone (np. klawiszem) - odhacz zadanie „naciśnij”.</summary>
    internal void RefreshState()
    {
        bool on = _host.Controller.Enabled;
        if (on != _lastEnabled)
        {
            _lastEnabled = on;
            if (_page == 1)
            {
                _tapDone = true;
                PressKeyAnimation();
            }
        }
        UpdateTasks();
    }

    /// <summary>Klawisz Dismantle przytrzymany / puszczony - odhacz zadanie „przytrzymaj”.</summary>
    internal void NotifyHold(bool held)
    {
        if (_page != 1) return;
        if (held)
        {
            _holdDone = true;
            PressKeyAnimation();
        }
        UpdateTasks();
    }

    // ---------------- Strony ----------------

    /// <summary>Pokaż krok bez animacji (`dismantle ui snapshot`).</summary>
    internal void ShowStep(int page) => Go(page, animate: false);

    private void Go(int page, bool animate = true)
    {
        page = Math.Clamp(page, 0, _pages.Length - 1);
        int direction = page >= _page ? 1 : -1;
        _page = page;
        for (int i = 0; i < _pages.Length; i++)
            _pages[i].Visibility = i == page ? Visibility.Visible : Visibility.Collapsed;

        for (int i = 0; i < _dots.Count; i++)
        {
            bool current = i == page;
            _dots[i].Width = current ? 20 : 7;
            _dots[i].SetResourceReference(Border.BackgroundProperty, current ? "AccentFillColorDefaultBrush" : "ControlStrongFillColorDefaultBrush");
            _dots[i].Opacity = current ? 1 : 0.45;
        }

        BackButton.Visibility = page == 0 ? Visibility.Hidden : Visibility.Visible;
        SkipButton.Visibility = page == _pages.Length - 1 ? Visibility.Hidden : Visibility.Visible;
        NextButton.SetBinding(ContentProperty, new System.Windows.Data.Binding(page == _pages.Length - 1 ? "[tour.finish]" : "[tour.next]") { Source = Loc.Instance });
        if (page == 1) _lastEnabled = _host.Controller.Enabled;
        UpdateTasks();
        Scroller.ScrollToTop();

        if (animate)
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            PageHost.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
            PageShift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(24 * direction, 0, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });
        }
        NextButton.Focus();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is ComboBox or ComboBoxItem) return;
        switch (e.Key)
        {
            case Key.Right when Keyboard.Modifiers == ModifierKeys.None:
                if (_page < _pages.Length - 1) Go(_page + 1);
                e.Handled = true;
                break;
            case Key.Left when Keyboard.Modifiers == ModifierKeys.None:
                if (_page > 0) Go(_page - 1);
                e.Handled = true;
                break;
            case Key.Escape:
                Close();
                e.Handled = true;
                break;
        }
    }

    private void BuildDots()
    {
        for (int i = 0; i < _pages.Length; i++)
        {
            int index = i;
            var dot = new Border
            {
                Height = 7,
                Width = 7,
                CornerRadius = new CornerRadius(3.5),
                Margin = new Thickness(3, 0, 3, 0),
                Cursor = Cursors.Hand,
                Background = Brushes.Transparent,
            };
            dot.MouseLeftButtonUp += (_, _) => Go(index);
            _dots.Add(dot);
            Dots.Children.Add(dot);
        }
    }

    private void BuildModeButtons()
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
            var button = new RadioButton { Style = WpfHost.Style("ModeTileStyle"), Content = row, Width = double.NaN, Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(0) };
            // Nazwa przycisku dla czytników ekranu (i automatyzacji) z napisu w środku.
            System.Windows.Automation.AutomationProperties.SetLabeledBy(button, name);
            button.Checked += (_, _) => SelectMode(mode);
            _modeButtons[mode] = button;
            ModeButtons.Children.Add(button);
        }
    }

    private void SelectMode(FocusMode mode)
    {
        if (!_modeButtons[mode].IsChecked.GetValueOrDefault()) _modeButtons[mode].IsChecked = true;
        ModesPreview.Profile = _samples.TryGetValue(mode, out var p) ? p : new Profile { Mode = mode };
        ModesPreview.ModeOverride = mode;
        ModeText.Text = Loc.T($"mode.{mode}.long", KeyName);
    }

    private void FillLanguages()
    {
        _loading = true;
        try
        {
            LanguageBox.Items.Clear();
            var system = Loc.Languages.FirstOrDefault(l => l.Code == Loc.Resolve("auto")).NativeName ?? "English";
            LanguageBox.Items.Add(new ComboBoxItem { Content = Loc.T("general.language.auto", system), Tag = "auto" });
            foreach (var (code, native) in Loc.Languages)
                LanguageBox.Items.Add(new ComboBoxItem { Content = native, Tag = code });
            var current = _host.Store.Config.Language;
            foreach (ComboBoxItem item in LanguageBox.Items)
                if ((string)item.Tag == current) LanguageBox.SelectedItem = item;
            if (LanguageBox.SelectedItem is null) LanguageBox.SelectedIndex = 0;
        }
        finally
        {
            _loading = false;
        }
    }

    private void LoadToggles()
    {
        try { AutostartCheck.IsChecked = Autostart.IsEnabled; }
        catch (Exception ex)
        {
            Log.Warn(LogCat.App, "Could not read the autostart entry from the registry", ex: ex, code: ErrorCodes.AutostartFailed.Id);
            AutostartCheck.IsChecked = false;
        }
        OsdCheck.IsChecked = _host.Store.Config.ShowOsd;
    }

    private string KeyName => DismantleKeyHandler.KeyDisplayName(_host.Store.Config.DismantleKey);

    /// <summary>Teksty składane z nazwą klawisza (reszta wiąże się sama przez {l:T …}).</summary>
    private void Localize()
    {
        var key = KeyName;
        BigKeyText.Text = key;
        KeyTitle.Text = Loc.T("tour.key.title", key);
        KeyText.Text = Loc.T("tour.key.text", key);
        TapTitle.Text = Loc.T("tour.key.tap", key);
        TapText.Text = Loc.T("tour.key.tap.desc");
        HoldTitle.Text = Loc.T("tour.key.hold", key);
        HoldText.Text = Loc.T("tour.key.hold.desc");
        ModesHint.Text = Loc.T("tour.modes.hint", key);
        DoneText.Text = Loc.T("tour.done.text", key);
        var mode = _modeButtons.FirstOrDefault(kv => kv.Value.IsChecked == true).Key;
        ModeText.Text = Loc.T($"mode.{mode}.long", key);

        AdjustPanel.Children.Clear();
        (string Title, string Desc, string[] Keys)[] rows =
        [
            (Loc.T("shortcut.wheel"), Loc.T("shortcut.wheel.desc"), [key, "@wheel"]),
            (Loc.T("shortcut.shiftWheel"), Loc.T("shortcut.shiftWheel.desc"), [key, "Shift", "@wheel"]),
            (Loc.T("shortcut.pin"), Loc.T("shortcut.pin.desc"), [key, "P"]),
            (Loc.T("shortcut.next"), Loc.T("shortcut.next.desc"), [key, "↓", "/", "↑"]),
        ];
        foreach (var (title, desc, keys) in rows)
        {
            AdjustPanel.Children.Add(new SettingsCard
            {
                Header = title,
                Description = desc,
                Action = KeyVisual.Combo(keys),
                Margin = new Thickness(0, 0, 0, 4),
                MinHeight = 56,
                CompactWidth = 560,
            });
        }
        UpdateTasks();
    }

    private void OnLanguageChanged()
    {
        FillLanguages();
        Localize();
    }

    private void UpdateTasks()
    {
        SetTask(TapCircle, TapCheck, _tapDone);
        SetTask(HoldCircle, HoldCheck, _holdDone);
        if (_page == 1 && _tapDone && _holdDone) KeyText.Text = Loc.T("tour.key.done", KeyName);
    }

    private static void SetTask(System.Windows.Shapes.Ellipse circle, TextBlock check, bool done)
    {
        check.Visibility = done ? Visibility.Visible : Visibility.Collapsed;
        if (done)
        {
            circle.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "SystemFillColorSuccessBrush");
            circle.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "SystemFillColorSuccessBrush");
        }
        else
        {
            circle.Fill = Brushes.Transparent;
            circle.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "ControlStrongStrokeColorDefaultBrush");
        }
    }

    /// <summary>Klawisz na ilustracji „wciska się” razem z prawdziwym.</summary>
    private void PressKeyAnimation()
    {
        var down = new DoubleAnimation(0, 3, TimeSpan.FromMilliseconds(70)) { AutoReverse = true };
        BigKeyPress.BeginAnimation(TranslateTransform.YProperty, down);
    }
}
