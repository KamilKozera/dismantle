using Dismantle.Config;
using Dismantle.Element;
using Dismantle.Localization;
using Dismantle.Native;
using Dismantle.Text;

namespace Dismantle.Core;

/// <summary>Jedno jasne okienko do narysowania (w pikselach ekranu wirtualnego).</summary>
public readonly record struct Hole(RectD Rect, double CornerRadius);

/// <summary>Wszystko, czego renderer potrzebuje do narysowania klatki.</summary>
public sealed class FrameState
{
    public bool Visible;               // czy okna nakładki mają być pokazane
    public bool Animating;             // czy w następnej klatce coś się jeszcze zmieni
    public float Visibility;           // 0..1 (płynne pojawianie się)
    public readonly List<Hole> Holes = new();
    public (float R, float G, float B) DimColor;
    public float DimOpacity;
    public (float R, float G, float B) BorderColor;
    public float BorderOpacity;
    public float Feather, BorderWidth, Glow;  // w px fizycznych
    public float[] MonitorFactors = [];        // 0..1 dla każdego monitora
}

/// <summary>
/// Stan Dismantle: włączony/wyłączony, aktywny profil, tryb, wygładzone jasne okienka.
/// Metody wywołuje wątek UI (skróty, ustawienia), a Update - wątek renderujący; wszystko pod jedną blokadą.
/// </summary>
public sealed class FocusController
{
    private const int MaxHoles = 8;

    private readonly object _lock = new();
    private readonly HashSet<IntPtr> _ownWindows = new();
    private readonly List<IntPtr> _brightWindows = new();
    private AppConfig _config;
    private Profile _profile;
    private IReadOnlyList<MonitorInfo> _monitors = [];
    private Func<TextSelection?>? _textSource;
    private Func<ElementSelection?>? _elementSource;

    private bool _enabled;
    private bool _invertHeld;
    private FocusMode _mode;
    private AxisLock _axisLock;
    private bool _frozen;
    private double _unitWheel;

    // Ostatnio zastosowane wartości z profilu (żeby wykryć zmianę w ustawieniach)
    private FocusMode _syncedMode;
    private AxisLock _syncedAxis;

    // Rozciąganie myszą
    private bool _resizing;
    private double _resizeStartX, _resizeStartY, _resizeStartW, _resizeStartH;
    private double _resizeCX, _resizeCY, _resizeScale, _resizeSignX, _resizeSignY;
    private double _resizeSpanLeft, _resizeSpanRight;

    // Stan animacji (używany tylko w Update, pod blokadą)
    private double _visibility;
    private float[] _monitorFactors = [];
    private bool _hasRect;
    private List<Hole> _current = new();
    private List<Hole> _target = new();
    private List<Hole> _scratch = new(); // nowe cele liczone co klatkę (zamieniane z _target - bez nowej listy na klatkę)
    private double _anchorX, _anchorY;
    private bool _hasAnchor;
    private double _lockX, _lockY;
    private bool _snapNext = true;

    /// <summary>Wołane (z dowolnego wątku), gdy stan się zmienia i renderer powinien się obudzić.</summary>
    public event Action? Changed;

    public FocusController(AppConfig config)
    {
        _config = config;
        _profile = config.GetActiveProfile();
        _mode = _syncedMode = _profile.Mode;
        _axisLock = _syncedAxis = _profile.AxisLock;
        _enabled = config.StartEnabled;
    }

    // ---------------- Odczyt stanu (dla UI) ----------------

    public bool Enabled { get { lock (_lock) return _enabled; } }
    public bool EffectiveVisible { get { lock (_lock) return _enabled ^ _invertHeld; } }
    public FocusMode Mode { get { lock (_lock) return _mode; } }
    public AxisLock AxisLock { get { lock (_lock) return _axisLock; } }
    public bool Frozen { get { lock (_lock) return _frozen; } }
    public Profile Profile { get { lock (_lock) return _profile; } }

