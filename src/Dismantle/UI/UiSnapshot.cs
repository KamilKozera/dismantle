using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Dismantle.Config;
using Dismantle.Core;
using Dismantle.Localization;
using Dismantle.UI.Settings;
using Dismantle.UI.Tour;

namespace Dismantle.UI;

/// <summary>
/// Diagnostyka: <c>Dismantle.exe --ui-snapshot &lt;folder&gt; [język] [light|dark]</c>
/// renderuje okno ustawień (każdą stronę, każdy tryb, wąską wersję), samouczek i menu w zasobniku
/// do plików PNG — bez pokazywania czegokolwiek na ekranie (okna stoją poza ekranem, bez fokusu).
/// Używaj z DISMANTLE_CONFIG_DIR, żeby nie ruszać prawdziwych ustawień.
/// </summary>
internal static class UiSnapshot
{
    public static void Run(string[] args)
    {
        var outDir = Path.GetFullPath(args[1]);
        Directory.CreateDirectory(outDir);
        string lang = args.Length > 2 ? args[2] : "en";
        bool dark = args.Length > 3 && args[3].Equals("dark", StringComparison.OrdinalIgnoreCase);

        Loc.Instance.SetLanguage(lang);
        WpfHost.Ensure();
#pragma warning disable WPF0001
        Application.Current.ThemeMode = dark ? ThemeMode.Dark : ThemeMode.Light;
#pragma warning restore WPF0001

        var store = new ConfigStore(new SynchronizationContext());
        store.Load();
        store.Config.Language = lang;
        Loc.Instance.SetLanguage(lang);
        var controller = new FocusController(store.Config);
        var host = new SettingsHost(store, controller, () => Loc.Instance.SetLanguage(store.Config.Language), cfg => controller.ApplyConfig(cfg), () => { });
        string suffix = $"{lang}-{(dark ? "dark" : "light")}";

        // ---- Ustawienia ----
        var settings = new SettingsWindow(host);
        Offscreen(settings, 1100, 820);
        foreach (var page in new[] { "home", "profiles", "shortcuts", "general", "about" })
        {
            settings.ShowPage(page);
            Save(settings, Path.Combine(outDir, $"settings-{page}-{suffix}.png"));
        }

        // Każdy profil (każdy tryb) na stronie profili
        settings.ShowPage("profiles");
        for (int i = 0; i < store.Config.Profiles.Count; i++)
        {
            settings.ProfileList.SelectedIndex = i;
            Pump();
            // całość edytora, nie tylko widoczna część
            Save(settings.Editor, Path.Combine(outDir, $"editor-{i + 1}-{store.Config.Profiles[i].Mode}-{suffix}.png"));
        }

        // Wąskie okno (np. kafelek w menedżerze okien)
        settings.Width = 620;
        settings.Height = 760;
        foreach (var page in new[] { "home", "profiles", "general" })
        {
            settings.ShowPage(page);
            Save(settings, Path.Combine(outDir, $"narrow-{page}-{suffix}.png"));
        }
        settings.Close();

        // ---- Samouczek ----
        var tour = new TourWindow(host, _ => { });
        Offscreen(tour, 820, 660);
        for (int i = 0; i < 5; i++)
        {
            tour.ShowStep(i);
            Save(tour, Path.Combine(outDir, $"tour-{i + 1}-{suffix}.png"));
        }
        tour.Close();

        // ---- Menu w zasobniku i podpowiedzi ----
        SaveTrayMenu(store, controller, Path.Combine(outDir, $"tray-{suffix}.png"));
        SaveOsd(new Feedback(Loc.T("osd.on"), store.Config.Profiles[0].Name, FocusMode.Spotlight), Path.Combine(outDir, $"osd-on-{suffix}.png"));
        SaveOsd(new Feedback(Profile.UnitName(TextUnit.Sentence), Loc.T("osd.unit.hint"), FocusMode.Text), Path.Combine(outDir, $"osd-unit-{suffix}.png"));
        SaveOsd(new Feedback(Loc.T("osd.dim", 75.0), store.Config.Profiles[0].Name, Glyph: Glyphs.Brightness), Path.Combine(outDir, $"osd-dim-{suffix}.png"));

        Console.WriteLine($"Saved to {outDir}");
    }

    private static void Offscreen(Window w, double width, double height)
    {
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.Left = -30000;
        w.Top = -30000;
        w.Width = width;
        w.Height = height;
        w.ShowActivated = false;
        w.ShowInTaskbar = false;
        w.Show();
        Pump();
    }

    /// <summary>Przetwórz kolejkę WPF (układ, wiązania, zdarzenia Loaded) — jak DoEvents.</summary>
    private static void Pump()
    {
        for (int i = 0; i < 3; i++)
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,
                new DispatcherOperationCallback(f =>
                {
                    ((DispatcherFrame)f!).Continue = false;
                    return null;
                }), frame);
            Dispatcher.PushFrame(frame);
        }
    }

    private static void Save(Window w, string path)
    {
        Pump();
        Save((FrameworkElement)w.Content, path);
    }

    private static void Save(FrameworkElement element, string path)
    {
        element.UpdateLayout();
        Pump();
        double width = Math.Max(1, element.ActualWidth), height = Math.Max(1, element.ActualHeight);
        const double scale = 1.0;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var background = element.TryFindResource("SolidBackgroundFillColorBaseBrush") as Brush ?? Brushes.White;
            dc.DrawRectangle(background, null, new Rect(0, 0, width, height));
            dc.DrawRectangle(new VisualBrush(element) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, new Rect(0, 0, width, height));
        }
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(width * scale), (int)Math.Ceiling(height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        encoder.Save(file);
        Console.WriteLine(path);
    }

    private static void SaveOsd(Feedback f, string path)
    {
        using var osd = new Osd();
        _ = osd.Handle;
        osd.Prepare(f.Title, f.Subtitle, f.Mode, f.Glyph, 1.25f);
        using var bmp = new System.Drawing.Bitmap(osd.Width, osd.Height);
        osd.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, osd.Width, osd.Height));
        bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        Console.WriteLine(path);
    }

    private static void SaveTrayMenu(ConfigStore store, FocusController controller, string path)
    {
        using var menu = new System.Windows.Forms.ContextMenuStrip();
        var renderer = new ModernMenuRenderer();
        var cfg = store.Config;
        var state = new TrayMenuState(true, true, controller.Profile, controller.Mode, cfg.Profiles,
            Input.DismantleKeyHandler.KeyDisplayName(cfg.DismantleKey), AxisLock.None, false);
        var noop = new TrayMenuActions(() => { }, _ => { }, _ => { }, _ => { }, () => { }, () => { }, () => { }, () => { }, () => { });
        TrayMenu.Populate(menu, renderer, state, noop);
        menu.CreateControl();
        var size = menu.GetPreferredSize(System.Drawing.Size.Empty);
        menu.Size = size;
        menu.PerformLayout();
        using var bmp = new System.Drawing.Bitmap(size.Width, size.Height);
        menu.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, size.Width, size.Height));
        bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        Console.WriteLine(path);
    }
}
