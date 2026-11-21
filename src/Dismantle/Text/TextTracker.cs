using System.Diagnostics;
using Dismantle.Config;
using Dismantle.Core;
using Dismantle.Native;
using Dismantle.Util;

namespace Dismantle.Text;

/// <summary>Czego tryb "tekst pod myszką" potrzebuje od kontrolera w danej chwili.</summary>
internal readonly record struct TextRequest(bool Active, TextUnit Unit, double PaddingDip, IReadOnlyList<MonitorInfo> Monitors);

/// <summary>
/// Wątek w tle: robi zrzut ekranu wokół kursora, rozpoznaje tekst (OCR) i wybiera
/// linię / zdanie / akapit pod kursorem. Wynik (Current) czyta wątek renderujący.
/// <list type="bullet">
/// <item>OCR uruchamia się tylko, gdy trzeba: kursor wyjechał poza zrzucony obszar albo treść się zmieniła (np. przewijanie).</item>
/// <item>Ruch myszy w obrębie zrzutu nie wymaga nowego OCR — tylko ponownego wyboru fragmentu.</item>
/// </list>
/// </summary>
internal sealed class TextTracker : IDisposable
{
    private const int TickMs = 50;
    private const int ContentCheckMs = 350;
    // Cała szerokość monitora (do 3000 px), żeby wiersze nie były ucięte z boku — ucięty wiersz psuje
    // wykrywanie końców zdań. Wysokość ograniczona, żeby OCR był szybki (~0,1–0,15 s).
    private const int RegionWidth = 3000;
    private const int RegionHeight = 1100;

    private readonly Func<TextRequest> _request;
    private readonly Action _updated;
    private readonly OcrService _ocr;
    private readonly AutoResetEvent _wake = new(false);
    private readonly Thread _thread;
    private readonly bool _debug = Environment.GetEnvironmentVariable("DISMANTLE_DEBUG_TEXT") == "1";
    private volatile bool _stop;
    private volatile TextSelection? _current;
    private int _pendingNav;

    private TextSnapshot? _snapshot;
    private int _snapshotVersion;
    private int _selectionVersion = -1;
    private double _selectionPad = -1;
    private long _lastContentCheck;
    private bool _hasOverride;
    private double _overrideX, _overrideY;
    private int _overrideMouseX, _overrideMouseY;
    private TextUnit _lastUnit;

