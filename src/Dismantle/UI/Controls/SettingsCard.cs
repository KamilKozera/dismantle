using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;

namespace Dismantle.UI.Controls;

/// <summary>
/// Karta ustawienia jak w Ustawieniach Windows 11: ikona, tytuł i opis po lewej, kontrolka po prawej.
/// W wąskim oknie (np. kafelek w menedżerze okien) kontrolka przenosi się pod opis, więc nic się nie ucina.
/// </summary>
[ContentProperty(nameof(Action))]
public class SettingsCard : Border
{
    public static readonly DependencyProperty HeaderProperty = DependencyProperty.Register(
        nameof(Header), typeof(string), typeof(SettingsCard),
        new PropertyMetadata(string.Empty, (d, e) => ((SettingsCard)d)._header.Text = e.NewValue as string ?? string.Empty));

    public static readonly DependencyProperty DescriptionProperty = DependencyProperty.Register(
        nameof(Description), typeof(string), typeof(SettingsCard),
        new PropertyMetadata(null, (d, e) => ((SettingsCard)d).UpdateDescription()));

    public static readonly DependencyProperty GlyphProperty = DependencyProperty.Register(
        nameof(Glyph), typeof(string), typeof(SettingsCard),
        new PropertyMetadata(null, (d, e) => ((SettingsCard)d).UpdateGlyph()));

    public static readonly DependencyProperty ActionProperty = DependencyProperty.Register(
        nameof(Action), typeof(object), typeof(SettingsCard),
        new PropertyMetadata(null, (d, e) => ((SettingsCard)d)._action.Content = e.NewValue));

    public static readonly DependencyProperty CompactWidthProperty = DependencyProperty.Register(
        nameof(CompactWidth), typeof(double), typeof(SettingsCard),
        new PropertyMetadata(520.0, (d, e) => ((SettingsCard)d).UpdateLayoutMode(((SettingsCard)d).ActualWidth)));

    private readonly Grid _grid = new();
    private readonly TextBlock _icon;
    private readonly TextBlock _header;
    private readonly TextBlock _description;
    private readonly ContentControl _action = new() { Focusable = false, IsTabStop = false, VerticalAlignment = VerticalAlignment.Center };
    private bool _compact;

    public SettingsCard()
    {
        Style = WpfHost.Style("CardStyle");
        MinHeight = 64;

        _grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        _icon = new TextBlock { Style = WpfHost.Style("IconText"), FontSize = 20, Margin = new Thickness(2, 0, 18, 0), Visibility = Visibility.Collapsed };
        _header = new TextBlock { Style = WpfHost.Style("BodyText") };
        _description = new TextBlock { Style = WpfHost.Style("SecondaryText"), Margin = new Thickness(0, 2, 0, 0), Visibility = Visibility.Collapsed };

        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(_header);
        texts.Children.Add(_description);

        Grid.SetColumn(_icon, 0);
        Grid.SetColumn(texts, 1);
        _grid.Children.Add(_icon);
        _grid.Children.Add(texts);
        _grid.Children.Add(_action);
        Child = _grid;
        ApplyLayoutMode();
    }

    public string Header { get => (string)GetValue(HeaderProperty); set => SetValue(HeaderProperty, value); }
    public string? Description { get => (string?)GetValue(DescriptionProperty); set => SetValue(DescriptionProperty, value); }
    public string? Glyph { get => (string?)GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }
    public object? Action { get => GetValue(ActionProperty); set => SetValue(ActionProperty, value); }

    /// <summary>Poniżej tej szerokości kontrolka przechodzi pod opis.</summary>
    public double CompactWidth { get => (double)GetValue(CompactWidthProperty); set => SetValue(CompactWidthProperty, value); }

    /// <summary>Element z tytułem - np. do zmiany tekstu z kodu.</summary>
    public TextBlock HeaderBlock => _header;

    public TextBlock DescriptionBlock => _description;

    private void UpdateDescription()
    {
        var text = Description;
        _description.Text = text ?? string.Empty;
        _description.Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateGlyph()
    {
        _icon.Text = Glyph ?? string.Empty;
        _icon.Visibility = string.IsNullOrEmpty(Glyph) ? Visibility.Collapsed : Visibility.Visible;
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        UpdateLayoutMode(sizeInfo.NewSize.Width);
    }

    private void UpdateLayoutMode(double width)
    {
        if (width <= 0) return;
        bool compact = width < CompactWidth;
        if (compact == _compact) return;
        _compact = compact;
        ApplyLayoutMode();
    }

    private void ApplyLayoutMode()
    {
        if (_compact)
        {
            Grid.SetRow(_action, 1);
            Grid.SetColumn(_action, 1);
            Grid.SetColumnSpan(_action, 2);
            _action.Margin = new Thickness(0, 10, 0, 2);
            _action.HorizontalAlignment = HorizontalAlignment.Left;
        }
        else
        {
            Grid.SetRow(_action, 0);
            Grid.SetColumn(_action, 2);
            Grid.SetColumnSpan(_action, 1);
            _action.Margin = new Thickness(16, 0, 0, 0);
            _action.HorizontalAlignment = HorizontalAlignment.Right;
        }
    }
}