    /// <summary>Migawka stanu do diagnostyki (`dismantle state`): tryb, profil, monitory, jasne okienka.</summary>
    public object Stats
    {
        get
        {
            lock (_lock)
            {
                return new
                {
                    enabled = _enabled,
                    peekHeld = _invertHeld,
                    visible = _enabled ^ _invertHeld,
                    visibility = Math.Round(_visibility, 3),
                    mode = _mode,
                    profileMode = _profile.Mode,
                    profile = _profile.Name,
                    axisLock = _axisLock,
                    pinned = _frozen,
                    resizing = _resizing,
                    holes = _current.Select(h => new { rect = $"{h.Rect.Left:0},{h.Rect.Top:0},{h.Rect.Right:0},{h.Rect.Bottom:0}", radius = Math.Round(h.CornerRadius, 1) }).ToArray(),
                    brightWindows = _brightWindows.Count,
                    monitors = _monitors.Select(m => new
                    {
                        bounds = $"{m.Bounds.Left:0},{m.Bounds.Top:0},{m.Bounds.Right:0},{m.Bounds.Bottom:0}",
                        dpi = m.Dpi,
                        scale = Math.Round(m.Scale, 2),
                        primary = m.IsPrimary,
                    }).ToArray(),
                };
            }
        }
    }

    /// <summary>Czy w obecnym trybie da się zmieniać rozmiar myszą.</summary>
    public bool CanResize { get { lock (_lock) return _mode is FocusMode.Spotlight or FocusMode.Ruler; } }

    /// <summary>Czy działa tryb "tekst pod myszką" (wtedy strzałki przechodzą po tekście).</summary>
    public bool IsTextModeVisible { get { lock (_lock) return _mode == FocusMode.Text && (_enabled ^ _invertHeld); } }

    /// <summary>Czy działa tryb "element pod myszką" (kółko = większy/mniejszy element, strzałki = sąsiad).</summary>
    public bool IsElementModeVisible { get { lock (_lock) return _mode == FocusMode.Element && (_enabled ^ _invertHeld); } }

    // ---------------- Tekst i element pod myszką ----------------

    internal void SetTextSource(Func<TextSelection?> source)
    {
        lock (_lock) _textSource = source;
    }

    internal void SetElementSource(Func<ElementSelection?> source)
    {
        lock (_lock) _elementSource = source;
    }

    /// <summary>Dla wątku UI Automation: czy ma pracować i z jakim marginesem.</summary>
    internal ElementRequest GetElementRequest()
    {
        lock (_lock)
        {
            bool active = _mode == FocusMode.Element && (_enabled ^ _invertHeld) && !_frozen && _monitors.Count > 0;
            return new ElementRequest(active, _profile.TextPadding, _monitors);
        }
    }

    /// <summary>Dla wątku OCR: czy ma pracować i z jakimi ustawieniami.</summary>
    internal TextRequest GetTextRequest()
    {
        lock (_lock)
        {
            bool active = _mode == FocusMode.Text && (_enabled ^ _invertHeld) && !_frozen && _monitors.Count > 0;
            return new TextRequest(active, _profile.TextUnit, _profile.TextPadding, _monitors, _config.OcrLanguage, Loc.Instance.Language);
        }
    }

    /// <summary>Wątek OCR znalazł nowy fragment - narysuj go.</summary>
    public void NotifyTextChanged() => Changed?.Invoke();

    // ---------------- Zmiany stanu (z wątku UI) ----------------

    public void SetMonitors(IReadOnlyList<MonitorInfo> monitors)
    {
        lock (_lock)
        {
            _monitors = monitors;
            _monitorFactors = new float[monitors.Count];
            _snapNext = true;
        }
        Changed?.Invoke();
    }

    public void SetOwnWindows(IEnumerable<IntPtr> handles)
    {
        lock (_lock)
        {
            _ownWindows.Clear();
            foreach (var h in handles) _ownWindows.Add(h);
        }
    }

