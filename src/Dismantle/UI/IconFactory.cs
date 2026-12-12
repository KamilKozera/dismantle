using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace Dismantle.UI;

/// <summary>
/// Logo Dismantle "linie": pięć linii akapitu na ciemnym kafelku, jasna jest tylko środkowa (to, co czytasz;
/// reszta jest przygaszona). Jedno źródło dla ikony w zasobniku, ikon okien, nagłówka menu i pliku
/// Assets/Dismantle.ico (`dismantle dev icon`). Wzór: docs/brand/logo.svg i logo-off.svg (siatka 256 × 256).
/// Rozmiary 16-40 px mają osobne projekty pikselowe (docs/brand/small/*.svg): płaskie kolory, krawędzie równo
/// z pikselami, a do 24 px trzy linie zamiast pięciu, żeby ikona była ostra.
/// Wyłączone przyciemnianie: ten sam kształt w szarościach.
/// </summary>
internal static class IconFactory
{
    /// <summary>Kolory dużego logo (gradienty jak w logo.svg).</summary>
    private sealed record LargePalette(
        Color TileCenter, Color TileEdge, Color DimFrom, Color DimTo,
        Color LitEdge, Color LitMiddle, Color LitStroke, Color Glow, int GlowAlpha);

    private static readonly LargePalette LargeOn = new(
        TileCenter: Rgb(0x26313B), TileEdge: Rgb(0x161C23), DimFrom: Rgb(0x4A4F6C), DimTo: Rgb(0x5B7F87),
        LitEdge: Rgb(0xF1B07A), LitMiddle: Rgb(0xFCE49E), LitStroke: Rgb(0xFFEBC4), Glow: Rgb(0xF6C27E), GlowAlpha: 140);

    private static readonly LargePalette LargeOff = new(
        TileCenter: Rgb(0x46525A), TileEdge: Rgb(0x3D4A4F), DimFrom: Rgb(0x5E686C), DimTo: Rgb(0x687377),
        LitEdge: Rgb(0xA9B4B7), LitMiddle: Rgb(0xC4CCCE), LitStroke: Rgb(0xCDD4D6), Glow: Rgb(0xA9B4B7), GlowAlpha: 51);

    // Obrys przygaszonych linii: #A9BDCB z kryciem 0,45 (tak samo włączone i wyłączone).
    private static readonly Color DimStroke = Color.FromArgb(115, 0xA9, 0xBD, 0xCB);

    // Kafelek i linie na siatce 256 × 256 (logo.svg). Linie to "pigułki": promień = połowa wysokości.
    private static readonly RectangleF Tile = new(8, 8, 240, 240);
    private const float TileRadius = 60, StrokeWidth = 1.6f;
    private static readonly RectangleF[] DimLines =
    [
        new(77, 56.5f, 87, 21), new(94, 87, 98, 21), new(64, 148, 98, 21), new(92, 178.5f, 87, 21),
    ];
    private static readonly RectangleF LitLine = new(51, 117.5f, 154, 21);

    /// <summary>Projekt pikselowy małego rozmiaru: przygaszone linie i jasna linia (docs/brand/small).</summary>
    private sealed record SmallDesign(int Size, RectangleF[] Dim, RectangleF Lit);

    private static readonly SmallDesign[] SmallDesigns =
    [
        new(16, [new(5, 3, 6, 2), new(4, 11, 7, 2)], new(2, 7, 12, 2)),
        new(20, [new(6, 3, 7, 3), new(5, 15, 8, 3)], new(3, 9, 14, 3)),
        new(22, [new(7, 4, 8, 3), new(6, 16, 9, 3)], new(3, 10, 16, 3)),
        new(24, [new(7, 3, 9, 4), new(6, 17, 10, 4)], new(4, 10, 16, 4)),
        new(26, [new(8, 2, 9, 3), new(10, 7, 10, 3), new(6, 17, 10, 3), new(9, 22, 9, 3)], new(5, 12, 16, 3)),
        new(32, [new(10, 3, 10, 3), new(12, 9, 12, 3), new(8, 21, 12, 3), new(12, 27, 10, 3)], new(6, 15, 20, 3)),
        new(40, [new(12, 4, 14, 4), new(15, 11, 15, 4), new(10, 25, 15, 4), new(14, 32, 14, 4)], new(8, 18, 24, 4)),
    ];

