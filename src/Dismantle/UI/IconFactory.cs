using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace Dismantle.UI;

/// <summary>
/// Logo Dismantle "strumień": na spokojnym, łupkowym tle jedna łagodna wstęga ciepłego światła, która wyłania
/// się z ciemności i w niej gaśnie (to, na czym się skupiasz; reszta jest przygaszona). Jedno źródło dla ikony
/// w zasobniku, ikon okien i pliku Assets/Dismantle.ico (`dismantle dev icon`). Wzór wektorowy:
/// docs/brand/logo.svg (siatka 256 × 256). Małe rozmiary (do 24 px) są rysowane osobno: wstęga przez całą
/// szerokość, poziome końce równo z pikselami, bez poświaty, żeby były ostre.
/// </summary>
internal static class IconFactory
{
    // Kolory marki (te same co w docs/brand/logo.svg).
    private static readonly Color Background = Color.FromArgb(0x22, 0x30, 0x3C);
    private static readonly Color Light = Color.FromArgb(0xF7, 0xEB, 0xD3);

    // Wyłączone: szare, ten sam kształt.
    private static readonly Color OffBackground = Color.FromArgb(0x3D, 0x4A, 0x4F);
    private static readonly Color OffLight = Color.FromArgb(0xA9, 0xB4, 0xB7);

    // Wstęga na siatce 256 × 256: krzywa Béziera z poziomymi końcami (jak path w logo.svg).
    private static readonly PointF[] Ribbon = [new(8, 146), new(92, 146), new(164, 112), new(248, 112)];
    private const float RibbonWidth = 28, GlowWidth = 58;

    // Część długości, na której wstęga wyłania się z ciemności (z każdej strony).
    private const float Fade = 0.28f, FadeSmall = 0.18f;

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
        using var tile = ModeIcons.RoundedRect(new RectangleF(8 * k, 8 * k, 240 * k, 240 * k), 60 * k);
        using (var bg = new SolidBrush(enabled ? Background : OffBackground))
            g.FillPath(bg, tile);

        var state = g.Save();
        g.SetClip(tile);
        var points = Ribbon.Select(p => new PointF(p.X * k, p.Y * k)).ToArray();
        if (enabled && size >= 48)
        {
            // Miękka poświata: szeroka wstęga narysowana w małej bitmapie i powiększona (dwusześcienne skalowanie
            // rozmywa krawędzie, jak feGaussianBlur w logo.svg).
            int small = Math.Max(12, size / 7);
            float ks = small / 256f;
            using var glow = new Bitmap(small, small, PixelFormat.Format32bppArgb);
            using (var gg = Graphics.FromImage(glow))
            {
                gg.SmoothingMode = SmoothingMode.AntiAlias;
                gg.PixelOffsetMode = PixelOffsetMode.HighQuality; // tak samo jak w dużym obrazie, inaczej poświata przesuwa się o pół piksela
                gg.Clear(Color.Transparent);
                DrawRibbon(gg, Ribbon.Select(p => new PointF(p.X * ks, p.Y * ks)).ToArray(), GlowWidth * ks, Light, 90, Fade);
            }
            var interpolation = g.InterpolationMode;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(glow, new RectangleF(0, 0, size, size));
            g.InterpolationMode = interpolation;
        }
        DrawRibbon(g, points, RibbonWidth * k, enabled ? Light : OffLight, 255, Fade);
        g.Restore(state);
    }

    // ---------------- Małe rozmiary: równo z pikselami ----------------

    private static void DrawSmall(Graphics g, int s, bool enabled)
    {
        using var tile = ModeIcons.RoundedRect(new RectangleF(0, 0, s, s), s * 0.25f);
        using (var bg = new SolidBrush(enabled ? Background : OffBackground))
            g.FillPath(bg, tile);

        // Bez marginesu siatki 256 (8 px): wstęga przez całą szerokość. Grubość w całych pikselach, a środek
        // poziomych końców tak, żeby krawędzie wypadały na granicy pikseli (parzysta grubość: środek na
        // całym pikselu, nieparzysta: na połowie).
        int width = s <= 20 ? 2 : 3;
        float Snap(float y) => width % 2 == 0 ? MathF.Round(y) : MathF.Floor(y) + 0.5f;
        float left = Snap(s * (146 - 8) / 240f), right = Snap(s * (112 - 8) / 240f);
        float bend = s * 0.35f;
        PointF[] points = [new(0, left), new(bend, left), new(s - bend, right), new(s, right)];

        var state = g.Save();
        g.SetClip(tile);
        DrawRibbon(g, points, width, enabled ? Light : OffLight, 255, FadeSmall);
        g.Restore(state);
    }

    /// <summary>Wstęga: krzywa z logo, która od lewej wyłania się z ciemności, a po prawej w niej gaśnie.</summary>
    private static void DrawRibbon(Graphics g, PointF[] p, float width, Color color, int alpha, float fade)
    {
        var span = new RectangleF(p[0].X, 0, p[3].X - p[0].X, 1);
        using var brush = new LinearGradientBrush(span, Color.Transparent, Color.Transparent, LinearGradientMode.Horizontal)
        {
            InterpolationColors = new ColorBlend
            {
                Colors = [Color.FromArgb(0, color), Color.FromArgb(alpha, color), Color.FromArgb(alpha, color), Color.FromArgb(0, color)],
                Positions = [0f, fade, 1f - fade, 1f],
            },
            WrapMode = WrapMode.TileFlipX, // poza wstęgą i tak jest przezroczysto (końce gasną do zera)
        };
        using var pen = new Pen(brush, width) { StartCap = LineCap.Flat, EndCap = LineCap.Flat };
        g.DrawBezier(pen, p[0], p[1], p[2], p[3]);
    }
}
