using Dimmer.Config;
using Dimmer.Native;

namespace Dimmer.Core;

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
/// Stan dimmera: włączony/wyłączony, aktywny profil, tryb, wygładzony prostokąt.
/// Metody wywołuje wątek UI (skróty), a Update — wątek renderujący; wszystko pod jedną blokadą.
/// </summary>
public sealed class FocusController
{
    private readonly object _lock = new();
    private readonly HashSet<IntPtr> _ownWindows = new();
    private AppConfig _config;
    private Profile _profile;
    private IReadOnlyList<MonitorInfo> _monitors = [];

    private bool _enabled;
    private bool _invertHeld;
    private FocusMode _mode;
    private AxisLock _axisLock;
    private bool _frozen;

    // Stan animacji (używany tylko w Update, pod blokadą)
    private double _visibility;
    private float[] _monitorFactors = [];
    private bool _hasRect;
    private RectD _current;
    private RectD _target;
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
        _mode = _profile.Mode;
        _axisLock = _profile.AxisLock;
        _enabled = config.StartEnabled;
    }

    // ---------------- Odczyt stanu (dla UI) ----------------

    public bool Enabled { get { lock (_lock) return _enabled; } }
    public bool EffectiveVisible { get { lock (_lock) return _enabled ^ _invertHeld; } }
    public FocusMode Mode { get { lock (_lock) return _mode; } }
    public AxisLock AxisLock { get { lock (_lock) return _axisLock; } }
    public bool Frozen { get { lock (_lock) return _frozen; } }
    public Profile Profile { get { lock (_lock) return _profile; } }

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

    /// <summary>Nowa konfiguracja (np. po edycji config.json).</summary>
    public void ApplyConfig(AppConfig config)
    {
        lock (_lock)
        {
            var oldName = _profile.Name;
            var oldMode = _profile.Mode;
            _config = config;
            _profile = config.GetActiveProfile();
            if (_profile.Name != oldName || _profile.Mode != oldMode)
            {
                _mode = _profile.Mode;
                _frozen = false;
            }
            _axisLock = _profile.AxisLock;
        }
        Changed?.Invoke();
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

    /// <summary>Przytrzymanie klawisza dimmera: chwilowo odwraca stan.</summary>
    public void SetInvertHeld(bool held)
    {
        lock (_lock)
        {
            if (_invertHeld == held) return;
            _invertHeld = held;
        }
        Changed?.Invoke();
    }

    public Profile SelectProfile(int index)
    {
        Profile p;
        lock (_lock)
        {
            if (index < 0 || index >= _config.Profiles.Count) return _profile;
            p = _config.Profiles[index];
            _config.ActiveProfile = p.Name;
            _profile = p;
            _mode = p.Mode;
            _axisLock = p.AxisLock;
            _frozen = false;
            _enabled = true;
        }
        Changed?.Invoke();
        return p;
    }

    public FocusMode NextMode()
    {
        FocusMode m;
        lock (_lock)
        {
            _mode = _mode switch
            {
                FocusMode.Spotlight => FocusMode.Ruler,
                FocusMode.Ruler => FocusMode.ActiveWindow,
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

    /// <summary>
    /// Kółko myszy z klawiszem dimmera. Zwraca opis zmiany do pokazania na ekranie.
    /// </summary>
    public string AdjustWithWheel(double notches, bool shift)
    {
        string result;
        lock (_lock)
        {
            var p = _profile;
            double factor = Math.Pow(1.1, notches);
            bool opacity = _mode == FocusMode.ActiveWindow || (shift && _mode == FocusMode.Ruler);
            if (opacity)
            {
                p.DimOpacity = Math.Clamp(Math.Round(p.DimOpacity + 0.05 * notches, 2), 0.05, 1.0);
                result = $"Przyciemnienie: {p.DimOpacity * 100:0}%";
            }
            else if (shift)
            {
                p.Width = Math.Clamp(Math.Round(p.Width * factor), 40, 8000);
                result = $"Szerokość: {p.Width:0}";
            }
            else
            {
                p.Height = Math.Clamp(Math.Round(p.Height * factor), 16, 8000);
                result = $"Wysokość: {p.Height:0}";
            }
        }
        Changed?.Invoke();
        return result;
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

            if (!_frozen || !_hasRect)
            {
                if (TryComputeTarget(p, cursor, cursorMonitor, scale, out var target))
                    _target = target;
                else if (!_hasRect)
                    _target = cursorMonitor.Bounds;
            }

            bool animating = _visibility > 0 && _visibility < 1;
            if (!_hasRect || _snapNext)
            {
                _current = _target;
                _hasRect = true;
                _snapNext = false;
            }
            else if (!_current.CloseTo(_target, 0.25))
            {
                double k = p.Smoothing <= 0 ? 1 : 1 - Math.Exp(-dt / p.Smoothing);
                _current = _current.Lerp(_target, k);
                if (_current.CloseTo(_target, 0.25)) _current = _target;
                else animating = true;
            }
            else
            {
                _current = _target;
            }

            frame.Holes.Add(new Hole(_current, p.CornerRadius * scale));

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
            frame.Feather = (float)(p.Feather * scale);
            frame.BorderWidth = (float)(p.BorderWidth * scale);
            frame.Glow = (float)(p.Glow * scale);
            frame.Animating = animating;
        }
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

    private bool TryGetWindowBounds(IntPtr hwnd, out RectD bounds)
    {
        bounds = default;
        if (hwnd == IntPtr.Zero || _ownWindows.Contains(hwnd)) return false;
        if (!Win32.IsWindowVisible(hwnd) || Win32.IsIconic(hwnd)) return false;
        if (Win32.DwmGetWindowAttribute(hwnd, Win32.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return false;
        if (ShellClasses.Contains(Win32.GetClassName(hwnd))) return false;

        Win32.RECT r;
        if (Win32.DwmGetWindowAttribute(hwnd, Win32.DWMWA_EXTENDED_FRAME_BOUNDS, out r, System.Runtime.InteropServices.Marshal.SizeOf<Win32.RECT>()) != 0 &&
            !Win32.GetWindowRect(hwnd, out r))
            return false;
        if (r.Width <= 0 || r.Height <= 0) return false;

        bounds = RectD.From(r);
        return true;
    }
}
