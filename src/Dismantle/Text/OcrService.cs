using Dismantle.Core;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Security.Cryptography;

namespace Dismantle.Text;

/// <summary>Rozpoznawanie tekstu wbudowanym OCR Windows (działa lokalnie, nic nie wysyła do internetu).</summary>
internal sealed class OcrService
{
    private readonly OcrEngine? _engine;

    public OcrService()
    {
        try
        {
            // Najpierw polski (polskie znaki), potem języki z profilu użytkownika, potem cokolwiek.
            _engine = OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language("pl"))
                      ?? OcrEngine.TryCreateFromUserProfileLanguages();
            if (_engine is null)
            {
                foreach (var lang in OcrEngine.AvailableRecognizerLanguages)
                {
                    _engine = OcrEngine.TryCreateFromLanguage(lang);
                    if (_engine is not null) break;
                }
            }
        }
        catch
        {
            _engine = null;
        }
    }

    public bool Available => _engine is not null;

    /// <summary>Np. "polski (pl)" albo opis problemu.</summary>
    public string Description => _engine is null
        ? "brak — w Windows nie ma zainstalowanego żadnego języka OCR"
        : $"{_engine.RecognizerLanguage.NativeName} ({_engine.RecognizerLanguage.LanguageTag})";

    public static string AvailableLanguages()
    {
        try { return string.Join(", ", OcrEngine.AvailableRecognizerLanguages.Select(l => l.LanguageTag)); }
        catch { return string.Empty; }
    }

    /// <summary>Rozpoznaj tekst na zrzucie. Współrzędne wyników są w pikselach ekranu.</summary>
    public List<OcrLineInfo> Recognize(CapturedImage image)
    {
        var result = new List<OcrLineInfo>();
        if (_engine is null) return result;

        int max = (int)OcrEngine.MaxImageDimension;
        int w = Math.Min(image.Width, max), h = Math.Min(image.Height, max);
        byte[] pixels = image.Pixels;
        if (w != image.Width || h != image.Height)
        {
            pixels = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
                Buffer.BlockCopy(image.Pixels, y * image.Width * 4, pixels, y * w * 4, w * 4);
        }

        using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(
            CryptographicBuffer.CreateFromByteArray(pixels), BitmapPixelFormat.Bgra8, w, h, BitmapAlphaMode.Ignore);
        var ocr = _engine.RecognizeAsync(bitmap).AsTask().GetAwaiter().GetResult();

        foreach (var line in ocr.Lines)
        {
            var words = new List<OcrWordInfo>(line.Words.Count);
            foreach (var word in line.Words)
            {
                var r = word.BoundingRect;
                words.Add(new OcrWordInfo(word.Text, new RectD(
                    image.Left + r.X, image.Top + r.Y, image.Left + r.X + r.Width, image.Top + r.Y + r.Height)));
            }
            if (words.Count > 0) result.Add(new OcrLineInfo(words));
        }
        return result;
    }
}