    public TextTracker(Func<TextRequest> request, Action updated)
    {
        _request = request;
        _updated = updated;
        _ocr = new OcrService();
        _thread = new Thread(Run) { IsBackground = true, Name = "Dismantle OCR", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    public bool OcrAvailable => _ocr.Available;
    public string OcrDescription => _ocr.Description;

    /// <summary>Aktualnie zaznaczony fragment (albo null, gdy pod kursorem nie ma tekstu).</summary>
    public TextSelection? Current => _current;

    public void Wake() => _wake.Set();

    /// <summary>Przejdź do następnego (+1) / poprzedniego (-1) fragmentu — klawiszami, bez ruszania myszą.</summary>
    public void Navigate(int dir)
    {
        Interlocked.Exchange(ref _pendingNav, Math.Sign(dir));
        _wake.Set();
    }

    private void Run()
    {
        while (!_stop)
        {
            var req = _request();
            if (!req.Active)
            {
                if (_current is not null)
                {
                    _current = null;
                    _snapshot = null;
                    _hasOverride = false;
                }
                _wake.WaitOne();
                continue;
            }

            try
            {
                Tick(req);
            }
            catch (Exception ex)
            {
                Log.Write($"OCR: {ex.Message}");
                _snapshot = null;
                Thread.Sleep(500);
            }
            _wake.WaitOne(TickMs);
        }
    }

    private void Tick(TextRequest req)
    {
        if (!_ocr.Available || req.Monitors.Count == 0) return;

        Win32.GetCursorPos(out var mouse);

        // Nawigacja klawiszami ustawia "wirtualny kursor" do czasu, aż ruszysz myszą.
        if (_hasOverride && (Math.Abs(mouse.X - _overrideMouseX) > 12 || Math.Abs(mouse.Y - _overrideMouseY) > 12))
            _hasOverride = false;

        double x = _hasOverride ? _overrideX : mouse.X;
        double y = _hasOverride ? _overrideY : mouse.Y;
        var monitor = Monitors.FromPoint(req.Monitors, x, y);
        double pad = req.PaddingDip * monitor.Scale;

        bool unitChanged = req.Unit != _lastUnit;
        _lastUnit = req.Unit;

        // 1. Czy potrzebny nowy zrzut + OCR?
        bool needOcr = _snapshot is null || !Inside(_snapshot.Region, monitor.Bounds, x, y, 120);
        if (!needOcr && Stopwatch.GetElapsedTime(_lastContentCheck).TotalMilliseconds >= ContentCheckMs)
        {
            var r = _snapshot!.Region;
            var check = ScreenCapture.Capture((int)r.Left, (int)r.Top, (int)r.Width, (int)r.Height);
            _lastContentCheck = Stopwatch.GetTimestamp();
            if (check is not null && ContentChanged(check, _snapshot, _current))
            {
                Recognize(check);
                unitChanged = true;
            }
        }
        if (needOcr) Recognize(CaptureAround(x, y, monitor));
        if (_snapshot is null) return;

        // 2. Nawigacja klawiszami
        int nav = Interlocked.Exchange(ref _pendingNav, 0);
        if (nav != 0)
        {
            var from = _current ?? TextLayout.SelectAt(_snapshot, x, y, req.Unit, pad);
            if (from is not null)
            {
                if (from.Unit != req.Unit) from = TextLayout.SelectAt(_snapshot, from.AnchorX, from.AnchorY, req.Unit, pad) ?? from;
                var next = TextLayout.Step(_snapshot, from, nav, pad);
                if (next is null)
                {
                    // Poza zrzutem — zrób nowy zrzut przesunięty w tę stronę i spróbuj jeszcze raz.
                    double probeY = nav > 0 ? from.Bounds.Bottom + RegionHeight * 0.35 : from.Bounds.Top - RegionHeight * 0.35;
                    var probeMonitor = Monitors.FromPoint(req.Monitors, from.Bounds.CenterX, probeY);
                    Recognize(CaptureAround(from.Bounds.CenterX, probeY, probeMonitor));
                    if (_snapshot is not null) next = TextLayout.Step(_snapshot, from, nav, pad);
                }
                if (next is not null)
                {
                    _selectionVersion = _snapshotVersion;
                    _selectionPad = pad;
                    _hasOverride = true;
                    _overrideX = next.AnchorX;
                    _overrideY = next.AnchorY;
                    _overrideMouseX = mouse.X;
                    _overrideMouseY = mouse.Y;
                    Publish(next);
                }
            }
            return;
        }

        // 3. Fragment pod kursorem (albo pod "wirtualnym kursorem").
        //    Histereza: dopóki kursor jest w obecnym fragmencie (z marginesem), nie przeskakuj na sąsiedni —
        //    inaczej drobne drganie myszy na granicy dwóch zdań powodowałoby miganie.
        var current = _current;
        if (!unitChanged && current is not null && current.Unit == req.Unit &&
            _selectionVersion == _snapshotVersion && Math.Abs(_selectionPad - pad) < 0.5 &&
            current.Rects.Any(r => r.Contains(x, y)))
            return;

        var sel = TextLayout.SelectAt(_snapshot, x, y, req.Unit, pad);
        _selectionVersion = _snapshotVersion;
        _selectionPad = pad;
        if (sel is null)
        {
            // Kursor obok tekstu (np. na marginesie): zostaw ostatni fragment, jeśli jest blisko.
            var cur = _current;
            if (cur is not null && !unitChanged && TextLayout.Distance(cur.Bounds, x, y) < 3 * cur.LineHeight) return;
            Publish(null);
            return;
        }
        Publish(sel);
    }

    private void Publish(TextSelection? sel)
    {
        var old = _current;
        if (sel is null && old is null) return;
        if (sel is not null && sel.SameAs(old)) return;
        _current = sel;
        if (_debug)
        {
            var rects = sel is null ? "-" : string.Join(" ", sel.Rects.Select(r => $"[{r.Left:0},{r.Top:0},{r.Right:0},{r.Bottom:0}]"));
            Log.Write($"TEXT {sel?.Unit} {rects} \"{Shorten(sel?.Text)}\"");
        }
        _updated();
    }

    private static string Shorten(string? s) => s is null ? string.Empty : s.Length <= 80 ? s : s[..80] + "…";

    /// <summary>
    /// Czy treść zmieniła się na tyle, żeby ponowić OCR: zmienił się spory kawałek zrzutu (przewijanie,
    /// nowa strona) albo coś obok podświetlonego tekstu. Drobne animacje gdzie indziej (kręciołek,
    /// zegar, migający kursor) nie uruchamiają OCR — oszczędza to procesor.
    /// </summary>
    private static bool ContentChanged(CapturedImage check, TextSnapshot snapshot, TextSelection? selection)
    {
        var tiles = check.TileFingerprints();
        if (tiles.Length != snapshot.Tiles.Length) return true;
        int changed = 0;
        bool nearSelection = false;
        RectD near = selection is null ? default : new RectD(
            selection.Bounds.Left - selection.LineHeight, selection.Bounds.Top - selection.LineHeight,
            selection.Bounds.Right + selection.LineHeight, selection.Bounds.Bottom + selection.LineHeight);
        for (int i = 0; i < tiles.Length; i++)
        {
            if (tiles[i] == snapshot.Tiles[i]) continue;
            changed++;
            if (selection is null) continue;
            var t = check.TileRect(i);
            if (t.Left < near.Right && t.Right > near.Left && t.Top < near.Bottom && t.Bottom > near.Top) nearSelection = true;
        }
        return nearSelection || changed > tiles.Length * 0.08;
    }

    private void Recognize(CapturedImage? image)
    {
        if (image is null) return;
        var sw = Stopwatch.StartNew();
        var lines = _ocr.Recognize(image);
        var region = new RectD(image.Left, image.Top, image.Left + image.Width, image.Top + image.Height);
        _snapshot = TextLayout.Build(region, lines, image.TileFingerprints(), image);
        _snapshotVersion++;
        _lastContentCheck = Stopwatch.GetTimestamp();
        if (_debug) Log.Write($"OCR {image.Width}x{image.Height} @({image.Left},{image.Top}): {lines.Count} linii, {_snapshot.Paragraphs.Count} akapitów, {sw.ElapsedMilliseconds} ms");
    }

    private static CapturedImage? CaptureAround(double x, double y, MonitorInfo monitor)
    {
        var m = monitor.Bounds;
        int w = (int)Math.Min(RegionWidth, m.Width);
        int h = (int)Math.Min(RegionHeight, m.Height);
        int left = (int)Math.Clamp(x - w / 2.0, m.Left, m.Right - w);
        int top = (int)Math.Clamp(y - h / 2.0, m.Top, m.Bottom - h);
        return ScreenCapture.Capture(left, top, w, h);
    }

    /// <summary>
    /// Czy punkt leży w zrzuconym obszarze, z zapasem od krawędzi (żeby akapit nie był ucięty).
    /// Przy krawędzi monitora zapas nie jest potrzebny — dalej i tak nic nie ma.
    /// </summary>
    private static bool Inside(RectD r, RectD monitor, double x, double y, double margin)
    {
        double ml = r.Left <= monitor.Left ? 0 : margin;
        double mr = r.Right >= monitor.Right ? 0 : margin;
        double mt = r.Top <= monitor.Top ? 0 : margin;
        double mb = r.Bottom >= monitor.Bottom ? 0 : margin;
        return x >= r.Left + ml && x <= r.Right - mr && y >= r.Top + mt && y <= r.Bottom - mb;
    }

    public void Dispose()
    {
        _stop = true;
        _wake.Set();
        _thread.Join(2000);
        _wake.Dispose();
    }
}
