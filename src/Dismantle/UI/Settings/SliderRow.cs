using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Dismantle.UI.Settings;

/// <summary>Wiersz ustawień: etykieta, suwak, pole z liczbą i jednostka.</summary>
public sealed class SliderRow : UserControl
{
    public static readonly DependencyProperty HeaderProperty = DependencyProperty.Register(
        nameof(Header), typeof(string), typeof(SliderRow),
        new PropertyMetadata(string.Empty, (d, e) => ((SliderRow)d)._label.Text = (string)e.NewValue));

    public static readonly DependencyProperty UnitProperty = DependencyProperty.Register(
        nameof(Unit), typeof(string), typeof(SliderRow),
        new PropertyMetadata(string.Empty, (d, e) => ((SliderRow)d)._unit.Text = (string)e.NewValue));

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
        new PropertyMetadata(null, (d, e) => ((SliderRow)d)._label.ToolTip = e.NewValue));

    private readonly TextBlock _label = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly Slider _slider = new()
    {
        VerticalAlignment = VerticalAlignment.Center,
        IsSnapToTickEnabled = true,
        IsMoveToPointEnabled = true,
        TickPlacement = System.Windows.Controls.Primitives.TickPlacement.None,
        Margin = new Thickness(8, 0, 12, 0),
    };
    private readonly TextBox _box = new() { VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right };
    private readonly TextBlock _unit = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0), Opacity = 0.7 };
    private bool _updating;

    public SliderRow()
    {
        var grid = new Grid { Margin = new Thickness(0, 3, 0, 3) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(78) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
        Grid.SetColumn(_label, 0);
        Grid.SetColumn(_slider, 1);
        Grid.SetColumn(_box, 2);
        Grid.SetColumn(_unit, 3);
        grid.Children.Add(_label);
        grid.Children.Add(_slider);
        grid.Children.Add(_box);
        grid.Children.Add(_unit);
        Content = grid;

        _slider.ValueChanged += (_, e) =>
        {
            if (_updating) return;
            Commit(e.NewValue);
        };
        _box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) CommitText();
            else if (e.Key == Key.Escape) ShowValue(Value);
        };
        _box.LostKeyboardFocus += (_, _) => CommitText();
        _box.GotKeyboardFocus += (_, _) => _box.SelectAll();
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
        _updating = true;
        try { Value = value; }
        finally { _updating = false; }
        ShowValue(value);
        ValueCommitted?.Invoke(this, value);
    }

    private void CommitText()
    {
        var text = _box.Text.Trim().Replace(',', '.').TrimEnd('%');
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
        {
            if (Math.Abs(v - Value) > 1e-9) Commit(v);
        }
        else
        {
            ShowValue(Value);
        }
    }

    private void ShowValue(double value)
    {
        bool prev = _updating;
        _updating = true;
        try
        {
            _slider.Value = value;
            if (!_box.IsKeyboardFocused)
                _box.Text = Step < 1 ? value.ToString("0.##", CultureInfo.InvariantCulture) : value.ToString("0", CultureInfo.InvariantCulture);
        }
        finally
        {
            _updating = prev;
        }
    }
}
