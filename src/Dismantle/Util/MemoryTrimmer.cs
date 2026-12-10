using System.Runtime;
using System.Runtime.InteropServices;
using Dismantle.Diagnostics;

namespace Dismantle.Util;

/// <summary>
/// Oddawanie pamięci systemowi, gdy program tylko czeka w zasobniku: po starcie, po zamknięciu
/// okna ustawień, po zwolnieniu silnika OCR. Zbiera nieużywane obiekty i przycina zestaw roboczy
/// procesu - Menedżer zadań pokazuje wtedy realne, małe zużycie, a strony wrócą same, gdy będą potrzebne.
/// </summary>
internal static class MemoryTrimmer
{
    private static readonly object Lock = new();
    private static Timer? s_timer;

    /// <summary>Przytnij za chwilę (zbiera kilka zdarzeń w jedno przycięcie).</summary>
    public static void TrimSoon(int delayMs = 3000)
    {
        lock (Lock)
        {
            s_timer?.Dispose();
            s_timer = new Timer(_ => Trim(), null, delayMs, Timeout.Infinite);
        }
    }

    public static void Trim()
    {
        try
        {
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            SetProcessWorkingSetSizeEx(GetCurrentProcess(), -1, -1, 0);
            if (Log.IsEnabled(LogLevel.Trace, LogCat.Perf))
                Log.Trace(LogCat.Perf, "Memory trimmed", new { workingSetMb = Math.Round(Environment.WorkingSet / 1048576.0, 1) });
        }
        catch (Exception ex)
        {
            Diag.Unexpected(ex, LogCat.Perf, "trimming memory", canThrow: false);
        }
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessWorkingSetSizeEx(IntPtr process, nint minimum, nint maximum, uint flags);
}