    /// <summary>Okno, które ma zawsze zostać jasne (np. okno ustawień albo samouczek).</summary>
    public void AddBrightWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        lock (_lock)
        {
            if (!_brightWindows.Contains(hwnd)) _brightWindows.Add(hwnd);
        }
        Changed?.Invoke();
    }

    public void RemoveBrightWindow(IntPtr hwnd)
    {
        lock (_lock) _brightWindows.Remove(hwnd);
        Changed?.Invoke();
    }

    /// <summary>Nowa konfiguracja (np. po edycji config.json).</summary>
    public void ApplyConfig(AppConfig config)
    {
        lock (_lock)
        {
            _config = config;
            SyncProfile();
        }
        Changed?.Invoke();
    }

    /// <summary>Zmiana ustawień (z okna ustawień). Tryb i blokada osi są brane z profilu, jeśli się zmieniły.</summary>
    public void Edit(Action<AppConfig> edit)
    {
        lock (_lock)
        {
            edit(_config);
            SyncProfile();
        }
        Changed?.Invoke();
    }

    private void SyncProfile()
    {
        var p = _config.GetActiveProfile();
        bool other = !ReferenceEquals(p, _profile);
        if (other || p.Mode != _syncedMode)
        {
            _mode = p.Mode;
            _frozen = false;
        }
        if (other || p.AxisLock != _syncedAxis)
        {
            _axisLock = p.AxisLock;
            _hasAnchor = false;
        }
        _profile = p;
        _syncedMode = p.Mode;
        _syncedAxis = p.AxisLock;
    }

    public void SetEnabled(bool enabled)
    {
        lock (_lock)
        {
            if (_enabled == enabled) return;
            _enabled = enabled;
            if (!enabled) _frozen = false;
        }
        Changed?.Invoke();
    }

    public bool Toggle()
    {
        bool now;
        lock (_lock) now = !_enabled;
        SetEnabled(now);
        return now;
    }

    /// <summary>Przytrzymanie klawisza Dismantle: chwilowo odwraca stan.</summary>
    public void SetInvertHeld(bool held)
    {
        lock (_lock)
        {
            if (_invertHeld == held) return;
            _invertHeld = held;
        }
        Changed?.Invoke();
    }

    /// <summary>Wybierz profil według numeru (0 = pierwszy) i włącz przyciemnianie.</summary>
    public Profile? SelectProfile(int index)
    {
        Profile p;
        lock (_lock)
        {
            if (index < 0 || index >= _config.Profiles.Count) return null;
            p = _config.Profiles[index];
        }
        SelectProfile(p, enable: true);
        return p;
    }

    public void SelectProfile(Profile p, bool enable)
    {
        lock (_lock)
        {
            _config.ActiveProfile = p.Name;
            _profile = null!; // wymuś pełne przełączenie (tryb, blokada osi)
            SyncProfile();
            if (enable) _enabled = true;
        }
        Changed?.Invoke();
    }

    public FocusMode NextMode()
    {
        FocusMode m;
        lock (_lock)
        {
            _mode = _mode switch
            {
                FocusMode.Spotlight => FocusMode.Ruler,
                FocusMode.Ruler => FocusMode.Text,
                FocusMode.Text => FocusMode.Element,
                FocusMode.Element => FocusMode.ActiveWindow,
                _ => FocusMode.Spotlight,
            };
            _frozen = false;
            m = _mode;
        }
        Changed?.Invoke();
        return m;
    }

    public void SetMode(FocusMode mode)
    {
        lock (_lock)
        {
            _mode = mode;
            _frozen = false;
        }
        Changed?.Invoke();
    }

    public AxisLock ToggleAxisLock()
    {
        AxisLock a;
        lock (_lock)
        {
            _axisLock = _axisLock == AxisLock.None ? AxisLock.Vertical : AxisLock.None;
            _hasAnchor = false; // zablokuj w bieżącym miejscu
            a = _axisLock;
        }
        Changed?.Invoke();
        return a;
    }

    public void SetAxisLock(AxisLock axis)
    {
        lock (_lock)
        {
            _axisLock = axis;
            _hasAnchor = false; // zablokuj w bieżącym miejscu
        }
        Changed?.Invoke();
    }

    public bool ToggleFrozen()
    {
        bool f;
        lock (_lock)
        {
            _frozen = !_frozen;
            f = _frozen;
        }
        Changed?.Invoke();
        return f;
    }

    public void SetDimOpacity(double opacity)
    {
        lock (_lock) _profile.DimOpacity = Math.Clamp(opacity, 0, 1);
        Changed?.Invoke();
    }

    /// <summary>Kolor przyciemnienia aktywnego profilu (#RRGGBB), np. czarny albo biały z menu w zasobniku.</summary>
    public void SetDimColor(string color)
    {
        lock (_lock) _profile.DimColor = color;
        Changed?.Invoke();
    }

    /// <summary>
    /// Kółko myszy z klawiszem Dismantle. Zwraca informację do pokazania na ekranie (albo null, gdy nic się nie zmieniło).
    /// </summary>
    public Feedback? AdjustWithWheel(double notches, bool shift)
    {
        Feedback result;
        lock (_lock)
        {
            var p = _profile;
            double factor = Math.Pow(1.1, notches);
            bool opacity = _mode == FocusMode.ActiveWindow || (shift && _mode is FocusMode.Ruler or FocusMode.Text or FocusMode.Element);
            if (!opacity && _mode == FocusMode.Element) return null; // kółko w trybie elementu obsługuje ElementTracker
            if (opacity)
            {
                p.DimOpacity = Math.Clamp(Math.Round(p.DimOpacity + 0.05 * notches, 2), 0.05, 1.0);
                result = new Feedback(Loc.T("osd.dim", p.DimOpacity * 100), p.Name, Glyph: Glyphs.Brightness);
            }
            else if (_mode == FocusMode.Text)
            {
                // Kółko w górę - większy kawałek tekstu (linia → zdanie → akapit), w dół - mniejszy.
                _unitWheel += notches;
                if (Math.Abs(_unitWheel) < 0.9) return null;
                int step = Math.Sign(_unitWheel);
                _unitWheel = 0;
                p.TextUnit = (TextUnit)Math.Clamp((int)p.TextUnit + step, (int)TextUnit.Line, (int)TextUnit.Paragraph);
                result = new Feedback(Profile.UnitName(p.TextUnit), Loc.T("osd.unit.hint"), FocusMode.Text);
            }
            else if (shift)
            {
                p.Width = Math.Clamp(Math.Round(p.Width * factor), 40, 8000);
                result = new Feedback(Loc.T("osd.width", p.Width), p.Name, Glyph: Glyphs.Resize);
            }
            else
            {
                p.Height = Math.Clamp(Math.Round(p.Height * factor), 16, 8000);
                result = new Feedback(Loc.T("osd.height", p.Height), p.Name, Glyph: Glyphs.Resize);
            }
        }
        Changed?.Invoke();
        return result;
    }

    // ---------------- Rozciąganie myszą ----------------

    /// <summary>
    /// Początek rozciągania: od teraz ruch myszy zmienia rozmiar fragmentu (który stoi w miejscu).
    /// W prawo/w dół - większy, w lewo/w górę - mniejszy; gdy zaczniesz przy lewej/górnej krawędzi - odwrotnie.
    /// </summary>
    public bool BeginResize()
    {
        lock (_lock)
        {
            if (_mode is not (FocusMode.Spotlight or FocusMode.Ruler) || !_hasRect || _current.Count == 0 || _monitors.Count == 0) return false;
            var cur = _current[0].Rect;
            Win32.GetCursorPos(out var c);
            _resizing = true;
            _resizeStartX = c.X;
            _resizeStartY = c.Y;
            _resizeStartW = _profile.Width;
            _resizeStartH = _profile.Height;
            _resizeCX = cur.CenterX;
            _resizeCY = cur.CenterY;
            _resizeSpanLeft = cur.Left;
            _resizeSpanRight = cur.Right;
            _resizeScale = Monitors.FromPoint(_monitors, _resizeCX, _resizeCY).Scale;
            _resizeSignX = c.X < _resizeCX - cur.Width * 0.125 ? -1 : 1;
            _resizeSignY = c.Y < _resizeCY - cur.Height * 0.125 ? -1 : 1;
        }
        Changed?.Invoke();
        return true;
    }

    public void EndResize()
    {
        lock (_lock)
        {
            if (!_resizing) return;
            _resizing = false;
            _hasAnchor = false;
        }
        Changed?.Invoke();
    }

    /// <summary>Aktualny rozmiar (do podpowiedzi podczas rozciągania).</summary>
    public Feedback SizeFeedback
    {
        get
        {
            lock (_lock)
            {
                var title = _mode == FocusMode.Ruler
                    ? Loc.T("osd.height", _profile.Height)
                    : Loc.T("osd.size", _profile.Width, _profile.Height);
                return new Feedback(title, _profile.Name, Glyph: Glyphs.Resize);
            }
        }
    }

    // ---------------- Klatka (wątek renderujący) ----------------

    public void Update(double dt, FrameState frame)
    {
        lock (_lock)
        {
            frame.Holes.Clear();
            var p = _profile;
            bool want = _enabled ^ _invertHeld;

            double fade = _config.FadeMs <= 0 ? 1 : dt / (_config.FadeMs / 1000.0);
            double prevVis = _visibility;
            _visibility = want ? Math.Min(1, _visibility + fade) : Math.Max(0, _visibility - fade);
            if (prevVis <= 0 && _visibility > 0) _snapNext = true;

            frame.Visible = want || _visibility > 0;
            frame.Visibility = (float)_visibility;
            if (!frame.Visible || _monitors.Count == 0)
            {
                frame.Visible = false;
                frame.Animating = false;
                _hasAnchor = false;
                return;
            }

            Win32.GetCursorPos(out var cursor);
            var cursorMonitor = Monitors.FromPoint(_monitors, cursor.X, cursor.Y);
            double scale = cursorMonitor.Scale;
            double radius = p.CornerRadius * scale;
            bool animating = _visibility > 0 && _visibility < 1;

            // 1. Dokąd mają trafić jasne okienka
            if (_resizing)
            {
                _target.Clear();
                _target.Add(new Hole(ComputeResizeTarget(p, cursor), p.CornerRadius * _resizeScale));
                CopyHoles(_target, _current); // bez opóźnienia - krawędź ma iść za kursorem
                _hasRect = true;
                scale = _resizeScale;
            }
            else
            {
                if (!_frozen || !_hasRect)
                {
                    var targets = _scratch;
                    targets.Clear();
                    if (_mode is FocusMode.Text or FocusMode.Element)
                    {
                        if (_mode == FocusMode.Text && _textSource?.Invoke() is { } sel)
                        {
                            foreach (var r in sel.Rects) targets.Add(new Hole(r, radius));
                        }
                        else if (_mode == FocusMode.Element && _elementSource?.Invoke() is { } element)
                        {
                            targets.Add(new Hole(element.Rect, radius));
                        }
                        else
                        {
                            // Pod kursorem nie ma tekstu (albo OCR jeszcze liczy) - zwykły prostokąt.
                            UpdateAnchor(cursor, p.DeadZone * scale);
                            targets.Add(new Hole(RectD.FromCenter(_anchorX, _anchorY, p.Width * scale, p.Height * scale), radius));
                        }
                    }
                    else if (TryComputeTarget(p, cursor, cursorMonitor, scale, out var target))
                    {
                        targets.Add(new Hole(target, radius));
                    }

                    if (targets.Count > 0) (_target, _scratch) = (targets, _target);
                    else if (!_hasRect)
                    {
                        _target.Clear();
                        _target.Add(new Hole(cursorMonitor.Bounds, 0));
                    }
                }

                // 2. Płynne przejście (gdy liczba okienek ta sama), inaczej od razu
                if (!_hasRect || _snapNext || _current.Count != _target.Count)
                {
                    CopyHoles(_target, _current);
                    _hasRect = true;
                    _snapNext = false;
                }
                else
                {
                    double k = p.Smoothing <= 0 ? 1 : 1 - Math.Exp(-dt / p.Smoothing);
                    for (int i = 0; i < _current.Count; i++)
                    {
                        var c = _current[i].Rect;
                        var t = _target[i].Rect;
                        if (c.CloseTo(t, 0.25))
                        {
                            _current[i] = _target[i];
                            continue;
                        }
                        var next = c.Lerp(t, k);
                        if (next.CloseTo(t, 0.25)) next = t;
                        else animating = true;
                        _current[i] = new Hole(next, _target[i].CornerRadius);
                    }
                }
            }

            for (int i = 0; i < _current.Count && i < MaxHoles; i++) frame.Holes.Add(_current[i]);

            // Okna, które zawsze mają być jasne (np. ustawienia)
            foreach (var hwnd in _brightWindows)
            {
                if (frame.Holes.Count >= MaxHoles) break;
                if (TryGetWindowBounds(hwnd, out var r, allowOwn: true))
                {
                    var m = Monitors.FromPoint(_monitors, r.CenterX, r.CenterY);
                    frame.Holes.Add(new Hole(r, 8 * m.Scale));
                }
            }

            // Monitory: które przyciemniać
            if (_monitorFactors.Length != _monitors.Count) _monitorFactors = new float[_monitors.Count];
            if (frame.MonitorFactors.Length != _monitors.Count) frame.MonitorFactors = new float[_monitors.Count];
            for (int i = 0; i < _monitors.Count; i++)
            {
                float wanted = p.Monitors == MonitorPolicy.All || ReferenceEquals(_monitors[i], cursorMonitor) ? 1f : 0f;
                float f = _monitorFactors[i];
                if (prevVis <= 0) f = wanted;
                else if (f < wanted) f = (float)Math.Min(wanted, f + fade);
                else if (f > wanted) f = (float)Math.Max(wanted, f - fade);
                if (f != wanted) animating = true;
                _monitorFactors[i] = f;
                frame.MonitorFactors[i] = f;
            }

            ColorUtil.TryParse(p.DimColor, out frame.DimColor);
            ColorUtil.TryParse(p.BorderColor, out frame.BorderColor);
            frame.DimOpacity = (float)p.DimOpacity;
            frame.BorderOpacity = p.BorderWidth > 0 || p.Glow > 0 ? (float)p.BorderOpacity : 0f;
            // Przy zdaniu sąsiednie słowa są tuż obok - szeroka miękka krawędź rozjaśniałaby je, więc ją zawężamy.
            double feather = _mode == FocusMode.Text && p.TextUnit == TextUnit.Sentence ? Math.Min(p.Feather, 4) : p.Feather;
            frame.Feather = (float)(feather * scale);
            frame.BorderWidth = (float)(p.BorderWidth * scale);
            frame.Glow = (float)(p.Glow * scale);
            frame.Animating = animating;
        }
    }

    private RectD ComputeResizeTarget(Profile p, Win32.POINT cursor)
    {
        double dx = (cursor.X - _resizeStartX) * _resizeSignX;
        double dy = (cursor.Y - _resizeStartY) * _resizeSignY;
        double s = _resizeScale;

        p.Height = Math.Clamp(Math.Round(_resizeStartH + 2 * dy / s), 16, 8000);
        if (_mode == FocusMode.Ruler)
        {
            double h = p.Height * s;
            return new RectD(_resizeSpanLeft, _resizeCY - h / 2, _resizeSpanRight, _resizeCY + h / 2);
        }

        p.Width = Math.Clamp(Math.Round(_resizeStartW + 2 * dx / s), 40, 8000);
        return RectD.FromCenter(_resizeCX, _resizeCY, p.Width * s, p.Height * s);
    }

    private bool TryComputeTarget(Profile p, Win32.POINT cursor, MonitorInfo monitor, double scale, out RectD target)
    {
        target = default;
        switch (_mode)
        {
            case FocusMode.Spotlight:
            {
                UpdateAnchor(cursor, p.DeadZone * scale);
                double cx = _anchorX + p.OffsetX * scale;
                double cy = _anchorY + p.OffsetY * scale;
                target = RectD.FromCenter(cx, cy, p.Width * scale, p.Height * scale);
                return true;
            }
            case FocusMode.Ruler:
            {
                UpdateAnchor(cursor, p.DeadZone * scale);
                var span = GetRulerSpan(p.RulerSpan, cursor, monitor);
                double cy = _anchorY + p.OffsetY * scale;
                double h = p.Height * scale;
                target = new RectD(span.Left, cy - h / 2, span.Right, cy + h / 2);
                return true;
            }
            case FocusMode.ActiveWindow:
            {
                _hasAnchor = false;
                if (TryGetWindowBounds(Win32.GetForegroundWindow(), out var r))
                {
                    target = r;
                    return true;
                }
                return false;
            }
        }
        return false;
    }

    /// <summary>Strefa martwa + blokada osi.</summary>
    private static void CopyHoles(List<Hole> from, List<Hole> to)
    {
        to.Clear();
        to.AddRange(from);
    }

    private void UpdateAnchor(Win32.POINT cursor, double deadZone)
    {
        if (!_hasAnchor)
        {
            _anchorX = _lockX = cursor.X;
            _anchorY = _lockY = cursor.Y;
            _hasAnchor = true;
        }

        double x = _axisLock == AxisLock.Vertical ? _lockX : cursor.X;
        double y = _axisLock == AxisLock.Horizontal ? _lockY : cursor.Y;
        double dx = x - _anchorX, dy = y - _anchorY;
        if (dx * dx + dy * dy > deadZone * deadZone)
        {
            _anchorX = x;
            _anchorY = y;
        }
    }

    private RectD GetRulerSpan(RulerSpan span, Win32.POINT cursor, MonitorInfo monitor)
    {
        if (span == RulerSpan.ActiveWindow &&
            TryGetWindowBounds(Win32.GetForegroundWindow(), out var fg) &&
            cursor.X >= fg.Left && cursor.X < fg.Right && cursor.Y >= fg.Top && cursor.Y < fg.Bottom)
        {
            return fg;
        }

        if (span != RulerSpan.Monitor)
        {
            var under = Win32.GetAncestor(Win32.WindowFromPoint(cursor), Win32.GA_ROOT);
            if (TryGetWindowBounds(under, out var r)) return r;
        }

        return monitor.Bounds;
    }

    private static readonly HashSet<string> ShellClasses = new(StringComparer.Ordinal)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Windows.UI.Core.CoreWindow",
        "XamlExplorerHostIslandWindow", "TopLevelWindowForOverflowXamlIsland", "NotifyIconOverflowWindow",
    };

    private bool TryGetWindowBounds(IntPtr hwnd, out RectD bounds, bool allowOwn = false)
    {
        bounds = default;
        if (hwnd == IntPtr.Zero || (!allowOwn && _ownWindows.Contains(hwnd))) return false;
        if (!Win32.IsWindowVisible(hwnd) || Win32.IsIconic(hwnd)) return false;
        if (Win32.DwmGetWindowAttribute(hwnd, Win32.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return false;
        if (!allowOwn && ShellClasses.Contains(Win32.GetClassName(hwnd))) return false;

        Win32.RECT r;
        if (Win32.DwmGetWindowAttribute(hwnd, Win32.DWMWA_EXTENDED_FRAME_BOUNDS, out r, System.Runtime.InteropServices.Marshal.SizeOf<Win32.RECT>()) != 0 &&
            !Win32.GetWindowRect(hwnd, out r))
            return false;
        if (r.Width <= 0 || r.Height <= 0) return false;

        bounds = RectD.From(r);
        return true;
    }
}
