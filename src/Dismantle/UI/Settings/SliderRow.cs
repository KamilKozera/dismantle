using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Dismantle.UI.Settings;

/// <summary>
/// Wiersz z suwakiem: nazwa i wartość (do wpisania) u góry, krótki opis, suwak na całą szerokość.
/// Taki układ działa w każdej szerokości okna.
/// </summary>
public sealed class SliderRow : UserControl
{
    public static readonly DependencyProperty HeaderProperty = DependencyProperty.Register(
        nameof(Header), typeof(string), typeof(SliderRow),
        new PropertyMetadata(string.Empty, (d, e) => ((SliderRow)d)._label.Text = e.NewValue as string ?? string.Empty));

    public static readonly DependencyProperty UnitProperty = DependencyProperty.Register(
        nameof(Unit), typeof(string), typeof(SliderRow),
        new PropertyMetadata(string.Empty, (d, e) => ((SliderRow)d)._unit.Text = e.NewValue as string ?? string.Empty));

    public static readonly DependencyProperty MinimumProperty = DependencyProperty.Register(
        nameof(Minimum), typeof(double), typeof(SliderRow),
        new PropertyMetadata(0.0, (d, e) => ((SliderRow)d)._slider.Minimum = (double)e.NewValue));

    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(
        nameof(Maximum), typeof(double), typeof(SliderRow),
        new PropertyMetadata(100.0, (d, e) => ((SliderRow)d)._slider.Maximum = (double)e.NewValue));

