using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Dismantle.Config;

namespace Dismantle.UI.Controls;

/// <summary>
/// Podgląd profilu: mały „ekran” z przykładową stroną tekstu i drugim oknem, przyciemniony dokładnie tak
/// jak prawdziwa nakładka - ta sama matematyka co w shaderze (zaokrąglone prostokąty, miękka krawędź,
/// obwódka, poświata), liczona na procesorze tylko wtedy, gdy coś się zmienia.
/// Najedź myszą, a jasny fragment pójdzie za kursorem; <see cref="AutoPlay"/> „czyta” stronę sam.
/// </summary>
public sealed class ProfilePreview : FrameworkElement
{
    // Podgląd udaje ekran o szerokości 1280 jednostek (≈ DIP prawdziwego ekranu); wysokość wynika z proporcji.
    private const double VirtualWidth = 1280;
    private const double LineHeight = 27;     // odstęp między liniami tekstu
    private const double TextHeight = 17;     // wysokość linii tekstu (jak prostokąt z OCR)
    private const double BarHeight = 11;      // grubość „słowa”

    private sealed class Line
    {
        public double Y;                                    // środek linii
        public readonly List<(double X, double W)> Words = new();
        public int FirstWord;                               // numer pierwszego słowa w akapicie
        public double Left => Words[0].X;
        public double Right => Words[^1].X + Words[^1].W;
    }

    private sealed class Paragraph
    {
        public readonly List<Line> Lines = new();
        public readonly List<(int Start, int End)> Sentences = new(); // numery słów (włącznie)
        public Rect Bounds;
        public int WordCount;
    }

    private readonly List<Paragraph> _paragraphs = new();
    private Rect _reader, _notes, _heading, _image, _notesList;
    private double _virtualHeight;
    private double _layoutForHeight = -1;
    private DrawingGroup? _desktop; // pulpit z oknami i tekstem: rysowany raz na układ, potem tylko odtwarzany

    private Profile? _profile;
    private FocusMode? _modeOverride;
    private TextUnit? _unitOverride;

    private Point _cursor;              // gdzie jest „kursor” (jednostki wirtualne)
    private bool _hover;
    private Point _anchor;              // kotwica ze strefą martwą
    private bool _hasAnchor;
    private double _lockX;
    private List<Rect> _current = new();
    private List<Rect> _target = new();
    private double _currentRadius;
    private bool _animating;
    private TimeSpan _lastFrame = TimeSpan.Zero;
    private double _autoT;

    private WriteableBitmap? _bitmap;
    private int[] _pixels = [];
    private bool _dirty = true;

    public ProfilePreview()
    {
        ClipToBounds = true;
        Focusable = false;
        IsVisibleChanged += (_, _) => UpdateAnimation();
        Unloaded += (_, _) => StopAnimation();
        Loaded += (_, _) => UpdateAnimation();
    }

    /// <summary>Profil do pokazania (po zmianie ustawień wywołaj <see cref="Refresh"/>).</summary>
    public Profile? Profile
    {
        get => _profile;
        set
        {
            _profile = value;
            Refresh();
        }
    }

    /// <summary>Pokaż inny tryb niż w profilu (samouczek).</summary>
    public FocusMode? ModeOverride
    {
        get => _modeOverride;
        set
        {
            _modeOverride = value;
            _hasAnchor = false;
            Refresh();
        }
    }

    public TextUnit? UnitOverride
    {
        get => _unitOverride;
        set
        {
            _unitOverride = value;
            Refresh();
        }
    }

    /// <summary>Kursor sam „czyta” stronę, gdy mysz nie jest nad podglądem.</summary>
    public bool AutoPlay { get; set; }

    private FocusMode Mode => _modeOverride ?? _profile?.Mode ?? FocusMode.Spotlight;
    private TextUnit Unit => _unitOverride ?? _profile?.TextUnit ?? TextUnit.Paragraph;

    /// <summary>Ustawienia profilu się zmieniły - przelicz i narysuj od nowa.</summary>
    public void Refresh()
    {
        _dirty = true;
        UpdateTargets(snap: false);
        InvalidateVisual();
        UpdateAnimation();
    }

