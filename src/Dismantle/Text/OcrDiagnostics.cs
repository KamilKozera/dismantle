using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Dismantle.Config;
using Dismantle.Core;

namespace Dismantle.Text;

/// <summary>
/// Diagnostyka rozpoznawania tekstu: <c>Dismantle.exe --ocr-debug X Y FOLDER</c>.
/// Robi zrzut wokół punktu (X, Y), rozpoznaje tekst i zapisuje obrazek z zaznaczonymi
/// liniami (niebieskie), akapitami (zielone) oraz linią / zdaniem / akapitem pod punktem.
/// </summary>
internal static class OcrDiagnostics
{
    public static void Run(string[] args)
    {
        int x = int.Parse(args[1]);
        int y = int.Parse(args[2]);
        string outDir = args.Length > 3 ? args[3] : Path.Combine(Path.GetTempPath(), "dismantle-ocr");
        Directory.CreateDirectory(outDir);

        var monitors = Monitors.GetAll();
        var mon = Monitors.FromPoint(monitors, x, y);
        int w = (int)Math.Min(3000, mon.Bounds.Width), h = (int)Math.Min(1100, mon.Bounds.Height);
        int left = (int)Math.Clamp(x - w / 2.0, mon.Bounds.Left, mon.Bounds.Right - w);
        int top = (int)Math.Clamp(y - h / 2.0, mon.Bounds.Top, mon.Bounds.Bottom - h);
        var image = ScreenCapture.Capture(left, top, w, h)!;

        // Opcjonalnie 5. argument: język OCR (np. "en-US"); domyślnie automatycznie.
        var ocr = new OcrService(args.Length > 4 ? args[4] : null, null);
        Analyze(image, ocr, x, y, outDir, "ocr-debug");
    }

    /// <summary>
    /// <c>Dismantle.exe --ocr-file OBRAZ|FOLDER WYNIKI [JĘZYK]</c> — to samo dla gotowych obrazków PNG
    /// (testy bez zrzutów ekranu). Punkt do zaznaczeń: środek największego akapitu.
    /// </summary>
    public static void RunFile(string[] args)
    {
        var input = args[1];
        string outDir = args[2];
        Directory.CreateDirectory(outDir);
        var ocr = new OcrService(args.Length > 3 ? args[3] : null, null);
        var files = Directory.Exists(input) ? Directory.GetFiles(input, "*.png").OrderBy(f => f).ToArray() : [input];
        foreach (var file in files)
        {
            using var src = new Bitmap(file);
            int w = src.Width, h = src.Height;
            var data = src.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            var pixels = new byte[w * h * 4];
            for (int row = 0; row < h; row++)
                Marshal.Copy(data.Scan0 + row * data.Stride, pixels, row * w * 4, w * 4);
            src.UnlockBits(data);
            var image = new CapturedImage { Left = 0, Top = 0, Width = w, Height = h, Pixels = pixels };

            var lines = TextTracker.RecognizeAdaptive(ocr, ref image, w / 2.0, h / 2.0, out int scale);
            var snap = TextLayout.Build(new RectD(image.Left, image.Top, image.Left + image.Width, image.Top + image.Height), lines, image.TileFingerprints(), image);
            var biggest = snap.Paragraphs.OrderByDescending(pp => pp.Words.Count).FirstOrDefault();
            int px = biggest is null ? w / 2 : (int)biggest.RowRect(Math.Min(1, biggest.Rows.Count - 1)).CenterX;
            int py = biggest is null ? h / 2 : (int)biggest.RowRect(Math.Min(1, biggest.Rows.Count - 1)).CenterY;
            Analyze(image, ocr, px, py, outDir, Path.GetFileNameWithoutExtension(file), scale);
            Console.WriteLine($"{file} (x{scale})");
        }
    }

