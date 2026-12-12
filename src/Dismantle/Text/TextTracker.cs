using System.Diagnostics;
using Dismantle.Config;
using Dismantle.Core;
using Dismantle.Diagnostics;
using Dismantle.Native;
using Dismantle.Util;

namespace Dismantle.Text;

/// <summary>Czego tryb "tekst pod myszką" potrzebuje od kontrolera w danej chwili.</summary>
internal readonly record struct TextRequest(
    bool Active, TextUnit Unit, double PaddingDip, IReadOnlyList<MonitorInfo> Monitors,
    string? OcrLanguage = null, string? UiLanguage = null);

/// <summary>
/// Wątek w tle: robi zrzut ekranu wokół kursora, rozpoznaje tekst (OCR) i wybiera
/// linię / zdanie / akapit pod kursorem. Wynik (Current) czyta wątek renderujący.
/// <list type="bullet">
/// <item>OCR uruchamia się tylko, gdy trzeba: kursor wyjechał poza zrzucony obszar albo treść się zmieniła (np. przewijanie).</item>
/// <item>Ruch myszy w obrębie zrzutu nie wymaga nowego OCR - tylko ponownego wyboru fragmentu.</item>
/// </list>
/// </summary>
internal sealed class TextTracker : IDisposable
{
    private const int TickMs = 50;
    // Sprawdzanie, czy treść się zmieniła (przewijanie): często, gdy coś się dzieje, rzadziej, gdy ekran stoi.
    private const int ContentCheckMs = 350;
    private const int ContentCheckIdleMs = 1200;
    // Cała szerokość monitora (do 3000 px), żeby wiersze nie były ucięte z boku - ucięty wiersz psuje
    // wykrywanie końców zdań. Wysokość ograniczona, żeby OCR był szybki (~0,1-0,15 s).
    private const int RegionWidth = 3000;
    private const int RegionHeight = 1100;
    // Bardzo mały tekst (linie niższe niż ~11 px) OCR czyta dobrze dopiero w powiększeniu 2×.
    private const double SmallTextHeight = 11;
    private const int ZoomRegionWidth = 1280;
    private const int ZoomRegionHeight = 960;

    private readonly Func<TextRequest> _request;
    private readonly Action _updated;
    private OcrService? _ocr;          // tworzony przy pierwszym użyciu (model języka zajmuje pamięć)
    private (string? Ocr, string? Ui) _ocrLanguages; // języki, z którymi powstał _ocr
    private readonly AutoResetEvent _wake = new(false);
    private readonly Thread _thread;
    private readonly CaptureSurface _surface = new(); // jeden bufor zrzutu na wszystkie sprawdzenia i OCR
    // Liczniki do `dismantle text` / `dismantle state`
    private long _ocrPasses;
    private long _zoomPasses;
    private double _lastOcrMs;
    private int _lastScale = 1;
    private string? _lastError;
    private volatile bool _stop;
    private volatile TextSelection? _current;
    private int _pendingNav;

    private TextSnapshot? _snapshot;
    private int _snapshotVersion;
    private int _selectionVersion = -1;
    private double _selectionPad = -1;
    private long _lastContentCheck;
    private int _unchangedChecks;
    private int _lastMouseX = int.MinValue, _lastMouseY;
    private bool _hasOverride;
    private double _overrideX, _overrideY;
    private int _overrideMouseX, _overrideMouseY;
    private TextUnit _lastUnit;

