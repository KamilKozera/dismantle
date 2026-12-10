using System.Windows;
using System.Windows.Controls;
using Dismantle.Localization;

namespace Dismantle.UI.Controls;

/// <summary>
/// Skróty narysowane jak klawisze: [Prawy Ctrl] + [M].
/// Części: nazwy klawiszy; "+" i "/" to separatory; "@wheel", "@drag", "@click" - akcje myszy.
/// </summary>
public static class KeyVisual
{
    public static FrameworkElement Combo(params string[] parts)
    {
        var panel = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        bool needPlus = false;
        foreach (var part in parts)
        {
            if (part is "+" or "/")
            {
                panel.Children.Add(Separator(part));
                needPlus = false;
                continue;
            }
            if (part.StartsWith('~'))
            {
                // Zwykły tekst obok klawiszy, np. „(przytrzymaj)”.
                var note = Separator(part[1..]);
                note.Margin = new Thickness(8, 0, 0, 0);
                panel.Children.Add(note);
                needPlus = false;
                continue;
            }
            if (needPlus) panel.Children.Add(Separator("+"));
            panel.Children.Add(Key(part));
            needPlus = true;
        }
        return panel;
    }

    public static Border Key(string text)
    {
        FrameworkElement content;
        string? mouse = text switch
        {
            "@wheel" => Loc.T("key.wheel"),
            "@drag" => Loc.T("key.drag"),
            "@click" => Loc.T("key.click"),
            _ => null,
        };
        if (mouse is not null)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new TextBlock { Style = WpfHost.Style("IconText"), Text = Core.Glyphs.Mouse, FontSize = 13, Margin = new Thickness(0, 0, 6, 0) });
            row.Children.Add(new TextBlock { Text = mouse, FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            content = row;
        }
        else
        {
            content = new TextBlock
            {
                Text = text,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
        }
        return new Border { Style = WpfHost.Style("KeycapStyle"), Child = content, Margin = new Thickness(0, 2, 0, 2) };
    }

    private static TextBlock Separator(string text)
    {
        var tb = new TextBlock { Text = text, Margin = new Thickness(6, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        tb.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        return tb;
    }
}
