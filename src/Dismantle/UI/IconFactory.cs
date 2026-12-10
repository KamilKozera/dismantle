using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace Dismantle.UI;

/// <summary>
/// Logo Dismantle "okno skupienia": na spokojnym, łupkowym tle dwie przygaszone linie tekstu i jasne okno
/// z linią w środku (to, na czym się skupiasz). Jedno źródło dla ikony w zasobniku, ikon okien i pliku
/// Assets/Dismantle.ico (`dismantle dev icon`). Wzór wektorowy: docs/brand/logo.svg (siatka 256 × 256).
/// Małe rozmiary (do 24 px) są rysowane osobno, równo z pikselami, żeby były ostre.
/// </summary>
internal static class IconFactory
{
    // Kolory marki (te same co w docs/brand/logo.svg).
    private static readonly Color BackgroundTop = Color.FromArgb(0x22, 0x30, 0x3B);
    private static readonly Color BackgroundBottom = Color.FromArgb(0x15, 0x1D, 0x25);
    private static readonly Color DimLine = Color.FromArgb(0x4C, 0x6A, 0x76);
    private static readonly Color DimLineSmall = Color.FromArgb(0x5E, 0x80, 0x8C);
    private static readonly Color Light = Color.FromArgb(0xFF, 0xF3, 0xD9);
    private static readonly Color Glow = Color.FromArgb(0xFF, 0xE3, 0xA3);
    private static readonly Color Ink = Color.FromArgb(0x22, 0x30, 0x3B);

    // Wyłączone: szare, ten sam kształt.
    private static readonly Color OffBackground = Color.FromArgb(0x3D, 0x4A, 0x4F);
    private static readonly Color OffLine = Color.FromArgb(0x7E, 0x8A, 0x8E);
    private static readonly Color OffLight = Color.FromArgb(0xA9, 0xB4, 0xB7);

