using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Dismantle.Config;
using Dismantle.Core;
using Dismantle.Diagnostics;

namespace Dismantle.Text;

/// <summary>
/// Diagnostyka rozpoznawania tekstu (komendy `dismantle ocr at` i `dismantle ocr file`): zrzut ekranu wokół punktu
/// albo gotowe obrazki → OCR → linie, akapity, zdania i zaznaczenie pod punktem - jako raport (JSON w CLI),
/// a z --out także pliki: raport .txt, obraz z ramkami (.png) i podglądy przyciemnienia (-demo-*.png).
/// </summary>
internal static class OcrDiagnostics
{
    private static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff"];

    /// <summary>Zrzut ekranu wokół (x, y) - dokładnie tak jak w trybie tekstu - i analiza.</summary>
    public static object AtPoint(int x, int y, string? outDir, string? language)
    {
        var monitors = Monitors.GetAll();
        if (!monitors.Any(m => x >= m.Bounds.Left && x < m.Bounds.Right && y >= m.Bounds.Top && y < m.Bounds.Bottom))
            throw Fail.Because(ErrorCodes.InvalidArgument, $"Point ({x}, {y}) is not on any monitor.",
                hint: "Coordinates are physical screen pixels; `dismantle monitors` shows the monitor bounds.",
                data: new { x, y, monitors = monitors.Select(m => $"{m.Bounds.Left:0},{m.Bounds.Top:0},{m.Bounds.Right:0},{m.Bounds.Bottom:0}").ToArray() });
        var mon = Monitors.FromPoint(monitors, x, y);
        int w = (int)Math.Min(3000, mon.Bounds.Width), h = (int)Math.Min(1100, mon.Bounds.Height);
        int left = (int)Math.Clamp(x - w / 2.0, mon.Bounds.Left, mon.Bounds.Right - w);
        int top = (int)Math.Clamp(y - h / 2.0, mon.Bounds.Top, mon.Bounds.Bottom - h);
        var image = ScreenCapture.Capture(left, top, w, h)
                    ?? throw Fail.Because(ErrorCodes.CaptureFailed, $"Capturing {w}x{h} at ({left}, {top}) failed.", data: new { left, top, w, h });
        var ocr = Engine(language);
        return Analyze(image, ocr, x, y, outDir, "ocr-at", "screen");
    }

    /// <summary>Gotowe obrazki (plik albo folder) - testy bez zrzutów ekranu. Punkt: środek największego akapitu.</summary>
    public static object FromFiles(string input, string? outDir, string? language)
    {
        var full = Path.GetFullPath(input);
        string[] files;
        if (Directory.Exists(full))
            files = Directory.GetFiles(full).Where(f => ImageExtensions.Contains(Path.GetExtension(f).ToLowerInvariant())).OrderBy(f => f).ToArray();
        else if (File.Exists(full))
            files = [full];
        else
            throw Fail.Because(ErrorCodes.NotFound, $"No such file or folder: {full}", data: new { input });
        if (files.Length == 0)
            throw Fail.Because(ErrorCodes.NotFound, $"The folder {full} contains no images ({string.Join(", ", ImageExtensions)}).");

        var ocr = Engine(language);
        var reports = new List<object>();
        foreach (var file in files)
        {
            var image = Load(file);
            var probe = image;
            var lines = TextTracker.RecognizeAdaptive(ocr, ref probe, image.Width / 2.0, image.Height / 2.0, out int scale);
            var snap = TextLayout.Build(new RectD(probe.Left, probe.Top, probe.Left + probe.Width, probe.Top + probe.Height), lines, probe.TileFingerprints(), probe);
            var biggest = snap.Paragraphs.OrderByDescending(p => p.Words.Count).FirstOrDefault();
            int px = biggest is null ? probe.Left + probe.Width / 2 : (int)biggest.RowRect(Math.Min(1, biggest.Rows.Count - 1)).CenterX;
            int py = biggest is null ? probe.Top + probe.Height / 2 : (int)biggest.RowRect(Math.Min(1, biggest.Rows.Count - 1)).CenterY;
            reports.Add(Analyze(probe, ocr, px, py, outDir, Path.GetFileNameWithoutExtension(file), file, scale));
        }
        return new { language = ocr.LanguageTag, files = reports };
    }

    /// <summary>
    /// Te same dane wejściowe co w aplikacji (TextTracker): --lang albo ocrLanguage z ustawień, a przy „auto”
    /// język interfejsu z ustawień, potem języki profilu Windows.
    /// </summary>
    internal static (string? Preferred, string Ui) LanguageInputs(string? requested)
    {
        AppConfig? cfg = null;
        try
        {
            if (File.Exists(Util.AppPaths.Config)) cfg = ConfigStore.ParseText(File.ReadAllText(Util.AppPaths.Config));
        }
        catch (Exception ex)
        {
            Diag.Expected(ex, LogCat.Ocr, "reading config.json for the OCR language (defaults used)");
        }
        return (requested ?? cfg?.OcrLanguage, Localization.Loc.Resolve(cfg?.Language));
    }

