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
        var report = new StringBuilder();

        var monitors = Monitors.GetAll();
        var mon = Monitors.FromPoint(monitors, x, y);
        int w = (int)Math.Min(3000, mon.Bounds.Width), h = (int)Math.Min(1100, mon.Bounds.Height);
        int left = (int)Math.Clamp(x - w / 2.0, mon.Bounds.Left, mon.Bounds.Right - w);
        int top = (int)Math.Clamp(y - h / 2.0, mon.Bounds.Top, mon.Bounds.Bottom - h);
        var image = ScreenCapture.Capture(left, top, w, h)!;

        var ocr = new OcrService();
        report.AppendLine($"OCR: {ocr.Description}; dostępne: {OcrService.AvailableLanguages()}");
        var sw = Stopwatch.StartNew();
        var lines = ocr.Recognize(image);
        long first = sw.ElapsedMilliseconds;
        sw.Restart();
        lines = ocr.Recognize(image);
        report.AppendLine($"Zrzut {w}x{h} @({left},{top}); OCR: {first} ms (pierwszy), {sw.ElapsedMilliseconds} ms (kolejny); linii: {lines.Count}");

        var snap = TextLayout.Build(new RectD(left, top, left + w, top + h), lines, image.TileFingerprints(), image);
        report.AppendLine($"Akapitów: {snap.Paragraphs.Count}");
        for (int i = 0; i < snap.Paragraphs.Count; i++)
        {
            var p = snap.Paragraphs[i];
            var text = string.Join(' ', p.Words.Select(wd => wd.Text));
            report.AppendLine($"  [{i}] wiersze={p.Rows.Count} h={p.LineHeight:0} rect=({p.Rect.Left:0},{p.Rect.Top:0})-({p.Rect.Right:0},{p.Rect.Bottom:0}) „{(text.Length > 90 ? text[..90] + "…" : text)}”");
            for (int start = 0; start < p.Words.Count;)
            {
                var (s, e) = TextLayout.SentenceAround(p, start);
                report.AppendLine($"       zdanie: {string.Join(' ', p.Words.Skip(s).Take(e - s + 1).Select(wd => wd.Text))}");
                start = e + 1;
            }
        }

        var selections = new List<(TextUnit Unit, TextSelection? Sel, Color Color)>();
        foreach (var (unit, color) in new[] { (TextUnit.Paragraph, Color.Magenta), (TextUnit.Sentence, Color.Red), (TextUnit.Line, Color.Orange) })
        {
            var sel = TextLayout.SelectAt(snap, x, y, unit, 4);
            selections.Add((unit, sel, color));
            report.AppendLine($"{unit} pod ({x},{y}): " + (sel is null ? "brak" :
                $"{string.Join(" ", sel.Rects.Select(r => $"[{r.Left:0},{r.Top:0},{r.Right:0},{r.Bottom:0}]"))} „{sel.Text}”"));
            if (sel is not null)
            {
                var next = TextLayout.Step(snap, sel, +1, 4);
                report.AppendLine($"   → następny: {(next is null ? "brak (poza zrzutem)" : $"„{Shorten(next.Text)}”")}");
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
        bmp.Save(Path.Combine(outDir, "ocr-debug.png"), ImageFormat.Png);
        File.WriteAllText(Path.Combine(outDir, "ocr-debug.txt"), report.ToString(), new UTF8Encoding(false));
    }

    private static string Shorten(string s) => s.Length <= 80 ? s : s[..80] + "…";
}
