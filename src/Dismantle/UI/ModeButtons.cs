using System.Windows;
using System.Windows.Controls;
using Dismantle.Config;
using Dismantle.UI.Controls;

namespace Dismantle.UI;

/// <summary>Przyciski wyboru trybu (ikona i nazwa) - te same w oknie ustawień i w samouczku.</summary>
internal static class ModeButtons
{
    /// <summary>Kolejność trybów na ekranie (taka sama jak przy przełączaniu klawiszem M).</summary>
    public static readonly FocusMode[] Order = [FocusMode.Spotlight, FocusMode.Ruler, FocusMode.Text, FocusMode.Element, FocusMode.ActiveWindow];

    public static RadioButton Create(FocusMode mode)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var icon = new ModeIcon { Mode = mode, Width = 18, Height = 18, Margin = new Thickness(0, 0, 8, 0) };
        icon.SetResourceReference(ModeIcon.ForegroundProperty, "AccentTextFillColorPrimaryBrush");
        row.Children.Add(icon);
        var name = WpfHost.Text($"mode.{mode}");
        name.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(name);

        var button = new RadioButton
        {
            Style = WpfHost.Style("ModeTileStyle"),
            Content = row,
            Tag = mode,
            Width = double.NaN,
            Margin = new Thickness(0, 0, 6, 6),
            Padding = new Thickness(0),
        };
        button.Localized(FrameworkElement.ToolTipProperty, $"mode.{mode}.short");
        // Nazwa przycisku dla czytników ekranu (i automatyzacji) z napisu w środku.
        System.Windows.Automation.AutomationProperties.SetLabeledBy(button, name);
        return button;
    }
}