    public static readonly DependencyProperty StepProperty = DependencyProperty.Register(
        nameof(Step), typeof(double), typeof(SliderRow),
        new PropertyMetadata(1.0, (d, e) =>
        {
            var row = (SliderRow)d;
            row._slider.TickFrequency = (double)e.NewValue;
            row._slider.SmallChange = (double)e.NewValue;
            row._slider.LargeChange = (double)e.NewValue * 10;
        }));

    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(SliderRow),
        new PropertyMetadata(0.0, (d, e) => ((SliderRow)d).ShowValue((double)e.NewValue)));

    public static readonly DependencyProperty HintProperty = DependencyProperty.Register(
        nameof(Hint), typeof(string), typeof(SliderRow),
        new PropertyMetadata(null, (d, e) =>
        {
            // Podpowiedź nie zajmuje miejsca: jest w dymku nad nazwą i nad małą ikoną (i) obok niej.
            var row = (SliderRow)d;
            var text = e.NewValue as string;
            bool has = !string.IsNullOrWhiteSpace(text);
            row._label.ToolTip = has ? text : null;
            row._info.ToolTip = has ? text : null;
            row._info.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        }));

    private readonly TextBlock _label;
    private readonly TextBlock _info;
    // Zakres i krok jak domyślne wartości właściwości poniżej. Bez tego wiersz z Maximum="100" (równym domyślnemu)
    // nie dostałby wywołania zmiany i suwak zostałby z zakresem 0-10 (domyślnym dla Slider), np. 75% stało na końcu.
    private readonly Slider _slider = new()
    {
        Minimum = 0,
        Maximum = 100,
        TickFrequency = 1,
        SmallChange = 1,
        LargeChange = 10,
        VerticalAlignment = VerticalAlignment.Center,
        IsSnapToTickEnabled = true,
        IsMoveToPointEnabled = true,
        TickPlacement = System.Windows.Controls.Primitives.TickPlacement.None,
        Margin = new Thickness(0, 6, 0, 0),
    };
    private readonly TextBox _box = new() { Width = 72, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right };
    private readonly TextBlock _unit = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), MinWidth = 22 };
    private bool _updating;

    public SliderRow()
    {
        _label = new TextBlock { Style = WpfHost.Style("BodyText"), VerticalAlignment = VerticalAlignment.Center };
        _info = new TextBlock
        {
            Style = WpfHost.Style("IconText"),
            Text = "\uE946",
            FontSize = 12,
            Margin = new Thickness(8, 1, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
            Background = System.Windows.Media.Brushes.Transparent, // żeby dymek działał na całej ikonie
        };
        _info.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
        var labelPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        labelPanel.Children.Add(_label);
        labelPanel.Children.Add(_info);
        _unit.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");

        var grid = new Grid { Margin = new Thickness(0, 10, 0, 10) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var valuePanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        valuePanel.Children.Add(_box);
        valuePanel.Children.Add(_unit);

        Grid.SetColumn(valuePanel, 1);
        Grid.SetRow(_slider, 1);
        Grid.SetColumnSpan(_slider, 2);
        grid.Children.Add(labelPanel);
        grid.Children.Add(valuePanel);
        grid.Children.Add(_slider);
        Content = grid;
        Focusable = false;

        _slider.ValueChanged += (_, e) =>
        {
            if (_updating) return;
            Commit(e.NewValue);
        };
        _box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) CommitText();
            else if (e.Key == Key.Escape) ShowValue(Value);
            else if (e.Key is Key.Up or Key.Down)
            {
                // Strzałki w polu: krok w górę / w dół (z Shift - dziesięć kroków).
                double step = Step * (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1);
                Commit(Value + (e.Key == Key.Up ? step : -step));
                _box.Text = Format(Value);
                _box.SelectAll();
                e.Handled = true;
            }
        };
        _box.LostKeyboardFocus += (_, _) => CommitText();
        _box.GotKeyboardFocus += (_, _) => _box.SelectAll();
        AutomationPropertiesHelper.Label(_slider, _label);
        AutomationPropertiesHelper.Label(_box, _label);
    }

    public string Header { get => (string)GetValue(HeaderProperty); set => SetValue(HeaderProperty, value); }
    public string Unit { get => (string)GetValue(UnitProperty); set => SetValue(UnitProperty, value); }
    public double Minimum { get => (double)GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public double Step { get => (double)GetValue(StepProperty); set => SetValue(StepProperty, value); }
    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public string? Hint { get => (string?)GetValue(HintProperty); set => SetValue(HintProperty, value); }

    /// <summary>Użytkownik zmienił wartość (suwakiem albo wpisując liczbę).</summary>
    public event EventHandler<double>? ValueCommitted;

    /// <summary>Ustaw wartość bez zgłaszania ValueCommitted (np. przy wczytywaniu profilu).</summary>
    public void SetSilently(double value)
    {
        _updating = true;
        try { Value = value; }
        finally { _updating = false; }
        ShowValue(value);
    }

    private void Commit(double value)
    {
        value = Math.Clamp(value, Minimum, Maximum);
        if (Step > 0) value = Math.Round(value / Step) * Step;
        _updating = true;
        try { Value = value; }
        finally { _updating = false; }
        ShowValue(value);
        ValueCommitted?.Invoke(this, value);
    }

    private void CommitText()
    {
        var text = _box.Text.Trim().Replace(',', '.').TrimEnd('%').Trim();
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
        {
            if (Math.Abs(v - Value) > 1e-9) Commit(v);
            else ShowValue(Value);
        }
        else
        {
            ShowValue(Value);
        }
    }

    private string Format(double value) =>
        Step < 1 ? value.ToString("0.##", CultureInfo.InvariantCulture) : value.ToString("0", CultureInfo.InvariantCulture);

    private void ShowValue(double value)
    {
        bool prev = _updating;
        _updating = true;
        try
        {
            _slider.Value = value;
            if (!_box.IsKeyboardFocused) _box.Text = Format(value);
        }
        finally
        {
            _updating = prev;
        }
    }
}

/// <summary>Czytniki ekranu: pole i suwak dostają nazwę z etykiety wiersza.</summary>
internal static class AutomationPropertiesHelper
{
    public static void Label(UIElement element, TextBlock label) =>
        System.Windows.Automation.AutomationProperties.SetLabeledBy(element, label);
}
