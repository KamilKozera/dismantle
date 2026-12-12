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
    private const string TestTargetName = "Dismantle UI Automation test target";

    /// <summary>
    /// Łańcuch z pamięcią podręczną UI Automation i bez niej (`dismantle --dev dev uia`). Okno testowe działa
    /// w osobnym procesie (jak prawdziwe programy pod kursorem, gdzie każde zapytanie przechodzi między procesami)
    /// i stoi poza widocznym ekranem: nic się nie pokazuje i żaden inny program nie jest czytany. Wynik musi być
    /// ten sam; do tego średni czas zbudowania łańcucha w obu wariantach.
    /// </summary>
    public static object CompareCache(int rounds)
    {
        var start = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in new[] { "--dev", "--config-dir", Util.AppPaths.Directory, "dev", "uia", "--serve" }) start.ArgumentList.Add(arg);
        using var server = System.Diagnostics.Process.Start(start)
            ?? throw Fail.Because(ErrorCodes.UiaFailed, "The process with the UI Automation test window could not be started.");
        server.ErrorDataReceived += (_, _) => { }; // dziennik procesu okna nie jest potrzebny
        server.BeginErrorReadLine();
        try
        {
            var read = Task.Run(() =>
            {
                for (string? line; (line = server.StandardOutput.ReadLine()) is not null;)
                    if (line.StartsWith("hwnd ", StringComparison.Ordinal)) return new IntPtr(long.Parse(line[5..], System.Globalization.CultureInfo.InvariantCulture));
                return IntPtr.Zero;
            });
            if (!read.Wait(15000) || read.Result == IntPtr.Zero)
                throw Fail.Because(ErrorCodes.UiaFailed, "The UI Automation test window did not appear within 15 s.");
            return Measure(read.Result, rounds);
        }
        finally
        {
            try { server.Kill(); }
            catch (InvalidOperationException ex) { Diag.Expected(ex, LogCat.Uia, "the test window process has already exited"); }
        }
    }

    /// <summary>Proces z oknem testowym dla <see cref="CompareCache"/>: wypisuje uchwyt okna i czeka (najdłużej minutę).</summary>
    public static object? ServeTestWindow()
    {
        var (hwnd, dispatcher, thread) = OpenTestWindow();
        Console.Out.WriteLine($"hwnd {hwnd.ToInt64()}");
        Console.Out.Flush();
        thread.Join(TimeSpan.FromSeconds(60)); // proces mierzący zamyka ten proces zaraz po pomiarze
        dispatcher.InvokeShutdown();
        return null;
    }

    private static object Measure(IntPtr hwnd, int rounds)
    {
        object? result = null;
        Exception? failure = null;
        var client = new Thread(() =>
        {
            try
            {
                var window = AutomationElement.FromHandle(hwnd);
                var target = window.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.NameProperty, TestTargetName))
                    ?? throw new InvalidOperationException("The test element was not found in the UI Automation tree.");
                var plain = ElementTracker.BuildChain(target, useCache: false);
                var cached = ElementTracker.BuildChain(target, useCache: true);
                bool same = plain.Count == cached.Count && plain.Zip(cached).All(p =>
                    p.First.Kind == p.Second.Kind && p.First.Name == p.Second.Name && p.First.Rect.CloseTo(p.Second.Rect, 0.5));

                double Average(bool useCache)
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    for (int i = 0; i < rounds; i++) ElementTracker.BuildChain(target, useCache);
                    return sw.Elapsed.TotalMilliseconds / rounds;
                }
                double withoutCache = Average(false), withCache = Average(true);
                result = new
                {
                    same,
                    levels = cached.Count,
                    chain = cached.Select(c => string.IsNullOrEmpty(c.Name) ? c.Kind : $"{c.Kind}: {Shorten(c.Name)}").ToArray(),
                    withoutCacheMs = Math.Round(withoutCache, 2),
                    withCacheMs = Math.Round(withCache, 2),
                    faster = withCache > 0 ? $"{withoutCache / withCache:0.0}x" : null,
                    rounds,
                };
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        })
        { Name = "Dismantle UIA test client" };
        client.SetApartmentState(ApartmentState.MTA); // jak ElementTracker
        client.Start();
        client.Join();
        if (failure is not null)
            throw Fail.Because(ErrorCodes.UiaFailed, $"The UI Automation comparison failed: {failure.Message}", cause: failure);
        return result!;
    }

    /// <summary>Okno poza ekranem z kilkoma poziomami zagnieżdżenia, we własnym wątku WPF.</summary>
    private static (IntPtr Hwnd, System.Windows.Threading.Dispatcher Dispatcher, Thread Thread) OpenTestWindow()
    {
        IntPtr hwnd = IntPtr.Zero;
        System.Windows.Threading.Dispatcher? dispatcher = null;
        using var ready = new ManualResetEventSlim();
        var ui = new Thread(() =>
        {
            // Jak w zwykłym oknie: okno > siatka > ramka > panel > grupa > lista > element listy > tekst.
            var target = new System.Windows.Controls.TextBlock { Text = "Test target", Margin = new System.Windows.Thickness(6) };
            System.Windows.Automation.AutomationProperties.SetName(target, TestTargetName);
            var list = new System.Windows.Controls.ListBox();
            list.Items.Add(new System.Windows.Controls.ListBoxItem { Content = target });
            list.Items.Add(new System.Windows.Controls.ListBoxItem { Content = "Second item" });
            var panel = new System.Windows.Controls.StackPanel();
            panel.Children.Add(new System.Windows.Controls.Button { Content = "Button" });
            panel.Children.Add(new System.Windows.Controls.GroupBox { Header = "Group", Content = list });
            var grid = new System.Windows.Controls.Grid();
            grid.Children.Add(new System.Windows.Controls.Border { Padding = new System.Windows.Thickness(10), Child = panel });
            var window = new System.Windows.Window
            {
                Title = "Dismantle UI Automation test",
                Content = grid,
                Width = 420,
                Height = 320,
                WindowStartupLocation = System.Windows.WindowStartupLocation.Manual,
                Left = -32000, // poza każdym monitorem
                Top = -32000,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStyle = System.Windows.WindowStyle.ToolWindow,
            };
            window.SourceInitialized += (_, _) => hwnd = new System.Windows.Interop.WindowInteropHelper(window).Handle;
            window.ContentRendered += (_, _) => ready.Set();
            dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            window.Show();
            System.Windows.Threading.Dispatcher.Run();
        })
        { IsBackground = true, Name = "Dismantle UIA test window" };
        ui.SetApartmentState(ApartmentState.STA);
        ui.Start();
        if (!ready.Wait(10000) || dispatcher is null)
            throw Fail.Because(ErrorCodes.UiaFailed, "The UI Automation test window did not appear within 10 s.");
        return (hwnd, dispatcher, ui);
    }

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
