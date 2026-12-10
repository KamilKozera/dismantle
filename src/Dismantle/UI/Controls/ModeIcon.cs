using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using Dismantle.Config;

namespace Dismantle.UI.Controls;

/// <summary>Ikona trybu (te same kształty co w menu w zasobniku i w podpowiedziach), rysowana kolorem tekstu.</summary>
public sealed class ModeIcon : FrameworkElement
{
    public static readonly DependencyProperty ModeProperty = DependencyProperty.Register(
        nameof(Mode), typeof(FocusMode), typeof(ModeIcon),
        new FrameworkPropertyMetadata(FocusMode.Spotlight, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(
        typeof(ModeIcon),
        new FrameworkPropertyMetadata(SystemColors.ControlTextBrush, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));

    public ModeIcon()
    {
        Width = 20;
        Height = 20;
        SnapsToDevicePixels = true;
    }

    public FocusMode Mode { get => (FocusMode)GetValue(ModeProperty); set => SetValue(ModeProperty, value); }
    public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        double size = Math.Min(ActualWidth, ActualHeight);
        if (size <= 0) return;
        double k = size / 20;
        double ox = (ActualWidth - size) / 2, oy = (ActualHeight - size) / 2;
        var brush = Foreground;

        foreach (var s in ModeIcons.For(Mode))
        {
            if (s.IsLine)
            {
                var pen = new Pen(brush, s.Stroke * k) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                dc.DrawLine(pen, new Point(ox + s.X * k, oy + s.Y * k), new Point(ox + (s.X + s.W) * k, oy + (s.Y + s.H) * k));
                continue;
            }
            var rect = new Rect(ox + s.X * k, oy + s.Y * k, s.W * k, s.H * k);
            double r = s.Radius * k;
            if (s.Fill) dc.DrawRoundedRectangle(brush, null, rect, r, r);
            else dc.DrawRoundedRectangle(null, new Pen(brush, s.Stroke * k), rect, r, r);
        }
    }
}
