using System.Runtime.InteropServices;
using Dismantle.Native;

namespace Dismantle.Text;

/// <summary>Zrzut fragmentu ekranu w formacie BGRA (32 bity na piksel, od góry do dołu).</summary>
internal sealed class CapturedImage
{
    public required int Left { get; init; }
    public required int Top { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required byte[] Pixels { get; init; }

    public const int TileCols = 24;
    public const int TileRows = 14;

    /// <summary>
    /// "Odciski" kafelków obrazu (siatka TileCols × TileRows) - do wykrywania, czy treść na ekranie
    /// się zmieniła (np. przewinięcie) i gdzie. Liczone co 3. piksel w co 2. wierszu - wystarczy do tekstu.
    /// </summary>
    public ulong[] TileFingerprints() => Fingerprints(Pixels, Width, Height);

    /// <summary>Odciski kafelków z dowolnej pamięci BGRA (tablica albo bufor zrzutu): te same piksele, ten sam wynik.</summary>
    public static ulong[] Fingerprints(ReadOnlySpan<byte> px, int width, int height)
    {
        var tiles = new ulong[TileCols * TileRows];
        tiles.AsSpan().Fill(14695981039346656037UL);
        for (int y = 0; y < height; y += 2)
        {
            int ty = Math.Min(y * TileRows / height, TileRows - 1);
            int row = y * width * 4;
            for (int x = 0; x < width; x += 3)
            {
                int tx = Math.Min(x * TileCols / width, TileCols - 1);
                int i = row + x * 4;
                ref ulong h = ref tiles[ty * TileCols + tx];
                h ^= (uint)(px[i] | px[i + 1] << 8 | px[i + 2] << 16);
                h *= 1099511628211UL;
            }
        }
        return tiles;
    }

    /// <summary>Prostokąt kafelka <paramref name="index"/> (współrzędne ekranu) w obszarze zrzutu.</summary>
    public static (double Left, double Top, double Right, double Bottom) TileRect(int index, double left, double top, double width, double height)
    {
        int tx = index % TileCols, ty = index / TileCols;
        return (left + tx * width / TileCols, top + ty * height / TileRows,
                left + (tx + 1) * width / TileCols, top + (ty + 1) * height / TileRows);
    }
}

/// <summary>
/// Zrzuty ekranu przez GDI do jednej, wielokrotnie używanej sekcji DIB. Tryb tekstu co ~0,35 s sprawdza, czy treść
/// pod kursorem się zmieniła (przewijanie): wcześniej każde sprawdzenie tworzyło i kasowało sekcję DIB i tablicę .NET
/// po ok. 13 MB (obszar 3000 × 1100). Przy wyłączonym współbieżnym GC kończyło się to częstym, blokującym zbieraniem
/// śmieci, które zatrzymuje też wątek nakładki. Teraz odciski liczą się wprost z pamięci DIB, a tablica .NET powstaje
/// tylko wtedy, gdy obraz idzie do OCR. Okna nakładki są wykluczone z przechwytywania (SetWindowDisplayAffinity),
/// więc na zrzucie widać tekst bez przyciemnienia. Do używania z jednego wątku.
/// </summary>
internal sealed class CaptureSurface : IDisposable
{
    private IntPtr _dc, _dib, _previous, _bits;
    private int _width, _height, _left, _top;
    private bool _valid; // pamięć DIB zawiera udany zrzut obszaru _left, _top, _width, _height

    /// <summary>Zrzuć obszar do wspólnej pamięci; wynik jest ważny do następnego zrzutu albo <see cref="Release"/>.</summary>
    public bool Grab(int left, int top, int width, int height)
    {
        _valid = false;
        if (width <= 0 || height <= 0) return false;
        IntPtr screen = Win32.GetDC(IntPtr.Zero);
        if (screen == IntPtr.Zero) return false;
        try
        {
            if (_dib == IntPtr.Zero || width != _width || height != _height)
            {
                Release();
                if (!Allocate(screen, width, height)) return false;
            }
            if (!Win32.BitBlt(_dc, 0, 0, width, height, screen, left, top, Win32.SRCCOPY | Win32.CAPTUREBLT)) return false;
            Win32.GdiFlush(); // BitBlt może trafić do kolejki GDI; pamięć DIB czytamy dopiero po jego wykonaniu
            (_left, _top, _valid) = (left, top, true);
            return true;
        }
        finally
        {
            Win32.ReleaseDC(IntPtr.Zero, screen);
        }
    }

    /// <summary>Odciski kafelków ostatniego zrzutu, liczone wprost z pamięci DIB (bez kopiowania pikseli).</summary>
    public unsafe ulong[] Fingerprints()
    {
        if (!_valid) throw new InvalidOperationException("There is no capture to fingerprint; call Grab first and check its result.");
        return CapturedImage.Fingerprints(new ReadOnlySpan<byte>((void*)_bits, _width * _height * 4), _width, _height);
    }

    /// <summary>Kopia ostatniego zrzutu jako obraz (np. do OCR) albo null, gdy zrzut się nie udał.</summary>
    public CapturedImage? Copy()
    {
        if (!_valid) return null;
        var pixels = new byte[_width * _height * 4];
        Marshal.Copy(_bits, pixels, 0, pixels.Length);
        return new CapturedImage { Left = _left, Top = _top, Width = _width, Height = _height, Pixels = pixels };
    }

    /// <summary>Zrzut i jego kopia.</summary>
    public CapturedImage? Capture(int left, int top, int width, int height) => Grab(left, top, width, height) ? Copy() : null;

    private bool Allocate(IntPtr screen, int width, int height)
    {
        _dc = Win32.CreateCompatibleDC(screen);
        if (_dc == IntPtr.Zero) return false;
        var bmi = new Win32.BITMAPINFOHEADER
        {
            biSize = Marshal.SizeOf<Win32.BITMAPINFOHEADER>(),
            biWidth = width,
            biHeight = -height, // ujemna = wiersze od góry
            biPlanes = 1,
            biBitCount = 32,
            biCompression = 0, // BI_RGB
        };
        _dib = Win32.CreateDIBSection(screen, ref bmi, 0, out _bits, IntPtr.Zero, 0);
        if (_dib == IntPtr.Zero || _bits == IntPtr.Zero)
        {
            Release();
            return false;
        }
        _previous = Win32.SelectObject(_dc, _dib);
        (_width, _height) = (width, height);
        return true;
    }

    /// <summary>Oddaj pamięć zrzutu (np. po wyjściu z trybu tekstu); następny zrzut przydzieli ją od nowa.</summary>
    public void Release()
    {
        if (_previous != IntPtr.Zero) Win32.SelectObject(_dc, _previous);
        if (_dib != IntPtr.Zero) Win32.DeleteObject(_dib);
        if (_dc != IntPtr.Zero) Win32.DeleteDC(_dc);
        _dc = _dib = _previous = _bits = IntPtr.Zero;
        _width = _height = 0;
        _valid = false;
    }

    public void Dispose() => Release();
}

/// <summary>Pojedynczy zrzut fragmentu ekranu (diagnostyka, `dismantle ocr at`).</summary>
internal static class ScreenCapture
{
    public static CapturedImage? Capture(int left, int top, int width, int height)
    {
        using var surface = new CaptureSurface();
        return surface.Capture(left, top, width, height);
    }
}