    /// <summary>Rozmiary w pliku .ico.</summary>
    public static readonly int[] IcoSizes = [16, 20, 24, 32, 40, 48, 64, 128, 256];

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);

    /// <summary>Ikona (zasobnik, okna). Domyślnie w rozmiarze małej ikony systemu (16 px przy 100%, 20 px przy 125%).</summary>
    public static Icon Create(bool enabled, int size = 0)
    {
        if (size <= 0) size = Math.Max(16, System.Windows.Forms.SystemInformation.SmallIconSize.Width);
        using var bmp = Draw(size, enabled);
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

    /// <summary>Logo jako obraz z przezroczystym tłem.</summary>
    public static Bitmap Draw(int size, bool enabled = true)
    {
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.Transparent);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        if (size <= 24) DrawSmall(g, size, enabled);
        else DrawLarge(g, size, enabled);
        return bmp;
    }

    /// <summary>Plik .ico ze wszystkimi rozmiarami (PNG w środku, jak w nowoczesnych ikonach Windows).</summary>
    public static void WriteIco(string path)
    {
        var images = IcoSizes.Select(s =>
        {
            using var bmp = Draw(s);
            using var ms = new MemoryStream();
            bmp.Save(ms, ImageFormat.Png);
            return (Size: s, Data: ms.ToArray());
        }).ToList();

        using var file = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var w = new BinaryWriter(file);
        w.Write((short)0); // zarezerwowane
        w.Write((short)1); // typ: ikona
        w.Write((short)images.Count);
        int offset = 6 + 16 * images.Count;
        foreach (var (s, data) in images)
        {
            w.Write((byte)(s >= 256 ? 0 : s));
            w.Write((byte)(s >= 256 ? 0 : s));
            w.Write((byte)0); // paleta
            w.Write((byte)0);
            w.Write((short)1); // płaszczyzny
            w.Write((short)32); // bity na piksel
            w.Write(data.Length);
            w.Write(offset);
            offset += data.Length;
        }
        foreach (var (_, data) in images) w.Write(data);
    }

    // ---------------- Duże rozmiary: wzór z siatki 256 × 256 ----------------

    private static void DrawLarge(Graphics g, int size, bool enabled)
    {
        float k = size / 256f;
        RectangleF R(float x, float y, float w, float h) => new(x * k, y * k, w * k, h * k);

        using (var bg = RoundedRect(R(8, 8, 240, 240), 56 * k))
        {
            using Brush brush = enabled
                ? new LinearGradientBrush(R(8, 8, 240, 240), BackgroundTop, BackgroundBottom, LinearGradientMode.Vertical)
                : new SolidBrush(OffBackground);
            g.FillPath(brush, bg);
        }

        using (var pen = new Pen(enabled ? DimLine : OffLine, 14 * k) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            g.DrawLine(pen, 60 * k, 70 * k, 196 * k, 70 * k);
            g.DrawLine(pen, 60 * k, 186 * k, 164 * k, 186 * k);
        }

        var window = R(34, 98, 188, 60);
        if (enabled && size >= 48)
        {
            // Miękka poświata: okno narysowane w małej bitmapie i powiększone (dwusześcienne skalowanie rozmywa krawędzie).
            int small = Math.Max(12, size / 7);
            float ks = small / 256f;
            using var glow = new Bitmap(small, small, PixelFormat.Format32bppArgb);
            using (var gg = Graphics.FromImage(glow))
            {
                gg.SmoothingMode = SmoothingMode.AntiAlias;
                gg.PixelOffsetMode = PixelOffsetMode.HighQuality; // tak samo jak w dużym obrazie, inaczej poświata przesuwa się o pół piksela
                gg.Clear(Color.Transparent);
                using var shape = RoundedRect(new RectangleF(30 * ks, 94 * ks, 196 * ks, 68 * ks), 30 * ks);
                using var brush = new SolidBrush(Color.FromArgb(150, Glow));
                gg.FillPath(brush, shape);
            }
            var interpolation = g.InterpolationMode;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(glow, new RectangleF(0, 0, size, size));
            g.InterpolationMode = interpolation;
        }
        using (var path = RoundedRect(window, 26 * k))
        using (var brush = new SolidBrush(enabled ? Light : OffLight))
            g.FillPath(brush, path);

        if (enabled)
        {
            using var ink = new Pen(Color.FromArgb(191, Ink), 14 * k) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawLine(ink, 62 * k, 128 * k, 178 * k, 128 * k);
        }
    }

    // ---------------- Małe rozmiary: równo z pikselami ----------------

    private static void DrawSmall(Graphics g, int s, bool enabled)
    {
        using (var bg = RoundedRect(new RectangleF(0, 0, s, s), s * 0.22f))
        {
            using Brush brush = enabled
                ? new LinearGradientBrush(new RectangleF(0, 0, s, s), BackgroundTop, BackgroundBottom, LinearGradientMode.Vertical)
                : new SolidBrush(OffBackground);
            g.FillPath(brush, bg);
        }

        int x0 = (int)Math.Round(s * 0.13);
        int x1 = s - x0;
        int h = (int)Math.Round(s * 0.30);
        int y0 = (s - h) / 2;
        int t = Math.Max(1, (int)Math.Round(s / 16.0));
        int gap = Math.Max(1, (int)Math.Round(s * 0.09));

        var old = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.None;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        using (var dim = new SolidBrush(enabled ? DimLineSmall : OffLine))
        {
            g.FillRectangle(dim, x0 + 1, y0 - gap - t, x1 - x0 - 3, t);
            g.FillRectangle(dim, x0 + 1, y0 + h + gap, x1 - x0 - (int)Math.Round(s * 0.30), t);
        }
        g.SmoothingMode = old;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        using (var path = RoundedRect(new RectangleF(x0, y0, x1 - x0, h), h / 2f))
        using (var brush = new SolidBrush(enabled ? Light : OffLight))
            g.FillPath(brush, path);

        if (enabled)
        {
            g.SmoothingMode = SmoothingMode.None;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            using var ink = new SolidBrush(Color.FromArgb(200, Ink));
            int inset = Math.Max(2, (int)Math.Round(s * 0.14));
            g.FillRectangle(ink, x0 + inset, y0 + (h - t) / 2, x1 - x0 - inset * 2 - (int)Math.Round(s * 0.06), t);
            g.SmoothingMode = old;
        }
    }

    private static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        radius = Math.Min(radius, Math.Min(r.Width, r.Height) / 2);
        float d = radius * 2;
        var path = new GraphicsPath();
        if (d <= 0)
        {
            path.AddRectangle(r);
            return path;
        }
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