    // Płaskie kolory małych rozmiarów: kafelek, przygaszone linie, jasna linia.
    private static readonly (Color Tile, Color Dim, Color Lit) SmallOn = (Rgb(0x1E2730), Rgb(0x5A7480), Rgb(0xF8D592));
    private static readonly (Color Tile, Color Dim, Color Lit) SmallOff = (Rgb(0x3D4A4F), Rgb(0x6B7478), Rgb(0xAEB6B9));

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
        if (size <= SmallDesigns[^1].Size) DrawSmall(g, size, enabled);
        else DrawLarge(g, size, enabled);
        return bmp;
    }

    /// <summary>
    /// Logo do obrazka WPF o rozmiarze <paramref name="dips"/> × <paramref name="dips"/> DIP, narysowane od razu
    /// w pikselach ekranu (przy skali 100% obrazek 26 DIP dostaje projekt 26 px). Pomniejszanie dużego logo
    /// zlewało linie w paski.
    /// </summary>
    public static System.Windows.Media.Imaging.BitmapSource ForWpf(int dips, double dpiScale)
    {
        int px = Math.Max(16, (int)Math.Round(dips * Math.Max(1, dpiScale)));
        using var bmp = Draw(px);
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        ms.Position = 0;
        return System.Windows.Media.Imaging.BitmapFrame.Create(ms,
            System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
    }

    /// <summary>
    /// Ikona okna WPF ze wszystkimi rozmiarami .ico: Windows bierze z niej ostrą ikonę 16 px na pasek tytułu
    /// i większą na pasek zadań, zamiast zmniejszać jedną dużą.
    /// </summary>
    public static System.Windows.Media.ImageSource WindowIcon()
    {
        using var ms = new MemoryStream();
        WriteIco(ms);
        ms.Position = 0;
        return System.Windows.Media.Imaging.BitmapFrame.Create(ms,
            System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
    }

    /// <summary>Plik .ico ze wszystkimi rozmiarami (PNG w środku, jak w nowoczesnych ikonach Windows).</summary>
    public static void WriteIco(string path)
    {
        using var file = new FileStream(path, FileMode.Create, FileAccess.Write);
        WriteIco(file);
    }

    private static void WriteIco(Stream output)
    {
        var images = IcoSizes.Select(s =>
        {
            using var bmp = Draw(s);
            using var ms = new MemoryStream();
            bmp.Save(ms, ImageFormat.Png);
            return (Size: s, Data: ms.ToArray());
        }).ToList();

        using var w = new BinaryWriter(output, System.Text.Encoding.UTF8, leaveOpen: true);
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
        var p = enabled ? LargeOn : LargeOff;
        using var tile = ModeIcons.RoundedRect(Scale(Tile, k), TileRadius * k);

        // Tło: gradient promienisty jak radialGradient w logo.svg (środek 128, 128, promień 170).
        using (var circle = new GraphicsPath())
        {
            circle.AddEllipse((128 - 170) * k, (128 - 170) * k, 340 * k, 340 * k);
            using var bg = new PathGradientBrush(circle)
            {
                CenterPoint = new PointF(128 * k, 128 * k),
                CenterColor = p.TileCenter,
                SurroundColors = [p.TileEdge],
            };
            g.FillPath(bg, tile);
        }

        var state = g.Save();
        g.SetClip(tile);

        // Przygaszone linie: gradient z lewego górnego rogu do (1; 0,35) prostokąta linii i półprzezroczysty obrys.
        using (var stroke = new Pen(DimStroke, StrokeWidth * k))
        {
            foreach (var line in DimLines)
            {
                var r = Scale(line, k);
                using var path = ModeIcons.RoundedRect(r, r.Height / 2);
                using var fill = new LinearGradientBrush(new PointF(r.Left, r.Top), new PointF(r.Right, r.Top + 0.35f * r.Height), p.DimFrom, p.DimTo)
                {
                    WrapMode = WrapMode.TileFlipX, // rogi tuż za końcem gradientu dostają kolor brzegu, a nie początku
                };
                g.FillPath(fill, path);
                g.DrawPath(stroke, path);
            }
        }

        if (size >= 48) DrawGlow(g, size, p);

        // Jasna linia: ciepłe brzegi, jaśniejszy środek (gradient wzdłuż linii) i jasny obrys.
        var lit = Scale(LitLine, k);
        using (var path = ModeIcons.RoundedRect(lit, lit.Height / 2))
        {
            using var fill = new LinearGradientBrush(new PointF(lit.Left, 0), new PointF(lit.Right, 0), p.LitEdge, p.LitEdge)
            {
                InterpolationColors = new ColorBlend { Colors = [p.LitEdge, p.LitMiddle, p.LitEdge], Positions = [0f, 0.5f, 1f] },
                WrapMode = WrapMode.TileFlipX,
            };
            g.FillPath(fill, path);
            using var pen = new Pen(p.LitStroke, StrokeWidth * k);
            g.DrawPath(pen, path);
        }
        g.Restore(state);
    }

    /// <summary>
    /// Miękka poświata jasnej linii (feGaussianBlur w logo.svg): linia narysowana w małej bitmapie i powiększona
    /// dwusześciennie, co rozmywa krawędzie.
    /// </summary>
    private static void DrawGlow(Graphics g, int size, LargePalette p)
    {
        int small = Math.Max(10, size / 10);
        float ks = small / 256f;
        using var glow = new Bitmap(small, small, PixelFormat.Format32bppArgb);
        using (var gg = Graphics.FromImage(glow))
        {
            gg.SmoothingMode = SmoothingMode.AntiAlias;
            gg.PixelOffsetMode = PixelOffsetMode.HighQuality; // tak samo jak w dużym obrazie, inaczej poświata przesuwa się o pół piksela
            gg.Clear(Color.Transparent);
            var r = Scale(LitLine, ks);
            using var path = ModeIcons.RoundedRect(r, r.Height / 2);
            using var brush = new SolidBrush(Color.FromArgb(p.GlowAlpha, p.Glow));
            gg.FillPath(brush, path);
        }
        var interpolation = g.InterpolationMode;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.DrawImage(glow, new RectangleF(0, 0, size, size));
        g.InterpolationMode = interpolation;
    }

    // ---------------- Małe rozmiary: projekty pikselowe ----------------

    private static void DrawSmall(Graphics g, int s, bool enabled)
    {
        var (tileColor, dimColor, litColor) = enabled ? SmallOn : SmallOff;
        using var tile = ModeIcons.RoundedRect(new RectangleF(0, 0, s, s), s * 0.25f);
        using (var bg = new SolidBrush(tileColor))
            g.FillPath(bg, tile);

        // Największy projekt, który się mieści. Gdy ikona jest większa od projektu (np. 28 px przy skali 175%),
        // linie zostają w swoim rozmiarze i stoją na środku, żeby nie rozmyło ich skalowanie.
        var design = SmallDesigns.LastOrDefault(d => d.Size <= s) ?? SmallDesigns[0];
        var state = g.Save();
        if (s < design.Size) g.ScaleTransform(s / (float)design.Size, s / (float)design.Size);
        else g.TranslateTransform(MathF.Floor((s - design.Size) / 2f), MathF.Floor((s - design.Size) / 2f));
        using (var dim = new SolidBrush(dimColor))
        {
            foreach (var line in design.Dim) FillPill(g, dim, line);
        }
        using (var lit = new SolidBrush(litColor))
            FillPill(g, lit, design.Lit);
        g.Restore(state);
    }

    private static void FillPill(Graphics g, Brush brush, RectangleF r)
    {
        using var path = ModeIcons.RoundedRect(r, r.Height / 2);
        g.FillPath(brush, path);
    }

    private static RectangleF Scale(RectangleF r, float k) => new(r.X * k, r.Y * k, r.Width * k, r.Height * k);

    private static Color Rgb(int rgb) => Color.FromArgb((rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);
}