    private static void Analyze(CapturedImage image, OcrService ocr, int x, int y, string outDir, string name, int scale = 1)
    {
        var report = new StringBuilder();
        int left = image.Left, top = image.Top, w = image.Width, h = image.Height;
        report.AppendLine($"OCR: {ocr.LanguageTag ?? "none"}; installed: {OcrService.AvailableLanguages()}");
        var sw = Stopwatch.StartNew();
        var lines = ocr.Recognize(image, scale);
        long first = sw.ElapsedMilliseconds;
        sw.Restart();
        lines = ocr.Recognize(image, scale);
        report.AppendLine($"Capture {w}x{h} @({left},{top}); OCR: {first} ms (first), {sw.ElapsedMilliseconds} ms (next); lines: {lines.Count}");

        var snap = TextLayout.Build(new RectD(left, top, left + w, top + h), lines, image.TileFingerprints(), image);
        report.AppendLine($"Scale: x{scale}; paragraphs: {snap.Paragraphs.Count}");
        for (int i = 0; i < snap.Paragraphs.Count; i++)
        {
            var p = snap.Paragraphs[i];
            var text = string.Join(' ', p.Words.Select(wd => wd.Text));
            report.AppendLine($"  [{i}] rows={p.Rows.Count} h={p.LineHeight:0} rect=({p.Rect.Left:0},{p.Rect.Top:0})-({p.Rect.Right:0},{p.Rect.Bottom:0}) „{(text.Length > 90 ? text[..90] + "…" : text)}”");
            for (int start = 0; start < p.Words.Count;)
            {
                var (s, e) = TextLayout.SentenceAround(p, start);
                report.AppendLine($"       sentence: {string.Join(' ', p.Words.Skip(s).Take(e - s + 1).Select(wd => wd.Text))}");
                start = e + 1;
            }
        }

        var selections = new List<(TextUnit Unit, TextSelection? Sel, Color Color)>();
        foreach (var (unit, color) in new[] { (TextUnit.Paragraph, Color.Magenta), (TextUnit.Sentence, Color.Red), (TextUnit.Line, Color.Orange) })
        {
            var sel = TextLayout.SelectAt(snap, x, y, unit, 4);
            selections.Add((unit, sel, color));
            report.AppendLine($"{unit} at ({x},{y}): " + (sel is null ? "none" :
                $"{string.Join(" ", sel.Rects.Select(r => $"[{r.Left:0},{r.Top:0},{r.Right:0},{r.Bottom:0}]"))} „{sel.Text}”"));
            if (sel is not null)
            {
                SaveDemo(image, sel, Path.Combine(outDir, $"{name}-demo-{unit.ToString().ToLowerInvariant()}.png"));
                var next = TextLayout.Step(snap, sel, +1, 4);
                report.AppendLine($"   → next: {(next is null ? "none (outside the capture)" : $"\"{Shorten(next.Text)}\"")}");
            }
        }

        // Obrazek z zaznaczeniami
        using var bmp = new Bitmap(w, h, PixelFormat.Format32bppRgb);
        var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        Marshal.Copy(image.Pixels, 0, data.Scan0, image.Pixels.Length);
        bmp.UnlockBits(data);
        using (var g = Graphics.FromImage(bmp))
        {
            RectangleF R(RectD r) => new((float)(r.Left - left), (float)(r.Top - top), (float)r.Width, (float)r.Height);
            using var linePen = new Pen(Color.FromArgb(160, 0, 120, 255), 1);
            using var paraPen = new Pen(Color.FromArgb(200, 0, 170, 0), 2);
            foreach (var l in snap.Lines) g.DrawRectangle(linePen, Rectangle.Round(R(l.Rect)));
            foreach (var p in snap.Paragraphs) g.DrawRectangle(paraPen, Rectangle.Round(R(p.Rect)));
            foreach (var (_, sel, color) in selections)
            {
                if (sel is null) continue;
                using var pen = new Pen(color, 3);
                foreach (var r in sel.Rects) g.DrawRectangle(pen, Rectangle.Round(R(r)));
            }
            g.DrawLine(Pens.Red, x - left - 10, y - top, x - left + 10, y - top);
            g.DrawLine(Pens.Red, x - left, y - top - 10, x - left, y - top + 10);
        }
        bmp.Save(Path.Combine(outDir, name + ".png"), ImageFormat.Png);
        File.WriteAllText(Path.Combine(outDir, name + ".txt"), report.ToString(), new UTF8Encoding(false));
    }

    /// <summary>
    /// Obrazek „jak to wygląda”: zrzut przyciemniony tak jak przez nakładkę (te same wzory co w shaderze),
    /// z jasnym zaznaczeniem. Przydaje się do dokumentacji i do oceny zaznaczeń na oko.
    /// </summary>
    private static void SaveDemo(CapturedImage image, TextSelection sel, string path)
    {
        int w = image.Width, h = image.Height;
        const double opacity = 0.74, radius = 10;
        double feather = sel.Unit == TextUnit.Sentence ? 4 : 14;
        var px = (byte[])image.Pixels.Clone();
        var rects = sel.Rects.Select(r => (L: r.Left - image.Left, T: r.Top - image.Top, R: r.Right - image.Left, B: r.Bottom - image.Top)).ToArray();
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                double d = 1e9;
                foreach (var r in rects)
                {
                    double hx = (r.R - r.L) / 2, hy = (r.B - r.T) / 2;
                    double rad = Math.Min(radius, Math.Min(hx, hy));
                    double qx = Math.Abs(x + 0.5 - (r.L + hx)) - hx + rad, qy = Math.Abs(y + 0.5 - (r.T + hy)) - hy + rad;
                    d = Math.Min(d, Math.Sqrt(Math.Max(qx, 0) * Math.Max(qx, 0) + Math.Max(qy, 0) * Math.Max(qy, 0)) + Math.Min(Math.Max(qx, qy), 0) - rad);
                }
                double t = Math.Clamp(d / feather, 0, 1);
                double keep = 1 - opacity * t * t * (3 - 2 * t);
                int i = (y * w + x) * 4;
                px[i] = (byte)(px[i] * keep);
                px[i + 1] = (byte)(px[i + 1] * keep);
                px[i + 2] = (byte)(px[i + 2] * keep);
            }
        }
        using var bmp = new Bitmap(w, h, PixelFormat.Format32bppRgb);
        var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        Marshal.Copy(px, 0, data.Scan0, px.Length);
        bmp.UnlockBits(data);
        bmp.Save(path, ImageFormat.Png);
    }

    private static string Shorten(string s) => s.Length <= 80 ? s : s[..80] + "…";
}
