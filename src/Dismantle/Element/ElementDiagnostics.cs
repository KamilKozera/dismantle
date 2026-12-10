using System.IO;
using System.Text;
using System.Windows.Automation;
using Dismantle.Core;
using Dismantle.Diagnostics;

namespace Dismantle.Element;

/// <summary>
/// Diagnostyka trybu „element” (`dismantle uia at X Y`): łańcuch elementów UI Automation pod punktem -
/// od najgłębszego do okna - z zaznaczonym poziomem, który Dismantle wybrałby domyślnie.
/// </summary>
internal static class ElementDiagnostics
{
    public static object AtPoint(int x, int y, string? outDir)
    {
        object? result = null;
        Exception? failure = null;
        // UI Automation działa najlepiej w wątku MTA (tak jak ElementTracker).
        var thread = new Thread(() =>
        {
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var el = AutomationElement.FromPoint(new System.Windows.Point(x, y));
                var chain = ElementTracker.BuildChain(el);
                var monitor = Monitors.FromPoint(Monitors.GetAll(), x, y);
                int def = ElementTracker.DefaultLevel(chain, monitor.Scale);
                result = new
                {
                    point = $"{x},{y}",
                    ms = sw.ElapsedMilliseconds,
                    defaultLevel = def,
                    chain = chain.Select((c, i) => new
                    {
                        level = i,
                        selected = i == def,
                        kind = c.Kind,
                        name = Shorten(c.Name),
                        rect = $"{c.Rect.Left:0},{c.Rect.Top:0},{c.Rect.Right:0},{c.Rect.Bottom:0}",
                        size = $"{c.Rect.Width:0}x{c.Rect.Height:0}",
                    }).ToArray(),
                };
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        })
        { Name = "Dismantle UIA diagnostics" };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
        thread.Join();

        if (failure is not null)
            throw Fail.Because(ErrorCodes.UiaFailed, $"UI Automation could not read the element at ({x}, {y}): {failure.Message}",
                data: new { x, y }, cause: failure);
        if (outDir is not null)
        {
            Directory.CreateDirectory(outDir);
            File.WriteAllText(Path.Combine(outDir, "uia-at.json"), System.Text.Json.JsonSerializer.Serialize(result, Json.Indented), new UTF8Encoding(false));
        }
        return result!;
    }

    private static string Shorten(string name)
    {
        var n = name.Replace('\n', ' ').Replace('\r', ' ').Trim();
        return n.Length > 80 ? n[..80] + "…" : n;
    }
}
