using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Dismantle.UI;

/// <summary>Rysuje ikonę do zasobnika: ciemny kwadrat z jasnym "okienkiem".</summary>
internal static class IconFactory
{
    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);

    public static Icon Create(bool enabled, int size = 32)
    {
        using var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            float r = size * 0.22f;
            using var bg = RoundedRect(new RectangleF(0.5f, 0.5f, size - 1, size - 1), r);
            using var bgBrush = new SolidBrush(enabled ? Color.FromArgb(255, 22, 26, 34) : Color.FromArgb(255, 70, 72, 78));
            g.FillPath(bgBrush, bg);

            var hole = new RectangleF(size * 0.16f, size * 0.36f, size * 0.68f, size * 0.28f);
            using var holePath = RoundedRect(hole, size * 0.08f);
            using var holeBrush = new SolidBrush(enabled ? Color.FromArgb(255, 255, 214, 102) : Color.FromArgb(255, 160, 162, 168));
            g.FillPath(holeBrush, holePath);

            if (enabled)
            {
                using var pen = new Pen(Color.FromArgb(200, 90, 180, 255), Math.Max(1f, size / 24f));
                g.DrawPath(pen, holePath);
            }
        }

        var hIcon = bmp.GetHicon();
        try
        {
            using var tmp = Icon.FromHandle(hIcon);
            return (Icon)tmp.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    private static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        float d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
