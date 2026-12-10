using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Dismantle.Config;
using Dismantle.Localization;

namespace Dismantle.UI.Settings;

/// <summary>Wiersz koloru: nazwa i pole #RRGGBB u góry, pod spodem gotowe próbki do kliknięcia.</summary>
public sealed class ColorRow : UserControl
{
    public static readonly DependencyProperty HeaderProperty = DependencyProperty.Register(
        nameof(Header), typeof(string), typeof(ColorRow),
        new PropertyMetadata(string.Empty, (d, e) => ((ColorRow)d)._label.Text = e.NewValue as string ?? string.Empty));

    private readonly TextBlock _label;
    private readonly WrapPanel _swatches = new() { Margin = new Thickness(0, 8, 0, 0) };
    private readonly TextBox _box = new() { Width = 96, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _current = new() { Width = 22, Height = 22, CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 8, 0) };
    private readonly List<(Border Border, string Hex, string NameKey)> _items = new();
    private string _value = "#000000";
    private string _presets = string.Empty;

    public ColorRow()
    {
        _label = new TextBlock { Style = WpfHost.Style("BodyText"), VerticalAlignment = VerticalAlignment.Center };
        _current.SetResourceReference(Border.BorderBrushProperty, "ControlStrongStrokeColorDefaultBrush");

        var grid = new Grid { Margin = new Thickness(0, 10, 0, 10) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var right = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 0, 0, 0) };
        right.Children.Add(_current);
        right.Children.Add(_box);
        Grid.SetColumn(right, 1);
        Grid.SetRow(_swatches, 1);
        Grid.SetColumnSpan(_swatches, 2);
        grid.Children.Add(_label);
        grid.Children.Add(right);
        grid.Children.Add(_swatches);
        Content = grid;
        Focusable = false;

        _box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) CommitText();
            else if (e.Key == Key.Escape) _box.Text = _value;
        };
        _box.LostKeyboardFocus += (_, _) => CommitText();
        _box.Localized(ToolTipProperty, "color.custom.tip");
        AutomationPropertiesHelper.Label(_box, _label);

        // Nazwy kolorów w podpowiedziach — odśwież po zmianie języka (subskrypcja tylko gdy wiersz jest widoczny).
        Loaded += (_, _) =>
        {
            Loc.Instance.LanguageChanged += UpdateNames;
            UpdateNames();
        };
        Unloaded += (_, _) => Loc.Instance.LanguageChanged -= UpdateNames;
    }

    public string Header { get => (string)GetValue(HeaderProperty); set => SetValue(HeaderProperty, value); }

    /// <summary>Gotowe kolory: "klucz=#RRGGBB;klucz=#RRGGBB" (klucz = nazwa koloru w tłumaczeniach, np. color.black).</summary>
    public string Presets
    {
        get => _presets;
        set
        {
            _presets = value;
            _swatches.Children.Clear();
            _items.Clear();
            foreach (var part in value.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = part.Split('=');
                if (kv.Length != 2 || !ColorUtil.TryParse(kv[1], out var c)) continue;
                var hex = kv[1].Trim().ToUpperInvariant();
                var swatch = new Border
                {
                    Width = 32,
                    Height = 32,
                    CornerRadius = new CornerRadius(8),
                    Margin = new Thickness(0, 0, 8, 6),
                    Background = new SolidColorBrush(Color.FromRgb((byte)(c.R * 255), (byte)(c.G * 255), (byte)(c.B * 255))),
                    Cursor = Cursors.Hand,
                    Focusable = true,
                    FocusVisualStyle = (Style?)TryFindResource("DefaultControlFocusVisualStyle"),
                };
                swatch.MouseLeftButtonUp += (_, _) => Commit(hex);
                swatch.KeyDown += (_, e) =>
                {
                    if (e.Key is Key.Enter or Key.Space) Commit(hex);
                };
                _swatches.Children.Add(swatch);
                _items.Add((swatch, hex, kv[0].Trim()));
            }
            UpdateNames();
            UpdateSelection();
        }
    }

    public string Value => _value;

    public event EventHandler<string>? ValueCommitted;

    public void SetSilently(string hex)
    {
        _value = Normalize(hex);
        if (!_box.IsKeyboardFocused) _box.Text = _value;
        UpdateSelection();
    }

    private void Commit(string hex)
    {
        var norm = Normalize(hex);
        SetSilently(norm);
        ValueCommitted?.Invoke(this, norm);
    }

    private void CommitText()
    {
        var text = _box.Text.Trim();
        if (!text.StartsWith('#')) text = "#" + text;
        if (ColorUtil.TryParse(text, out _))
        {
            if (!string.Equals(Normalize(text), _value, StringComparison.OrdinalIgnoreCase)) Commit(text);
            else _box.Text = _value;
        }
        else
        {
            _box.Text = _value;
        }
    }

    private static string Normalize(string hex)
    {
        if (!ColorUtil.TryParse(hex, out var c)) return "#000000";
        return $"#{(int)Math.Round(c.R * 255):X2}{(int)Math.Round(c.G * 255):X2}{(int)Math.Round(c.B * 255):X2}";
    }

    private void UpdateNames()
    {
        foreach (var (border, hex, key) in _items)
        {
            var name = Loc.T(key);
            border.ToolTip = $"{name} · {hex}";
            System.Windows.Automation.AutomationProperties.SetName(border, name);
        }
    }

    private void UpdateSelection()
    {
        if (ColorUtil.TryParse(_value, out var c))
            _current.Background = new SolidColorBrush(Color.FromRgb((byte)Math.Round(c.R * 255), (byte)Math.Round(c.G * 255), (byte)Math.Round(c.B * 255)));
        foreach (var (border, hex, _) in _items)
        {
            bool selected = string.Equals(hex, _value, StringComparison.OrdinalIgnoreCase);
            if (selected)
            {
                border.SetResourceReference(Border.BorderBrushProperty, "AccentFillColorDefaultBrush");
                border.BorderThickness = new Thickness(3);
            }
            else
            {
                border.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
                border.BorderThickness = new Thickness(1);
            }
        }
    }
}
