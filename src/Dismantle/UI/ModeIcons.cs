using System.Drawing;
using System.Drawing.Drawing2D;
using Dismantle.Config;

namespace Dismantle.UI;

/// <summary>Kształt ikony trybu na siatce 20×20 (wspólny dla WinForms i WPF).</summary>
internal readonly record struct IconShape(bool IsLine, float X, float Y, float W, float H, float Radius, bool Fill, float Stroke);

/// <summary>
/// Proste, czytelne ikony trybów: ciemna ramka "ekranu" i jasny fragment w kształcie tego,
/// co dany tryb rozjaśnia (prostokąt, pas, linia tekstu, element, okno).
/// </summary>
internal static class ModeIcons
{
    public static IReadOnlyList<IconShape> For(FocusMode mode) => mode switch
    {
        FocusMode.Spotlight =>
        [
            new(false, 1.5f, 1.5f, 17, 17, 4, false, 1.5f),
            new(false, 5, 7, 10, 6, 2, true, 0),
        ],
        FocusMode.Ruler =>
        [
            new(false, 1.5f, 1.5f, 17, 17, 4, false, 1.5f),
            new(false, 1.5f, 8, 17, 4.5f, 1, true, 0),
        ],
        FocusMode.Text =>
        [
            new(true, 4, 5, 12, 0, 0, false, 1.6f),
            new(false, 2.5f, 8, 15, 4, 1.5f, true, 0),
            new(true, 4, 15, 8, 0, 0, false, 1.6f),
        ],
        FocusMode.Element =>
        [
            new(true, 2, 2, 4, 0, 0, false, 1.6f), new(true, 2, 2, 0, 4, 0, false, 1.6f),
            new(true, 14, 2, 4, 0, 0, false, 1.6f), new(true, 18, 2, 0, 4, 0, false, 1.6f),
            new(true, 2, 18, 4, 0, 0, false, 1.6f), new(true, 2, 14, 0, 4, 0, false, 1.6f),
            new(true, 14, 18, 4, 0, 0, false, 1.6f), new(true, 18, 14, 0, 4, 0, false, 1.6f),
            new(false, 6, 6, 8, 8, 1.5f, true, 0),
        ],
        _ =>
        [
            new(false, 1.5f, 3, 17, 14, 2.5f, false, 1.5f),
            new(false, 1.5f, 3, 17, 4.5f, 2.5f, true, 0),
        ],
    };

    /// <summary>Narysuj ikonę trybu w prostokącie (GDI+).</summary>
    public static void Draw(Graphics g, FocusMode mode, RectangleF bounds, Color color)
    {
        var state = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float scale = Math.Min(bounds.Width, bounds.Height) / 20f;
        g.TranslateTransform(bounds.X + (bounds.Width - 20 * scale) / 2, bounds.Y + (bounds.Height - 20 * scale) / 2);
        g.ScaleTransform(scale, scale);
        using var brush = new SolidBrush(color);
        foreach (var s in For(mode))
        {
            if (s.IsLine)
            {
                using var pen = new Pen(color, s.Stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawLine(pen, s.X, s.Y, s.X + s.W, s.Y + s.H);
                continue;
            }
            using var path = RoundedRect(new RectangleF(s.X, s.Y, s.W, s.H), s.Radius);
            if (s.Fill) g.FillPath(brush, path);
            else
            {
                using var pen = new Pen(color, s.Stroke);
                g.DrawPath(pen, path);
            }
        }
        g.Restore(state);
    }

    public static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        if (radius <= 0.01f)
        {
            path.AddRectangle(r);
            return path;
        }
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