    private static OcrService Engine(string? language)
    {
        var (preferred, ui) = LanguageInputs(language);
        var ocr = new OcrService(preferred, ui);
        if (!ocr.Available)
            throw Fail.Because(ErrorCodes.OcrUnavailable,
                language is null ? "No OCR language is installed in Windows." : $"OCR language \"{language}\" is not installed.",
                data: new { requested = language, installed = OcrService.AvailableLanguages() });
        return ocr;
    }

    private static CapturedImage Load(string file)
    {
        try
        {
            using var src = new Bitmap(file);
            int w = src.Width, h = src.Height;
            var data = src.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            var pixels = new byte[w * h * 4];
            for (int row = 0; row < h; row++)
                Marshal.Copy(data.Scan0 + row * data.Stride, pixels, row * w * 4, w * 4);
            src.UnlockBits(data);
            return new CapturedImage { Left = 0, Top = 0, Width = w, Height = h, Pixels = pixels };
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or ExternalException or OutOfMemoryException)
        {
            throw Fail.Because(ErrorCodes.ImageLoadFailed, $"{Path.GetFileName(file)} could not be loaded as an image: {ex.Message}", data: new { file }, cause: ex);
        }
    }

    private static object Analyze(CapturedImage image, OcrService ocr, int x, int y, string? outDir, string name, string source, int scale = 1)
    {
        int left = image.Left, top = image.Top, w = image.Width, h = image.Height;
        var sw = Stopwatch.StartNew();
        var lines = ocr.Recognize(image, scale);
        double ocrMs = sw.Elapsed.TotalMilliseconds;
        var snap = TextLayout.Build(new RectD(left, top, left + w, top + h), lines, image.TileFingerprints(), image);

        var paragraphs = snap.Paragraphs.Select((p, i) =>
        {
            var sentences = new List<string>();
            for (int start = 0; start < p.Words.Count;)
            {
                var (s, e) = TextLayout.SentenceAround(p, start);
                sentences.Add(string.Join(' ', p.Words.Skip(s).Take(e - s + 1).Select(wd => wd.Text)));
                start = e + 1;
            }
            return new
            {
                index = i,
                rows = p.Rows.Count,
                lineHeight = Math.Round(p.LineHeight, 1),
                rect = Rect(p.Rect),
                text = string.Join(' ', p.Words.Select(wd => wd.Text)),
                sentences,
            };
        }).ToList();

        var selections = new Dictionary<string, object?>();
        var drawn = new List<(TextSelection Sel, Color Color)>();
        var outputs = new List<string>();
        if (outDir is not null) Directory.CreateDirectory(outDir);
        foreach (var (unit, color) in new[] { (TextUnit.Paragraph, Color.Magenta), (TextUnit.Sentence, Color.Red), (TextUnit.Line, Color.Orange) })
        {
            var sel = TextLayout.SelectAt(snap, x, y, unit, 4);
            if (sel is null)
            {
                selections[FieldDef.Camel(unit.ToString())] = null;
                continue;
            }
            drawn.Add((sel, color));
            var next = TextLayout.Step(snap, sel, +1, 4);
            selections[FieldDef.Camel(unit.ToString())] = new
            {
                text = sel.Text,
                rects = sel.Rects.Select(Rect).ToArray(),
                next = next?.Text,
            };
            if (outDir is not null)
            {
                var demo = Path.Combine(outDir, $"{name}-demo-{unit.ToString().ToLowerInvariant()}.png");
                SaveDemo(image, sel, demo);
                outputs.Add(demo);
            }
        }

        var report = new
        {
            source,
            image = $"{w}x{h} at {left},{top}",
            language = ocr.LanguageTag,
            scale,
            ocrMs = Math.Round(ocrMs, 1),
            lines = lines.Count,
            point = $"{x},{y}",
            paragraphs,
            selections,
            outputs,
        };

        if (outDir is not null)
        {
            var png = Path.Combine(outDir, name + ".png");
            SaveAnnotated(image, snap, drawn, x, y, png);
            var json = Path.Combine(outDir, name + ".json");
            File.WriteAllText(json, System.Text.Json.JsonSerializer.Serialize(report, Json.Indented), new UTF8Encoding(false));
            outputs.Add(png);
            outputs.Add(json);
        }
        Log.Debug(LogCat.Ocr, "OCR diagnostics", new { source, lines = lines.Count, paragraphs = paragraphs.Count, ms = Math.Round(ocrMs, 1), scale });
        return report;
    }

    private static string Rect(RectD r) => $"{r.Left:0},{r.Top:0},{r.Right:0},{r.Bottom:0}";

    /// <summary>Obraz z ramkami: linie (niebieskie), akapity (zielone), zaznaczenia (akapit, zdanie, linia), punkt (krzyżyk).</summary>
    private static void SaveAnnotated(CapturedImage image, TextSnapshot snap, List<(TextSelection Sel, Color Color)> selections, int x, int y, string path)
    {
        int left = image.Left, top = image.Top, w = image.Width, h = image.Height;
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
            foreach (var (sel, color) in selections)
            {
                using var pen = new Pen(color, 3);
                foreach (var r in sel.Rects) g.DrawRectangle(pen, Rectangle.Round(R(r)));
            }
            g.DrawLine(Pens.Red, x - left - 10, y - top, x - left + 10, y - top);
            g.DrawLine(Pens.Red, x - left, y - top - 10, x - left, y - top + 10);
        }
        bmp.Save(path, ImageFormat.Png);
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
}
