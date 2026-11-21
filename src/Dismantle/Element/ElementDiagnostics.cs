using System.IO;
using System.Text;
using System.Windows.Automation;
using Dismantle.Core;

namespace Dismantle.Element;

/// <summary>
/// Diagnostyka trybu "element": <c>Dismantle.exe --uia-debug X Y FOLDER</c> zapisuje łańcuch elementów
/// UI Automation pod punktem (X, Y) — od najgłębszego do okna — i zaznacza domyślnie wybrany.
/// </summary>
internal static class ElementDiagnostics
{
    public static void Run(string[] args)
    {
        int x = int.Parse(args[1]);
        int y = int.Parse(args[2]);
        string outDir = args.Length > 3 ? args[3] : Path.Combine(Path.GetTempPath(), "dismantle-uia");
        Directory.CreateDirectory(outDir);
        var report = new StringBuilder();
        var thread = new Thread(() =>
        {
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var el = AutomationElement.FromPoint(new System.Windows.Point(x, y));
                var chain = ElementTracker.BuildChain(el);
                var monitor = Monitors.FromPoint(Monitors.GetAll(), x, y);
                int def = ElementTracker.DefaultLevel(chain, monitor.Scale);
                report.AppendLine($"Punkt ({x},{y}), {sw.ElapsedMilliseconds} ms, elementów: {chain.Count}, domyślny: {def}");
                for (int i = 0; i < chain.Count; i++)
                {
                    var c = chain[i];
                    var name = c.Name.Replace('\n', ' ');
                    if (name.Length > 60) name = name[..60] + "…";
                    report.AppendLine($"{(i == def ? "=>" : "  ")} [{i}] {c.Kind,-18} [{c.Rect.Left:0},{c.Rect.Top:0},{c.Rect.Right:0},{c.Rect.Bottom:0}] {c.Rect.Width:0}x{c.Rect.Height:0} „{name}”");
                }
            }
            catch (Exception ex)
            {
                report.AppendLine($"Błąd: {ex}");
            }
        });
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
        thread.Join();
        File.WriteAllText(Path.Combine(outDir, "uia-debug.txt"), report.ToString(), new UTF8Encoding(false));
    }
}
