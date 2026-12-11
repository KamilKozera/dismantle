using System.Runtime.InteropServices.WindowsRuntime;
using Dismantle.Core;
using Dismantle.Diagnostics;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace Dismantle.Text;

/// <summary>
/// Rozpoznawanie tekstu wbudowanym OCR Windows (działa lokalnie, nic nie wysyła do internetu).
/// Silnik (z modelem języka w pamięci) powstaje dopiero przy pierwszym użyciu trybu tekstu.
/// </summary>
internal sealed class OcrService
{
    private readonly OcrEngine? _engine;

    /// <param name="preferredLanguage">Tag języka OCR ("pl", "en-US"…) albo null/"auto" = dobierz automatycznie.</param>
    /// <param name="uiLanguage">Język interfejsu aplikacji - przy "auto" ma pierwszeństwo, jeśli jest zainstalowany w OCR.</param>
    public OcrService(string? preferredLanguage, string? uiLanguage)
    {
        _engine = CreateEngine(preferredLanguage, uiLanguage);
    }

    public bool Available => _engine is not null;

    /// <summary>Tag języka, którym faktycznie rozpoznajemy tekst (np. "pl").</summary>
    public string? LanguageTag => _engine?.RecognizerLanguage.LanguageTag;

    private static OcrEngine? CreateEngine(string? preferredLanguage, string? uiLanguage)
    {
        try
        {
            var tag = ResolveLanguageTag(preferredLanguage, uiLanguage);
            if (tag is not null)
            {
                var engine = OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language(tag));
                if (engine is not null) return engine;
            }
            return OcrEngine.TryCreateFromUserProfileLanguages();
        }
        catch (Exception ex)
        {
            Log.Error(LogCat.Ocr, "Creating the Windows OCR engine failed", ex,
                new { preferredLanguage, uiLanguage }, code: ErrorCodes.OcrUnavailable.Id);
            return null;
        }
    }

    /// <summary>
    /// Który zainstalowany język OCR zostanie użyty: wybrany w ustawieniach, a przy "auto" - język
    /// interfejsu aplikacji, potem pierwszy z języków profilu Windows, potem jakikolwiek.
    /// </summary>
    public static string? ResolveLanguageTag(string? preferredLanguage, string? uiLanguage)
    {
        try
        {
            var installed = OcrEngine.AvailableRecognizerLanguages.Select(l => l.LanguageTag).ToList();
            if (installed.Count == 0) return null;

            string? Match(string? wanted)
            {
                if (string.IsNullOrWhiteSpace(wanted) || wanted.Equals("auto", StringComparison.OrdinalIgnoreCase)) return null;
                return installed.FirstOrDefault(t => t.Equals(wanted, StringComparison.OrdinalIgnoreCase))
                       ?? installed.FirstOrDefault(t => t.Split('-')[0].Equals(wanted.Split('-')[0], StringComparison.OrdinalIgnoreCase));
            }

            return Match(preferredLanguage)
                   ?? Match(uiLanguage)
                   ?? Windows.System.UserProfile.GlobalizationPreferences.Languages.Select(Match).FirstOrDefault(t => t is not null)
                   ?? installed[0];
        }
        catch (Exception ex)
        {
            Log.Warn(LogCat.Ocr, "Could not resolve the OCR language", new { preferredLanguage, uiLanguage }, ex);
            return null;
        }
    }

    /// <summary>Zainstalowane w Windows języki OCR: (tag, nazwa w tym języku).</summary>
    public static IReadOnlyList<(string Tag, string Name)> InstalledLanguages()
    {
        try
        {
            return OcrEngine.AvailableRecognizerLanguages.Select(l => (l.LanguageTag, l.NativeName)).ToList();
        }
        catch (Exception ex)
        {
            Log.Warn(LogCat.Ocr, "Could not list the installed OCR languages", ex: ex);
            return [];
        }
    }

    public static string AvailableLanguages() => string.Join(", ", InstalledLanguages().Select(l => l.Tag));

    /// <summary>Największy bok obrazu, jaki przyjmuje silnik OCR Windows.</summary>
    public static int MaxDimension => (int)OcrEngine.MaxImageDimension;

    /// <summary>
    /// Rozpoznaj tekst na zrzucie. Współrzędne wyników są w pikselach ekranu.
    /// <paramref name="scale"/> = 2 powiększa obraz przed rozpoznaniem - bardzo mała czcionka (ok. 11 px)
    /// jest wtedy czytana prawie bezbłędnie, a przy 1× OCR Windows zwraca głównie śmieci.
    /// </summary>
    public List<OcrLineInfo> Recognize(CapturedImage image, int scale = 1)
    {
        var result = new List<OcrLineInfo>();
        if (_engine is null) return result;

        int srcW = image.Width, srcH = image.Height;
        byte[] source = image.Pixels;
        if (scale > 1)
        {
            source = Upscale(image.Pixels, srcW, srcH, scale);
            srcW *= scale;
            srcH *= scale;
        }

        int max = (int)OcrEngine.MaxImageDimension;
        int w = Math.Min(srcW, max), h = Math.Min(srcH, max);
        byte[] pixels = source;
        if (w != srcW || h != srcH)
        {
            pixels = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
                Buffer.BlockCopy(source, y * srcW * 4, pixels, y * w * 4, w * 4);
        }

        // Bufor WinRT wskazuje wprost na tablicę (CryptographicBuffer.CreateFromByteArray robił jeszcze jedną kopię
        // całego obrazu, do 13 MB na każde rozpoznanie); jedyna kopia powstaje w SoftwareBitmap.
        using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(
            pixels.AsBuffer(0, w * h * 4), BitmapPixelFormat.Bgra8, w, h, BitmapAlphaMode.Ignore);
        var ocr = _engine.RecognizeAsync(bitmap).AsTask().GetAwaiter().GetResult();

        foreach (var line in ocr.Lines)
        {
            var words = new List<OcrWordInfo>(line.Words.Count);
            foreach (var word in line.Words)
            {
                var r = word.BoundingRect;
                double k = 1.0 / Math.Max(1, scale);
                words.Add(new OcrWordInfo(word.Text, new RectD(
                    image.Left + r.X * k, image.Top + r.Y * k, image.Left + (r.X + r.Width) * k, image.Top + (r.Y + r.Height) * k)));
            }
            if (words.Count > 0) result.Add(new OcrLineInfo(words));
        }
        return result;
    }

    /// <summary>Powiększenie BGRA (dwuliniowe, przez GDI+ - szybkie, w kodzie natywnym).</summary>
    private static byte[] Upscale(byte[] pixels, int w, int h, int scale)
    {
        using var src = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        var sd = src.LockBits(new System.Drawing.Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.WriteOnly, src.PixelFormat);
        for (int y = 0; y < h; y++)
            System.Runtime.InteropServices.Marshal.Copy(pixels, y * w * 4, sd.Scan0 + y * sd.Stride, w * 4);
        src.UnlockBits(sd);

        int bw = w * scale, bh = h * scale;
        using var big = new System.Drawing.Bitmap(bw, bh, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        using (var g = System.Drawing.Graphics.FromImage(big))
        {
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
            g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
            using var attributes = new System.Drawing.Imaging.ImageAttributes();
            attributes.SetWrapMode(System.Drawing.Drawing2D.WrapMode.TileFlipXY); // bez ciemnej obwódki na brzegach
            g.DrawImage(src, new System.Drawing.Rectangle(0, 0, bw, bh), 0, 0, w, h, System.Drawing.GraphicsUnit.Pixel, attributes);
        }
        var result = new byte[bw * bh * 4];
        var bd = big.LockBits(new System.Drawing.Rectangle(0, 0, bw, bh), System.Drawing.Imaging.ImageLockMode.ReadOnly, big.PixelFormat);
        for (int y = 0; y < bh; y++)
            System.Runtime.InteropServices.Marshal.Copy(bd.Scan0 + y * bd.Stride, result, y * bw * 4, bw * 4);
        big.UnlockBits(bd);
        return result;
    }
}
