using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Dismantle.Config;

namespace Dismantle.UI.Settings;

/// <summary>Wiersz ustawień koloru: gotowe próbki + pole na własny kolor #RRGGBB.</summary>
public sealed class ColorRow : UserControl
{
    private readonly TextBlock _label = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly WrapPanel _swatches = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 12, 0) };
    private readonly TextBox _box = new() { VerticalAlignment = VerticalAlignment.Center, Width = 96 };
    private readonly List<(Border Border, string Hex)> _items = new();
    private string _value = "#000000";
    private string _presets = string.Empty;

    public ColorRow()
    {
        var grid = new Grid { Margin = new Thickness(0, 4, 0, 4) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_label, 0);
        Grid.SetColumn(_swatches, 1);
        Grid.SetColumn(_box, 2);
        grid.Children.Add(_label);
        grid.Children.Add(_swatches);
        grid.Children.Add(_box);
        Content = grid;

        _box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) CommitText();
            else if (e.Key == Key.Escape) _box.Text = _value;
        };
        _box.LostKeyboardFocus += (_, _) => CommitText();
        _box.ToolTip = "Własny kolor w formacie #RRGGBB";
    }

    public string Header
    {
        get => _label.Text;
        set => _label.Text = value;
    }

    /// <summary>Gotowe kolory: "Nazwa=#RRGGBB;Nazwa=#RRGGBB".</summary>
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
                    Width = 30,
                    Height = 30,
                    CornerRadius = new CornerRadius(7),
                    Margin = new Thickness(0, 2, 8, 2),
                    BorderThickness = new Thickness(2),
                    Background = new SolidColorBrush(Color.FromRgb((byte)(c.R * 255), (byte)(c.G * 255), (byte)(c.B * 255))),
                    Cursor = Cursors.Hand,
                    ToolTip = kv[0].Trim(),
                };
                swatch.MouseLeftButtonUp += (_, _) => Commit(hex);
                _swatches.Children.Add(swatch);
                _items.Add((swatch, hex));
            }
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

    private void UpdateSelection()
    {
        var accent = (Brush?)TryFindResource(SystemColors.HighlightBrushKey) ?? Brushes.DodgerBlue;
        foreach (var (border, hex) in _items)
        {
            bool selected = string.Equals(hex, _value, StringComparison.OrdinalIgnoreCase);
            border.BorderBrush = selected ? accent : new SolidColorBrush(Color.FromArgb(70, 128, 128, 128));
            border.BorderThickness = new Thickness(selected ? 3 : 1);
        }
    }
}