    // ---------------- Mysz ----------------

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        double s = Scale;
        if (s <= 0) return;
        var p = e.GetPosition(this);
        if (!_hover) _lockX = p.X / s;
        _hover = true;
        _cursor = new Point(p.X / s, p.Y / s);
        Cursor = Cursors.None;
        UpdateTargets(snap: false);
        InvalidateVisual();
        UpdateAnimation();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = false;
        Cursor = null;
        _cursor = RestingPoint();
        UpdateTargets(snap: false);
        InvalidateVisual();
        UpdateAnimation();
    }

    // ---------------- Układ przykładowej strony ----------------

    private double Scale => ActualWidth > 0 ? ActualWidth / VirtualWidth : 0;

    /// <summary>Policz układ strony dla bieżącego rozmiaru. Zwraca true, gdy układ się zmienił.</summary>
    private bool EnsureLayout()
    {
        double s = Scale;
        if (s <= 0) return false;
        double vh = ActualHeight / s;
        if (Math.Abs(vh - _layoutForHeight) < 0.5) return false;
        _layoutForHeight = vh;
        _desktop = null; // nowy układ - pulpit narysuje się od nowa
        _virtualHeight = vh;

        _reader = new Rect(40, 34, 840, Math.Max(200, vh - 34 - 30));
        _notes = new Rect(904, 70, 336, Math.Max(150, vh * 0.62));

        double left = 96, right = 640;
        double y = _reader.Top + 34 + 34;
        _heading = new Rect(left, y - 2, 360, 24);
        y += 54;

        _paragraphs.Clear();
        var random = new Random(7);
        int[] lineCounts = [4, 5, 4, 4];
        for (int pi = 0; pi < lineCounts.Length; pi++)
        {
            var para = new Paragraph();
            int word = 0;
            bool withImage = pi == 1;
            double lineRight = withImage ? right : right;
            for (int li = 0; li < lineCounts[pi]; li++)
            {
                var line = new Line { Y = y, FirstWord = word };
                bool last = li == lineCounts[pi] - 1;
                double limit = last ? left + (lineRight - left) * (0.45 + random.NextDouble() * 0.25) : lineRight;
                double x = left;
                while (true)
                {
                    double w = 26 + random.NextDouble() * 62;
                    if (x + w > limit && line.Words.Count > 0) break;
                    line.Words.Add((x, Math.Min(w, limit - x)));
                    x += w + 10;
                    word++;
                    if (x >= limit) break;
                }
                para.Lines.Add(line);
                y += LineHeight;
            }
            para.WordCount = word;

            // Zdania o różnej długości (w słowach), jak w prawdziwym tekście
            int[] lengths = [9, 14, 6, 11, 8, 13, 7];
            int start = 0, k = pi;
            while (start < word)
            {
                int end = Math.Min(word - 1, start + lengths[k++ % lengths.Length] - 1);
                para.Sentences.Add((start, end));
                start = end + 1;
            }

            var first = para.Lines[0];
            double top = first.Y - TextHeight / 2, bottom = para.Lines[^1].Y + TextHeight / 2;
            double maxRight = para.Lines.Max(l => l.Right);
            para.Bounds = new Rect(left, top, maxRight - left, bottom - top);
            _paragraphs.Add(para);
            y += 20;
        }

        var p2 = _paragraphs[1].Bounds;
        _image = new Rect(672, p2.Top - 30, 176, 128);
        _notesList = new Rect(_notes.Left + 24, _notes.Top + 30 + 24, _notes.Width - 48, 5 * 30);

        if (!_hover) _cursor = RestingPoint();
        _hasAnchor = false;
        _current.Clear();
        return true;
    }

    /// <summary>Miejsce „kursora”, gdy mysz jest poza podglądem: tam, gdzie tryb wygląda najlepiej.</summary>
    private Point RestingPoint()
    {
        if (_paragraphs.Count == 0) return new Point(VirtualWidth / 2, 200);
        return Mode switch
        {
            FocusMode.Element => new Point(_image.Left + _image.Width * 0.55, _image.Top + _image.Height * 0.5),
            FocusMode.ActiveWindow => new Point(_reader.Left + 300, _paragraphs[0].Lines[1].Y),
            _ => new Point(330, _paragraphs[0].Lines[1].Y),
        };
    }

    // ---------------- Dokąd mają trafić jasne okienka ----------------

    private void UpdateTargets(bool snap)
    {
        EnsureLayout();
        var p = _profile;
        if (p is null || _paragraphs.Count == 0)
        {
            _target = new();
            return;
        }

        var cursor = _cursor;
        var targets = new List<Rect>(4);
        double pad = p.TextPadding;

        switch (Mode)
        {
            case FocusMode.Spotlight:
            {
                var a = Anchor(cursor, p);
                targets.Add(FromCenter(a.X + p.OffsetX, a.Y + p.OffsetY, p.Width, p.Height));
                break;
            }
            case FocusMode.Ruler:
            {
                var a = Anchor(cursor, p);
                var span = p.RulerSpan == RulerSpan.Monitor ? new Rect(0, 0, VirtualWidth, _virtualHeight) : WindowAt(cursor) ?? new Rect(0, 0, VirtualWidth, _virtualHeight);
                double cy = a.Y + p.OffsetY;
                targets.Add(new Rect(span.Left, cy - p.Height / 2, span.Width, p.Height));
                break;
            }
            case FocusMode.Text:
            {
                if (!TextAt(cursor, pad, targets))
                {
                    var a = Anchor(cursor, p);
                    targets.Add(FromCenter(a.X, a.Y, p.Width, p.Height));
                }
                break;
            }
            case FocusMode.Element:
            {
                var element = ElementAt(cursor);
                if (element is { } r) targets.Add(Inflate(r, pad));
                else
                {
                    var a = Anchor(cursor, p);
                    targets.Add(FromCenter(a.X, a.Y, p.Width, p.Height));
                }
                break;
            }
            default:
                targets.Add(WindowAt(cursor) ?? _reader);
                break;
        }

        _target = targets;
        _currentRadius = p.CornerRadius;
        if (snap || _current.Count != _target.Count) _current = [.. _target];
        _dirty = true;
    }

    private Point Anchor(Point cursor, Profile p)
    {
        double x = p.AxisLock == AxisLock.Vertical && _hover ? _lockX : cursor.X;
        double y = cursor.Y;
        if (!_hasAnchor)
        {
            _anchor = new Point(x, y);
            _hasAnchor = true;
            return _anchor;
        }
        if (p.AxisLock == AxisLock.Horizontal && _hover) y = _anchor.Y;
        double dx = x - _anchor.X, dy = y - _anchor.Y;
        if (dx * dx + dy * dy > p.DeadZone * p.DeadZone) _anchor = new Point(x, y);
        return _anchor;
    }

    private bool TextAt(Point c, double pad, List<Rect> output)
    {
        foreach (var para in _paragraphs)
        {
            var band = new Rect(para.Bounds.Left - 24, para.Bounds.Top - 6, para.Bounds.Width + 48, para.Bounds.Height + 12);
            if (!band.Contains(c)) continue;

            var line = para.Lines.OrderBy(l => Math.Abs(l.Y - c.Y)).First();
            switch (Unit)
            {
                case TextUnit.Line:
                    output.Add(Inflate(new Rect(line.Left, line.Y - TextHeight / 2, line.Right - line.Left, TextHeight), pad));
                    return true;
                case TextUnit.Paragraph:
                    output.Add(Inflate(para.Bounds, pad));
                    return true;
                default:
                {
                    int word = NearestWord(line, c.X);
                    var (start, end) = para.Sentences.First(s => word >= s.Start && word <= s.End);
                    foreach (var l in para.Lines)
                    {
                        int first = Math.Max(start, l.FirstWord) - l.FirstWord;
                        int last = Math.Min(end, l.FirstWord + l.Words.Count - 1) - l.FirstWord;
                        if (first > last || first >= l.Words.Count || last < 0) continue;
                        double x0 = l.Words[first].X, x1 = l.Words[last].X + l.Words[last].W;
                        output.Add(Inflate(new Rect(x0, l.Y - TextHeight / 2, x1 - x0, TextHeight), Math.Min(pad, 6)));
                    }
                    return output.Count > 0;
                }
            }
        }
        return false;
    }

    private static int NearestWord(Line line, double x)
    {
        int best = 0;
        double bestDist = double.MaxValue;
        for (int i = 0; i < line.Words.Count; i++)
        {
            var (wx, ww) = line.Words[i];
            double d = x < wx ? wx - x : x > wx + ww ? x - wx - ww : 0;
            if (d < bestDist)
            {
                bestDist = d;
                best = i;
            }
        }
        return line.FirstWord + best;
    }

    private Rect? ElementAt(Point c)
    {
        if (_image.Contains(c)) return _image;
        if (Inflate(_heading, 8).Contains(c)) return _heading;
        foreach (var para in _paragraphs)
            if (Inflate(para.Bounds, 8).Contains(c)) return para.Bounds;
        if (_notesList.Contains(c)) return _notesList;
        return WindowAt(c);
    }

    private Rect? WindowAt(Point c)
    {
        if (_notes.Contains(c)) return _notes;
        if (_reader.Contains(c)) return _reader;
        return null;
    }

    private static Rect FromCenter(double cx, double cy, double w, double h) => new(cx - w / 2, cy - h / 2, w, h);

    private static Rect Inflate(Rect r, double by) => new(r.X - by, r.Y - by, r.Width + 2 * by, r.Height + 2 * by);

    // ---------------- Animacja (tylko gdy coś się rusza) ----------------

    private void UpdateAnimation()
    {
        bool want = IsVisible && IsLoaded && (AutoPlay && !_hover || !Settled());
        if (want && !_animating)
        {
            _animating = true;
            _lastFrame = TimeSpan.Zero;
            CompositionTarget.Rendering += OnFrame;
        }
        else if (!want && _animating)
        {
            StopAnimation();
        }
    }

    private void StopAnimation()
    {
        if (!_animating) return;
        _animating = false;
        CompositionTarget.Rendering -= OnFrame;
    }

    private bool Settled()
    {
        if (_current.Count != _target.Count) return false;
        for (int i = 0; i < _current.Count; i++)
            if (!Close(_current[i], _target[i])) return false;
        return true;
    }

    private static bool Close(Rect a, Rect b) =>
        Math.Abs(a.Left - b.Left) < 0.3 && Math.Abs(a.Top - b.Top) < 0.3 && Math.Abs(a.Right - b.Right) < 0.3 && Math.Abs(a.Bottom - b.Bottom) < 0.3;

    private void OnFrame(object? sender, EventArgs e)
    {
        var now = e is RenderingEventArgs r ? r.RenderingTime : TimeSpan.Zero;
        double dt = _lastFrame == TimeSpan.Zero ? 1 / 60.0 : Math.Clamp((now - _lastFrame).TotalSeconds, 0, 0.1);
        if (now == _lastFrame && _lastFrame != TimeSpan.Zero) return; // ta sama klatka
        _lastFrame = now;

        if (AutoPlay && !_hover)
        {
            // „Czytanie”: kursor przesuwa się po kolejnych liniach pierwszych akapitów.
            _autoT += dt;
            _cursor = AutoPath(_autoT);
            UpdateTargets(snap: false);
        }

        var p = _profile;
        double smoothing = p?.Smoothing ?? 0.06;
        double k = smoothing <= 0 ? 1 : 1 - Math.Exp(-dt / smoothing);
        if (_current.Count != _target.Count) _current = [.. _target];
        for (int i = 0; i < _current.Count; i++)
        {
            var c = _current[i];
            var t = _target[i];
            _current[i] = Close(c, t) ? t : new Rect(
                new Point(c.Left + (t.Left - c.Left) * k, c.Top + (t.Top - c.Top) * k),
                new Point(c.Right + (t.Right - c.Right) * k, c.Bottom + (t.Bottom - c.Bottom) * k));
        }
        _dirty = true;
        InvalidateVisual();
        UpdateAnimation();
    }

    private Point AutoPath(double t)
    {
        if (_paragraphs.Count == 0) return _cursor;
        // Prostokąt jest wysoki: przy drugim (niższym) akapicie wychodziłby poza podgląd, więc czyta tylko pierwszy.
        int count = (ModeOverride ?? Profile?.Mode) == FocusMode.Spotlight ? 1 : 2;
        var lines = _paragraphs.Take(count).SelectMany(pa => pa.Lines).ToList();
        const double perLine = 2.4;
        double total = perLine * lines.Count;
        t %= total;
        int index = (int)(t / perLine);
        double f = (t - index * perLine) / perLine;
        var line = lines[index];
        // łagodnie: start i koniec linii wolniej (jak oko przy czytaniu)
        double e = f < 0.85 ? f / 0.85 : 1;
        e = e * e * (3 - 2 * e);
        double x = line.Left + 20 + (line.Right - line.Left - 40) * e;
        return new Point(x, line.Y);
    }

    // ---------------- Rysowanie ----------------

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        _layoutForHeight = -1; // układ i okienka policzą się od nowa przy rysowaniu
        _dirty = true;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 4 || h < 4) return;
        if (EnsureLayout() || _target.Count == 0) UpdateTargets(snap: true);
        if (_current.Count == 0 && _target.Count > 0) _current = [.. _target];
        double s = Scale;

        dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, h), 8, 8));

        // 1. Przykładowy pulpit z dwoma oknami
        // Pulpit się nie zmienia (setki zaokrąglonych "słów"), więc nie budujemy go od nowa co klatkę
        // przy ruchu myszy nad podglądem - tylko odtwarzamy gotowy rysunek.
        if (_desktop is null)
        {
            _desktop = new DrawingGroup();
            using (var desktop = _desktop.Open()) DrawDesktop(desktop);
            _desktop.Freeze();
        }
        dc.PushTransform(new ScaleTransform(s, s));
        dc.DrawDrawing(_desktop);
        dc.Pop();

        // 2. Przyciemnienie - piksel po pikselu, jak shader nakładki
        if (_profile is not null)
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            int pw = Math.Max(1, (int)Math.Round(w * dpi.DpiScaleX));
            int ph = Math.Max(1, (int)Math.Round(h * dpi.DpiScaleY));
            if (_bitmap is null || _bitmap.PixelWidth != pw || _bitmap.PixelHeight != ph)
            {
                _bitmap = new WriteableBitmap(pw, ph, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32, null);
                _pixels = new int[pw * ph];
                _dirty = true;
            }
            if (_dirty)
            {
                RenderDim(pw, ph, s * dpi.DpiScaleX, _profile);
                _bitmap.WritePixels(new Int32Rect(0, 0, pw, ph), _pixels, pw * 4, 0);
                _dirty = false;
            }
            dc.DrawImage(_bitmap, new Rect(0, 0, w, h));
        }

        // 3. Kursor
        DrawCursor(dc, new Point(_cursor.X * s, _cursor.Y * s));
        dc.Pop();
    }

    private static readonly Brush DesktopBrush = Freeze(new LinearGradientBrush(Color.FromRgb(0xD9, 0xE2, 0xEC), Color.FromRgb(0xBF, 0xCC, 0xDA), 35));
    private static readonly Brush WindowBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF)));
    private static readonly Brush TitleBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xF3, 0xF4, 0xF6)));
    private static readonly Brush ShadowBrush = Freeze(new SolidColorBrush(Color.FromArgb(34, 0, 0, 0)));
    private static readonly Brush HeadingBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x2D, 0x31, 0x36)));
    private static readonly Brush WordBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x70, 0x76, 0x7D)));
    private static readonly Brush ChromeBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xA9, 0xAF, 0xB6)));
    private static readonly Brush SkyBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xBF, 0xDB, 0xF5)));
    private static readonly Brush HillBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x6F, 0xA8, 0x7E)));
    private static readonly Brush HillBackBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x9C, 0xC7, 0x9F)));
    private static readonly Brush SunBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xF6, 0xC9, 0x4E)));
    private static readonly Brush AccentBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x4C, 0x8D, 0xE0)));
    private static readonly Pen ChromePen = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0xA9, 0xAF, 0xB6)), 2));
    private static readonly Pen CursorPen = Freeze(new Pen(Brushes.Black, 1) { LineJoin = PenLineJoin.Round });

    private static T Freeze<T>(T f) where T : Freezable
    {
        f.Freeze();
        return f;
    }

    private void DrawDesktop(DrawingContext dc)
    {
        dc.DrawRectangle(DesktopBrush, null, new Rect(0, 0, VirtualWidth, _virtualHeight));
        DrawWindow(dc, _reader, 300);
        DrawWindow(dc, _notes, 140);

        // Nagłówek i akapity
        dc.DrawRoundedRectangle(HeadingBrush, null, _heading, 6, 6);
        foreach (var para in _paragraphs)
            foreach (var line in para.Lines)
                foreach (var (x, ww) in line.Words)
                    if (line.Y + BarHeight / 2 < _reader.Bottom - 6)
                        dc.DrawRoundedRectangle(WordBrush, null, new Rect(x, line.Y - BarHeight / 2, ww, BarHeight), BarHeight / 2, BarHeight / 2);

        // Obrazek: niebo, słońce, wzgórza
        dc.PushClip(new RectangleGeometry(_image, 8, 8));
        dc.DrawRectangle(SkyBrush, null, _image);
        dc.DrawEllipse(SunBrush, null, new Point(_image.Right - 40, _image.Top + 34), 15, 15);
        var back = new StreamGeometry();
        using (var g = back.Open())
        {
            g.BeginFigure(new Point(_image.Left, _image.Bottom - 30), true, true);
            g.BezierTo(new Point(_image.Left + 50, _image.Bottom - 80), new Point(_image.Left + 90, _image.Bottom - 70), new Point(_image.Left + 130, _image.Bottom - 40), true, false);
            g.LineTo(new Point(_image.Right, _image.Bottom - 55), true, false);
            g.LineTo(new Point(_image.Right, _image.Bottom), true, false);
            g.LineTo(new Point(_image.Left, _image.Bottom), true, false);
        }
        back.Freeze();
        dc.DrawGeometry(HillBackBrush, null, back);
        var front = new StreamGeometry();
        using (var g = front.Open())
        {
            g.BeginFigure(new Point(_image.Left, _image.Bottom - 18), true, true);
            g.BezierTo(new Point(_image.Left + 60, _image.Bottom - 50), new Point(_image.Left + 120, _image.Bottom - 30), new Point(_image.Right, _image.Bottom - 38), true, false);
            g.LineTo(new Point(_image.Right, _image.Bottom), true, false);
            g.LineTo(new Point(_image.Left, _image.Bottom), true, false);
        }
        front.Freeze();
        dc.DrawGeometry(HillBrush, null, front);
        dc.Pop();

        // Notatki: lista zadań
        for (int i = 0; i < 5; i++)
        {
            double y = _notesList.Top + 6 + i * 30;
            if (y + 14 > _notes.Bottom - 8) break;
            var box = new Rect(_notesList.Left, y, 14, 14);
            if (i < 2) dc.DrawRoundedRectangle(AccentBrush, null, box, 3, 3);
            else dc.DrawRoundedRectangle(null, ChromePen, box, 3, 3);
            double len = new[] { 170, 120, 200, 150, 100 }[i];
            dc.DrawRoundedRectangle(i < 2 ? ChromeBrush : WordBrush, null, new Rect(box.Right + 12, y + 2, len, 10), 5, 5);
        }
    }

    private static void DrawWindow(DrawingContext dc, Rect r, double titleWidth)
    {
        dc.DrawRoundedRectangle(ShadowBrush, null, new Rect(r.X - 1, r.Y + 3, r.Width + 2, r.Height + 2), 10, 10);
        dc.DrawRoundedRectangle(WindowBrush, null, r, 9, 9);
        var title = new Rect(r.X, r.Y, r.Width, 34);
        dc.PushClip(new RectangleGeometry(r, 9, 9));
        dc.DrawRectangle(TitleBrush, null, title);
        dc.Pop();
        dc.DrawRoundedRectangle(ChromeBrush, null, new Rect(r.X + 16, r.Y + 13, Math.Min(titleWidth, r.Width * 0.45), 8), 4, 4);
        // przyciski okna: - □ ×
        double x = r.Right - 22;
        dc.DrawLine(ChromePen, new Point(x - 6, r.Y + 11), new Point(x + 6, r.Y + 23));
        dc.DrawLine(ChromePen, new Point(x - 6, r.Y + 23), new Point(x + 6, r.Y + 11));
        x -= 40;
        dc.DrawRectangle(null, ChromePen, new Rect(x - 6, r.Y + 11, 12, 12));
        x -= 40;
        dc.DrawLine(ChromePen, new Point(x - 6, r.Y + 17), new Point(x + 6, r.Y + 17));
    }

    private static void DrawCursor(DrawingContext dc, Point p)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(p, true, true);
            c.LineTo(new Point(p.X, p.Y + 17), true, true);
            c.LineTo(new Point(p.X + 4.2, p.Y + 13.2), true, true);
            c.LineTo(new Point(p.X + 7, p.Y + 19.5), true, true);
            c.LineTo(new Point(p.X + 9.6, p.Y + 18.4), true, true);
            c.LineTo(new Point(p.X + 6.9, p.Y + 12.2), true, true);
            c.LineTo(new Point(p.X + 12.2, p.Y + 12.2), true, true);
        }
        g.Freeze();
        dc.DrawGeometry(Brushes.White, CursorPen, g);
    }

    /// <summary>
    /// Pomiar (`dismantle dev bench`): średni czas w ms samego przyciemnienia (piksel po pikselu, przy skali DPI
    /// <paramref name="dpiScale"/>) i całej klatki OnRender (bez pracy karty graficznej). Kontrolka musi mieć już
    /// rozmiar (Measure + Arrange).
    /// </summary>
    internal (double DimMs, double FrameMs) Benchmark(double dpiScale, int frames)
    {
        if (_profile is null || ActualWidth < 4 || ActualHeight < 4) return (0, 0);
        EnsureLayout();
        UpdateTargets(snap: true);
        _current = [.. _target];
        int pw = (int)Math.Round(ActualWidth * dpiScale), ph = (int)Math.Round(ActualHeight * dpiScale);
        _pixels = new int[pw * ph];
        RenderDim(pw, ph, Scale * dpiScale, _profile); // rozgrzewka (JIT)
        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < frames; i++) RenderDim(pw, ph, Scale * dpiScale, _profile);
        double dim = sw.Elapsed.TotalMilliseconds / frames;

        var visual = new DrawingVisual();
        _bitmap = null; // OnRender liczy rozmiar z DPI procesu, a _pixels jest już inne - niech przydzieli własną bitmapę
        sw.Restart();
        for (int i = 0; i < frames; i++)
        {
            _dirty = true;
            using var dc = visual.RenderOpen();
            OnRender(dc);
        }
        return (dim, sw.Elapsed.TotalMilliseconds / frames);
    }

    /// <summary>Przyciemnienie liczone tak samo jak w Overlay.hlsl (odległość od zaokrąglonych prostokątów).</summary>
    private void RenderDim(int pw, int ph, double pxPerUnit, Profile p)
    {
        ColorUtil.TryParse(p.DimColor, out var dim);
        ColorUtil.TryParse(p.BorderColor, out var border);
        double opacity = Math.Clamp(p.DimOpacity, 0, 1);
        double featherUnits = Mode == FocusMode.Text && Unit == TextUnit.Sentence ? Math.Min(p.Feather, 4) : p.Feather;
        double feather = Math.Max(featherUnits * pxPerUnit, 1);
        double bw = p.BorderWidth * pxPerUnit;
        double glow = p.Glow * pxPerUnit;
        double borderOpacity = p.BorderWidth > 0 || p.Glow > 0 ? Math.Clamp(p.BorderOpacity, 0, 1) : 0;
        double radiusUnits = _currentRadius;

        int constant = Premultiply(dim.R, dim.G, dim.B, opacity);

        // Zasięg efektu od krawędzi okienka - dalej jest już tylko jednolite przyciemnienie.
        double reach = feather + bw + (borderOpacity > 0 && glow > 0 ? glow * 2.4 : 0) + 2;
        var holes = _current.Select(r => new Rect(r.X * pxPerUnit, r.Y * pxPerUnit, r.Width * pxPerUnit, r.Height * pxPerUnit)).ToArray();
        double radius = radiusUnits * pxPerUnit;
        if (Diagnostics.Log.IsEnabled(Diagnostics.LogLevel.Trace, Diagnostics.LogCat.Ui))
            Diagnostics.Log.Trace(Diagnostics.LogCat.Ui, "Profile preview rendered", new
            {
                pixels = $"{pw}x{ph}",
                scale = Math.Round(pxPerUnit, 3),
                mode = Mode,
                holes = holes.Select(h => $"{h.X:0},{h.Y:0} {h.Width:0}x{h.Height:0}").ToArray(),
                targets = _target.Count,
                paragraphs = _paragraphs.Count,
            });

        var k = new DimParams(holes, radius, reach, feather, opacity, dim, border, bw, glow, borderOpacity, constant);
        var pixels = _pixels;
        if ((long)pw * ph < ParallelFromPixels)
        {
            for (int y = 0; y < ph; y++) RenderRow(pixels, y, pw, k);
            return;
        }
        // Duży podgląd (szerokie okno, skalowanie 150%, obwódka z poświatą): wiersze na wszystkich rdzeniach,
        // żeby klatka mieściła się w ~16 ms i suwaki oraz ruch myszy nad podglądem nie przycinały okna.
        int chunks = (ph + RowsPerChunk - 1) / RowsPerChunk;
        Parallel.For(0, chunks, chunk =>
        {
            int end = Math.Min(ph, (chunk + 1) * RowsPerChunk);
            for (int y = chunk * RowsPerChunk; y < end; y++) RenderRow(pixels, y, pw, k);
        });
    }

    private const int ParallelFromPixels = 60_000; // mniejsze obrazy szybciej policzyć w jednym wątku
    private const int RowsPerChunk = 16;

    /// <summary>Stałe jednej klatki przyciemnienia (w pikselach bitmapy).</summary>
    private readonly record struct DimParams(
        Rect[] Holes, double Radius, double Reach, double Feather, double Opacity,
        (float R, float G, float B) Dim, (float R, float G, float B) Border,
        double BorderWidth, double Glow, double BorderOpacity, int Constant);

    /// <summary>Jeden wiersz przyciemnienia (wiersze są niezależne, więc można je liczyć równolegle).</summary>
    private static void RenderRow(int[] pixels, int y, int pw, DimParams k)
    {
        var row = pixels.AsSpan(y * pw, pw);
        double py = y + 0.5;
        double x0 = double.MaxValue, x1 = double.MinValue;
        foreach (var hr in k.Holes)
        {
            if (py < hr.Top - k.Reach || py > hr.Bottom + k.Reach) continue;
            x0 = Math.Min(x0, hr.Left - k.Reach);
            x1 = Math.Max(x1, hr.Right + k.Reach);
        }
        if (x0 > x1)
        {
            row.Fill(k.Constant);
            return;
        }
        int a = Math.Clamp((int)Math.Floor(x0), 0, pw);
        int b = Math.Clamp((int)Math.Ceiling(x1), 0, pw);
        row[..a].Fill(k.Constant);
        row[b..].Fill(k.Constant);

        var (dim, border) = (k.Dim, k.Border);
        for (int x = a; x < b; x++)
        {
            double px = x + 0.5;
            double d = 1e9;
            foreach (var hr in k.Holes)
                d = Math.Min(d, RoundRectDistance(px, py, hr, k.Radius));

            double t = Math.Clamp(d / k.Feather, 0, 1);
            double dimAlpha = k.Opacity * t * t * (3 - 2 * t);
            double r = dim.R * dimAlpha, g = dim.G * dimAlpha, bl = dim.B * dimAlpha, alpha = dimAlpha;

            if (k.BorderOpacity > 0)
            {
                double ring = k.BorderWidth > 0 ? Math.Clamp(Math.Min(d + 0.5, k.BorderWidth - d + 0.5), 0, 1) : 0;
                double gl = 0;
                if (k.Glow > 0 && d > 0)
                {
                    double q = Math.Max(d - k.BorderWidth, 0) / k.Glow;
                    gl = 0.65 * Math.Exp(-q * q * 2.5);
                }
                double ba = k.BorderOpacity * Math.Clamp(Math.Max(ring, gl), 0, 1);
                r = border.R * ba + r * (1 - ba);
                g = border.G * ba + g * (1 - ba);
                bl = border.B * ba + bl * (1 - ba);
                alpha = ba + alpha * (1 - ba);
            }
            row[x] = Pack(r, g, bl, alpha);
        }
    }

    private static double RoundRectDistance(double px, double py, Rect r, double radius)
    {
        double hx = Math.Max(r.Width / 2, 0), hy = Math.Max(r.Height / 2, 0);
        double rad = Math.Min(radius, Math.Min(hx, hy));
        double qx = Math.Abs(px - (r.Left + hx)) - hx + rad;
        double qy = Math.Abs(py - (r.Top + hy)) - hy + rad;
        double ox = Math.Max(qx, 0), oy = Math.Max(qy, 0);
        return Math.Sqrt(ox * ox + oy * oy) + Math.Min(Math.Max(qx, qy), 0) - rad;
    }

    private static int Premultiply(double r, double g, double b, double a) => Pack(r * a, g * a, b * a, a);

    private static int Pack(double r, double g, double b, double a)
    {
        int A = (int)(Math.Clamp(a, 0, 1) * 255 + 0.5);
        int R = (int)(Math.Clamp(r, 0, 1) * 255 + 0.5);
        int G = (int)(Math.Clamp(g, 0, 1) * 255 + 0.5);
        int B = (int)(Math.Clamp(b, 0, 1) * 255 + 0.5);
        return (A << 24) | (R << 16) | (G << 8) | B;
    }
}
