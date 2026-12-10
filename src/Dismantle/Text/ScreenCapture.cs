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
    public ulong[] TileFingerprints()
    {
        var tiles = new ulong[TileCols * TileRows];
        for (int i = 0; i < tiles.Length; i++) tiles[i] = 14695981039346656037UL;
        var px = Pixels;
        for (int y = 0; y < Height; y += 2)
        {
            int ty = Math.Min(y * TileRows / Height, TileRows - 1);
            int row = y * Width * 4;
            for (int x = 0; x < Width; x += 3)
            {
                int tx = Math.Min(x * TileCols / Width, TileCols - 1);
                int i = row + x * 4;
                ref ulong h = ref tiles[ty * TileCols + tx];
                h ^= (uint)(px[i] | px[i + 1] << 8 | px[i + 2] << 16);
                h *= 1099511628211UL;
            }
        }
        return tiles;
    }

    /// <summary>Prostokąt kafelka (współrzędne ekranu).</summary>
    public (double Left, double Top, double Right, double Bottom) TileRect(int index)
    {
        int tx = index % TileCols, ty = index / TileCols;
        return (Left + (double)tx * Width / TileCols, Top + (double)ty * Height / TileRows,
                Left + (double)(tx + 1) * Width / TileCols, Top + (double)(ty + 1) * Height / TileRows);
    }
}

/// <summary>
/// Przechwytywanie fragmentu ekranu przez GDI. Okna nakładki są wykluczone z przechwytywania
/// (SetWindowDisplayAffinity), więc na zrzucie widać tekst bez przyciemnienia.
/// </summary>
internal static class ScreenCapture
{
    public static CapturedImage? Capture(int left, int top, int width, int height)
    {
        if (width <= 0 || height <= 0) return null;

        IntPtr screen = Win32.GetDC(IntPtr.Zero);
        if (screen == IntPtr.Zero) return null;
        IntPtr mem = IntPtr.Zero, dib = IntPtr.Zero, old = IntPtr.Zero;
        try
        {
            mem = Win32.CreateCompatibleDC(screen);
            var bmi = new Win32.BITMAPINFOHEADER
            {
                biSize = Marshal.SizeOf<Win32.BITMAPINFOHEADER>(),
                biWidth = width,
                biHeight = -height, // ujemna = wiersze od góry
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0, // BI_RGB
            };
            dib = Win32.CreateDIBSection(screen, ref bmi, 0, out IntPtr bits, IntPtr.Zero, 0);
            if (dib == IntPtr.Zero || bits == IntPtr.Zero) return null;
            old = Win32.SelectObject(mem, dib);

            if (!Win32.BitBlt(mem, 0, 0, width, height, screen, left, top, Win32.SRCCOPY | Win32.CAPTUREBLT))
                return null;

            var pixels = new byte[width * height * 4];
            Marshal.Copy(bits, pixels, 0, pixels.Length);
            return new CapturedImage { Left = left, Top = top, Width = width, Height = height, Pixels = pixels };
        }
        finally
        {
            if (old != IntPtr.Zero) Win32.SelectObject(mem, old);
            if (dib != IntPtr.Zero) Win32.DeleteObject(dib);
            if (mem != IntPtr.Zero) Win32.DeleteDC(mem);
            Win32.ReleaseDC(IntPtr.Zero, screen);
        }
    }
}