    public TextTracker(Func<TextRequest> request, Action updated)
    {
        _request = request;
        _updated = updated;
        _thread = new Thread(Run) { IsBackground = true, Name = "Dismantle OCR", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    /// <summary>Wywoływane, gdy w Windows nie ma żadnego języka OCR (tryb tekstu nie może działać).</summary>
    public event Action? OcrUnavailable;

    /// <summary>Aktualnie zaznaczony fragment (albo null, gdy pod kursorem nie ma tekstu).</summary>
    public TextSelection? Current => _current;

    /// <summary>Stan do diagnostyki: język OCR, ostatni zrzut, liczba przebiegów, czasy, zaznaczenie.</summary>
    public object Stats
    {
        get
        {
            var snap = _snapshot;
            var sel = _current;
            return new
            {
                running = _thread.IsAlive,
                engineLoaded = _ocr is not null,
                ocrLanguage = _ocr?.LanguageTag,
                ocrAvailable = _ocr?.Available,
                ocrPasses = Interlocked.Read(ref _ocrPasses),
                zoomPasses = Interlocked.Read(ref _zoomPasses),
                lastOcrMs = Math.Round(_lastOcrMs, 1),
                lastScale = _lastScale,
                lastError = _lastError,
                region = snap is null ? null : $"{snap.Region.Left:0},{snap.Region.Top:0},{snap.Region.Right:0},{snap.Region.Bottom:0}",
                lines = snap?.Lines.Count,
                paragraphs = snap?.Paragraphs.Count,
                selection = sel is null ? null : new
                {
                    unit = sel.Unit,
                    text = sel.Text,
                    rects = sel.Rects.Select(r => $"{r.Left:0},{r.Top:0},{r.Right:0},{r.Bottom:0}").ToArray(),
                    lineHeight = Math.Round(sel.LineHeight, 1),
                },
            };
        }
    }

    public void Wake() => _wake.Set();

    /// <summary>Przejdź do następnego (+1) / poprzedniego (-1) fragmentu - klawiszami, bez ruszania myszą.</summary>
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
                _surface.Release(); // poza trybem tekstu bufor zrzutu (do 13 MB) nie jest potrzebny
                // Po 2 min bez trybu tekstu oddaj pamięć silnika OCR (z modelem języka).
                if (!_wake.WaitOne(_ocr is null ? Timeout.Infinite : 120_000))
                {
                    Log.Debug(LogCat.Ocr, "OCR engine released after 2 minutes outside text mode");
                    _ocr = null;
                    _snapshot = null;
                    MemoryTrimmer.TrimSoon();
                }
                continue;
            }

            try
            {
                Tick(req);
            }
            catch (Exception ex)
            {
                _lastError = $"{ex.GetType().Name}: {ex.Message}";
                Diag.Unexpected(ex, LogCat.Ocr, "running a text recognition pass", canThrow: false, code: ErrorCodes.OcrFailed);
                _snapshot = null;
                Thread.Sleep(500);
            }
            _wake.WaitOne(TickMs);
        }
    }

    private void Tick(TextRequest req)
    {
        if (req.Monitors.Count == 0) return;

        // Silnik OCR powstaje przy pierwszym użyciu albo po zmianie języka w ustawieniach.
        var languages = (req.OcrLanguage, req.UiLanguage);
        if (_ocr is null || languages != _ocrLanguages)
        {
            _ocr = new OcrService(req.OcrLanguage, req.UiLanguage);
            _ocrLanguages = languages;
            _snapshot = null;
            if (_ocr.Available)
                Log.Info(LogCat.Ocr, "OCR engine created", new { language = _ocr.LanguageTag, requested = req.OcrLanguage, uiLanguage = req.UiLanguage });
            else
            {
                Log.Warn(LogCat.Ocr, "No OCR language is installed in Windows; text mode falls back to a plain rectangle",
                    new { installed = OcrService.AvailableLanguages(), requested = req.OcrLanguage }, code: ErrorCodes.OcrUnavailable.Id);
                OcrUnavailable?.Invoke();
            }
        }
        if (!_ocr.Available) return;

        Win32.GetCursorPos(out var mouse);
        bool mouseMoved = mouse.X != _lastMouseX || mouse.Y != _lastMouseY;
        _lastMouseX = mouse.X;
        _lastMouseY = mouse.Y;
        if (mouseMoved) _unchangedChecks = 0;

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
        // Gdy przez kilka sprawdzeń nic się nie zmienia, sprawdzaj rzadziej (mniej CPU przy spokojnym czytaniu).
        double checkEvery = _unchangedChecks >= 4 ? ContentCheckIdleMs : ContentCheckMs;
        if (!needOcr && Stopwatch.GetElapsedTime(_lastContentCheck).TotalMilliseconds >= checkEvery)
        {
            var r = _snapshot!.Region;
            bool grabbed = _surface.Grab((int)r.Left, (int)r.Top, (int)r.Width, (int)r.Height);
            _lastContentCheck = Stopwatch.GetTimestamp();
            if (grabbed && ContentChanged(_surface.Fingerprints(), r, _snapshot, _current))
            {
                Recognize(_surface.Copy(), x, y);
                unitChanged = true;
                _unchangedChecks = 0;
            }
            else
            {
                _unchangedChecks++;
            }
        }
        if (needOcr) Recognize(CaptureAround(x, y, monitor), x, y);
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
                    // Poza zrzutem - zrób nowy zrzut przesunięty w tę stronę i spróbuj jeszcze raz.
                    double probeY = nav > 0 ? from.Bounds.Bottom + RegionHeight * 0.35 : from.Bounds.Top - RegionHeight * 0.35;
                    var probeMonitor = Monitors.FromPoint(req.Monitors, from.Bounds.CenterX, probeY);
                    Recognize(CaptureAround(from.Bounds.CenterX, probeY, probeMonitor), from.Bounds.CenterX, probeY);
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
        //    Histereza: dopóki kursor jest w obecnym fragmencie (z marginesem), nie przeskakuj na sąsiedni -
        //    inaczej drobne drganie myszy na granicy dwóch zdań powodowałoby miganie.
        var current = _current;
        if (!unitChanged && current is not null && current.Unit == req.Unit &&
            _selectionVersion == _snapshotVersion && Math.Abs(_selectionPad - pad) < 0.5 &&
            ContainsPoint(current.Rects, x, y))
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

    /// <summary>Czy punkt leży w którymś prostokącie (pętla zamiast LINQ: to sprawdzenie jest w każdym takcie).</summary>
    private static bool ContainsPoint(IReadOnlyList<RectD> rects, double x, double y)
    {
        for (int i = 0; i < rects.Count; i++)
            if (rects[i].Contains(x, y)) return true;
        return false;
    }

    private void Publish(TextSelection? sel)
    {
        var old = _current;
        if (sel is null && old is null) return;
        if (sel is not null && sel.SameAs(old)) return;
        _current = sel;
        if (Log.IsEnabled(LogLevel.Trace, LogCat.Text))
        {
            var rects = sel is null ? "-" : string.Join(" ", sel.Rects.Select(r => $"[{r.Left:0},{r.Top:0},{r.Right:0},{r.Bottom:0}]"));
            Log.Trace(LogCat.Text, "Selection changed", new { unit = sel?.Unit, rects, text = Shorten(sel?.Text) });
        }
        _updated();
    }

    private static string Shorten(string? s) => s is null ? string.Empty : s.Length <= 80 ? s : s[..80] + "…";

    /// <summary>
    /// Czy treść zmieniła się na tyle, żeby ponowić OCR: zmienił się spory kawałek zrzutu (przewijanie,
    /// nowa strona) albo coś obok podświetlonego tekstu. Drobne animacje gdzie indziej (kręciołek,
    /// zegar, migający kursor) nie uruchamiają OCR - oszczędza to procesor.
    /// </summary>
    private static bool ContentChanged(ulong[] tiles, RectD region, TextSnapshot snapshot, TextSelection? selection)
    {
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
            var t = CapturedImage.TileRect(i, region.Left, region.Top, region.Width, region.Height);
            if (t.Left < near.Right && t.Right > near.Left && t.Top < near.Bottom && t.Bottom > near.Top) nearSelection = true;
        }
        return nearSelection || changed > tiles.Length * 0.08;
    }

    private void Recognize(CapturedImage? image, double x, double y)
    {
        if (image is null || _ocr is null) return;
        var sw = Stopwatch.StartNew();
        var img = image;
        var lines = RecognizeAdaptive(_ocr, ref img, x, y, out int scale);
        var region = new RectD(img.Left, img.Top, img.Left + img.Width, img.Top + img.Height);
        _snapshot = TextLayout.Build(region, lines, img.TileFingerprints(), img);
        _snapshotVersion++;
        _lastContentCheck = Stopwatch.GetTimestamp();
        _lastOcrMs = sw.Elapsed.TotalMilliseconds;
        _lastScale = scale;
        _lastError = null;
        Interlocked.Increment(ref _ocrPasses);
        if (scale > 1) Interlocked.Increment(ref _zoomPasses);
        if (Log.IsEnabled(LogLevel.Debug, LogCat.Ocr))
            Log.Debug(LogCat.Ocr, "OCR pass", new { region = $"{img.Left},{img.Top} {img.Width}x{img.Height}", scale, lines = lines.Count, paragraphs = _snapshot.Paragraphs.Count, ms = Math.Round(_lastOcrMs, 1) });
    }

    /// <summary>
    /// OCR zrzutu; gdy tekst w pobliżu (x, y) jest bardzo mały, drugi raz - w 2× powiększonym wycinku wokół
    /// tego punktu (wtedy <paramref name="image"/> wskazuje na wycinek). Używa tego też diagnostyka.
    /// </summary>
    internal static List<OcrLineInfo> RecognizeAdaptive(OcrService ocr, ref CapturedImage image, double x, double y, out int scale)
    {
        scale = 1;
        var lines = ocr.Recognize(image);
        if (TypicalHeightNear(lines, y) is not { } h || h >= SmallTextHeight) return lines;

        int maxSide = Math.Max(256, OcrService.MaxDimension / 2);
        var crop = Crop(image, x, y, Math.Min(ZoomRegionWidth, maxSide), Math.Min(ZoomRegionHeight, maxSide));
        var fine = ocr.Recognize(crop, 2);
        if (fine.Count == 0) return lines;
        image = crop;
        scale = 2;
        return fine;
    }

    /// <summary>Typowa (środkowa) wysokość linii blisko danego miejsca - miara wielkości czcionki.</summary>
    private static double? TypicalHeightNear(List<OcrLineInfo> lines, double y)
    {
        var heights = lines.Where(l => Math.Abs(l.Rect.CenterY - y) < 300).Select(l => l.Height).OrderBy(v => v).ToList();
        if (heights.Count == 0) heights = lines.Select(l => l.Height).OrderBy(v => v).ToList();
        return heights.Count == 0 ? null : heights[heights.Count / 2];
    }

    private static CapturedImage Crop(CapturedImage image, double cx, double cy, int maxW, int maxH)
    {
        int w = Math.Min(maxW, image.Width), h = Math.Min(maxH, image.Height);
        if (w == image.Width && h == image.Height) return image;
        int x0 = (int)Math.Clamp(cx - image.Left - w / 2.0, 0, image.Width - w);
        int y0 = (int)Math.Clamp(cy - image.Top - h / 2.0, 0, image.Height - h);
        var px = new byte[w * h * 4];
        for (int row = 0; row < h; row++)
            Buffer.BlockCopy(image.Pixels, ((y0 + row) * image.Width + x0) * 4, px, row * w * 4, w * 4);
        return new CapturedImage { Left = image.Left + x0, Top = image.Top + y0, Width = w, Height = h, Pixels = px };
    }

    private CapturedImage? CaptureAround(double x, double y, MonitorInfo monitor)
    {
        var m = monitor.Bounds;
        int w = (int)Math.Min(RegionWidth, m.Width);
        int h = (int)Math.Min(RegionHeight, m.Height);
        int left = (int)Math.Clamp(x - w / 2.0, m.Left, m.Right - w);
        int top = (int)Math.Clamp(y - h / 2.0, m.Top, m.Bottom - h);
        return _surface.Capture(left, top, w, h);
    }

    /// <summary>
    /// Czy punkt leży w zrzuconym obszarze, z zapasem od krawędzi (żeby akapit nie był ucięty).
    /// Przy krawędzi monitora zapas nie jest potrzebny - dalej i tak nic nie ma.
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
        if (!_thread.IsAlive) _surface.Dispose(); // tylko gdy wątek OCR już nie używa bufora
    }
}
