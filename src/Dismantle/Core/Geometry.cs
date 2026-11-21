using Dismantle.Native;

namespace Dismantle.Core;

/// <summary>Prostokąt w pikselach ekranu wirtualnego (współrzędne fizyczne).</summary>
public readonly record struct RectD(double Left, double Top, double Right, double Bottom)
{
    public double Width => Right - Left;
    public double Height => Bottom - Top;
    public double CenterX => (Left + Right) / 2;
    public double CenterY => (Top + Bottom) / 2;
    public bool IsEmpty => Width <= 0 || Height <= 0;

    public static RectD FromCenter(double cx, double cy, double width, double height) =>
        new(cx - width / 2, cy - height / 2, cx + width / 2, cy + height / 2);

    internal static RectD From(Win32.RECT r) => new(r.Left, r.Top, r.Right, r.Bottom);

    public bool Contains(double x, double y) => x >= Left && x < Right && y >= Top && y < Bottom;

    public RectD Lerp(RectD to, double t) => new(
        Left + (to.Left - Left) * t,
        Top + (to.Top - Top) * t,
        Right + (to.Right - Right) * t,
        Bottom + (to.Bottom - Bottom) * t);

    public bool CloseTo(RectD other, double epsilon) =>
        Math.Abs(Left - other.Left) < epsilon && Math.Abs(Top - other.Top) < epsilon &&
        Math.Abs(Right - other.Right) < epsilon && Math.Abs(Bottom - other.Bottom) < epsilon;
}

/// <summary>Informacje o jednym monitorze.</summary>
public sealed record MonitorInfo(IntPtr Handle, RectD Bounds, RectD WorkArea, uint Dpi, bool IsPrimary)
{
    public double Scale => Dpi / 96.0;
}

public static class Monitors
{
    public static List<MonitorInfo> GetAll()
    {
        var list = new List<MonitorInfo>();
        Win32.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr h, IntPtr _, ref Win32.RECT _, IntPtr _) =>
        {
            var info = new Win32.MONITORINFOEX { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Win32.MONITORINFOEX>() };
            if (Win32.GetMonitorInfo(h, ref info))
            {
                uint dpi = 96;
                if (Win32.GetDpiForMonitor(h, Win32.MDT_EFFECTIVE_DPI, out var dx, out _) == 0 && dx > 0)
                    dpi = dx;
                list.Add(new MonitorInfo(h, RectD.From(info.rcMonitor), RectD.From(info.rcWork), dpi, (info.dwFlags & 1) != 0));
            }
            return true;
        }, IntPtr.Zero);
        return list;
    }

    /// <summary>Monitor zawierający punkt (albo najbliższy).</summary>
    public static MonitorInfo FromPoint(IReadOnlyList<MonitorInfo> monitors, double x, double y)
    {
        foreach (var m in monitors)
            if (m.Bounds.Contains(x, y))
                return m;

        MonitorInfo best = monitors[0];
        double bestDist = double.MaxValue;
        foreach (var m in monitors)
        {
            double dx = Math.Max(Math.Max(m.Bounds.Left - x, 0), x - m.Bounds.Right);
            double dy = Math.Max(Math.Max(m.Bounds.Top - y, 0), y - m.Bounds.Bottom);
            double dist = dx * dx + dy * dy;
            if (dist < bestDist)
            {
                bestDist = dist;
                best = m;
            }
        }
        return best;
    }
}
