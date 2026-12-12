using System.Diagnostics;
using System.Windows.Automation;
using Dismantle.Config;
using Dismantle.Core;
using Dismantle.Diagnostics;
using Dismantle.Localization;
using Dismantle.Native;

namespace Dismantle.Element;

/// <summary>Czego tryb "element pod myszką" potrzebuje od kontrolera w danej chwili.</summary>
internal readonly record struct ElementRequest(bool Active, double PaddingDip, IReadOnlyList<MonitorInfo> Monitors);

/// <summary>Element interfejsu z drzewa UI Automation (z zapamiętanym prostokątem i opisem).</summary>
internal sealed class ElementInfo
{
    public required AutomationElement Element { get; init; }
    public required RectD Rect { get; set; }
    public required string Kind { get; init; }
    public required string Name { get; init; }
}

/// <summary>Podświetlany element.</summary>
internal sealed class ElementSelection
{
    public required RectD Rect { get; init; }
    public required string Kind { get; init; }
    public required string Name { get; init; }
    /// <summary>Poziom w łańcuchu (0 = najgłębszy element pod kursorem).</summary>
    public required int Level { get; init; }
    public required int LevelCount { get; init; }

    public string Description => string.IsNullOrWhiteSpace(Name) ? Kind : $"{Kind}: {Shorten(Name)}";

    private static string Shorten(string s)
    {
        s = s.Replace('\n', ' ').Replace('\r', ' ').Trim();
        return s.Length <= 40 ? s : s[..40] + "…";
    }
}

/// <summary>
/// Wątek w tle: pyta UI Automation (to samo, z czego korzystają czytniki ekranu), jaki element
/// jest pod kursorem, i buduje łańcuch od najgłębszego elementu (np. słowo w akapicie) do okna.
/// Domyślnie podświetla pierwszy "sensowny" element - wystarczająco duży, ale mniejszy niż całe okno.
/// Kółko myszy przesuwa po łańcuchu (większy / mniejszy element), strzałki - do sąsiedniego elementu.
/// </summary>
internal sealed class ElementTracker : IDisposable
{
    private const int TickMs = 60;
    private const int RefreshMs = 500;
    private const int FullQueryIdleMs = 2000;
    private const int MaxDepth = 30;

    private readonly Func<ElementRequest> _request;
    private readonly Action _updated;
    private readonly AutoResetEvent _wake = new(false);
    private readonly Thread _thread;
    private readonly object _lock = new();
    private volatile bool _stop;
    private volatile ElementSelection? _current;

    // Stan pod blokadą (czytany też z wątku UI przy zmianie poziomu kółkiem)
    private List<ElementInfo> _chain = new();
    private int _defaultLevel;
    private int _levelOffset;
    private double _pad;
    private double _wheel;

    // Tylko wątek roboczy
    private int _lastX = int.MinValue, _lastY = int.MinValue;
    private long _lastRefresh;
    private long _lastFullQuery;
    private int _pendingNav;
    private bool _hasOverride;
    private int _overrideMouseX, _overrideMouseY;

    public ElementTracker(Func<ElementRequest> request, Action updated)
    {
        _request = request;
        _updated = updated;
        _thread = new Thread(Run) { IsBackground = true, Name = "Dismantle UI Automation", Priority = ThreadPriority.BelowNormal };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }

    public ElementSelection? Current => _current;

    /// <summary>Stan do diagnostyki: zaznaczony element, długość łańcucha przodków, przesunięcie poziomu kółkiem.</summary>
    public object Stats
    {
        get
        {
            var c = _current;
            lock (_lock)
            {
                return new
                {
                    running = _thread.IsAlive,
                    chainLength = _chain.Count,
                    defaultLevel = _defaultLevel,
                    levelOffset = _levelOffset,
                    selection = c is null ? null : new
                    {
                        kind = c.Kind,
                        name = c.Name,
                        level = c.Level,
                        levels = c.LevelCount,
                        rect = $"{c.Rect.Left:0},{c.Rect.Top:0},{c.Rect.Right:0},{c.Rect.Bottom:0}",
                    },
                };
            }
        }
    }

    public void Wake() => _wake.Set();

    /// <summary>Większy (+1) / mniejszy (-1) element. Zwraca informację do podpowiedzi albo null, gdy nic się nie zmieniło.</summary>
    public Feedback? ChangeLevel(double notches)
    {
        lock (_lock)
        {
            if (_chain.Count == 0) return null;
            _wheel += notches;
            if (Math.Abs(_wheel) < 0.9) return null;
            int step = Math.Sign(_wheel);
            _wheel = 0;
            int level = Math.Clamp(_defaultLevel + _levelOffset, 0, _chain.Count - 1);
            int next = Math.Clamp(level + step, 0, _chain.Count - 1);
            if (next == level)
                return new Feedback(Loc.T(step > 0 ? "osd.element.largest" : "osd.element.smallest"), Loc.T("osd.element.hint"), FocusMode.Element);
            _levelOffset = next - _defaultLevel;
            PublishLocked();
            var sel = _current;
            return sel is null ? null : new Feedback(sel.Description, Loc.T(step > 0 ? "osd.element.larger" : "osd.element.smaller"), FocusMode.Element);
        }
    }

    /// <summary>Następny (+1) / poprzedni (-1) element na tym samym poziomie.</summary>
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
                    lock (_lock)
                    {
                        _current = null;
                        _chain = new();
                        _levelOffset = 0;
                    }
                    _lastX = _lastY = int.MinValue;
                    _hasOverride = false;
                }
                _wake.WaitOne();
                continue;
            }

            try
            {
                Tick(req);
            }
            catch (Exception ex) when (IsTransient(ex))
            {
                // Element zniknął, okno się zamknęło, aplikacja nie odpowiada - normalne w UI Automation.
                Diag.Expected(ex, LogCat.Uia, "UI Automation query failed; retrying");
                _lastX = _lastY = int.MinValue;
                Thread.Sleep(200);
            }
            catch (Exception ex)
            {
                Diag.Unexpected(ex, LogCat.Uia, "finding the element under the mouse", canThrow: false, code: ErrorCodes.UiaFailed);
                _lastX = _lastY = int.MinValue;
                Thread.Sleep(200);
            }
            _wake.WaitOne(TickMs);
        }
    }

    private void Tick(ElementRequest req)
    {
        if (req.Monitors.Count == 0) return;
        Win32.GetCursorPos(out var mouse);
        var monitor = Monitors.FromPoint(req.Monitors, mouse.X, mouse.Y);
        double pad = req.PaddingDip * monitor.Scale;

        // Strzałki: sąsiedni element
        int nav = Interlocked.Exchange(ref _pendingNav, 0);
        if (nav != 0)
        {
            NavigateSibling(nav, pad, mouse);
            return;
        }

        if (_hasOverride)
        {
            if (Math.Abs(mouse.X - _overrideMouseX) <= 12 && Math.Abs(mouse.Y - _overrideMouseY) <= 12)
            {
                RefreshRect(pad);
                return;
            }
            _hasOverride = false;
            _lastX = _lastY = int.MinValue;
        }

        bool moved = Math.Abs(mouse.X - _lastX) > 2 || Math.Abs(mouse.Y - _lastY) > 2;
        bool refresh = Stopwatch.GetElapsedTime(_lastRefresh).TotalMilliseconds >= RefreshMs;
        if (!moved && !refresh && Math.Abs(pad - _pad) < 0.5) return;

        // Kursor stoi: zwykle wystarczy odświeżyć prostokąty (tanie, np. po przewinięciu strony).
        // Pełne pytanie "co jest pod kursorem" (droższe, angażuje też program pod spodem) - rzadziej.
        if (!moved && _chain.Count > 0 && Stopwatch.GetElapsedTime(_lastFullQuery).TotalMilliseconds < FullQueryIdleMs)
        {
            _lastRefresh = 0;
            RefreshRect(pad);
            return;
        }

        _lastX = mouse.X;
        _lastY = mouse.Y;
        _lastRefresh = Stopwatch.GetTimestamp();
        _lastFullQuery = _lastRefresh;

        var cache = CreateChainCache();
        AutomationElement? deepest;
        using (cache.Activate())
            deepest = AutomationElement.FromPoint(new System.Windows.Point(mouse.X, mouse.Y)); // od razu z prostokątem, rodzajem, nazwą i procesem
        if (deepest is not null) deepest = WithCache(deepest, cache);
        if (deepest is null || deepest.Cached.ProcessId == Environment.ProcessId)
        {
            // Pod kursorem nasze okno (np. podpowiedź) - zostaw poprzedni wynik.
            return;
        }

        var chain = BuildChain(deepest);
        lock (_lock)
        {
            // Jeśli kółkiem wybrano większy element (np. całą tabelę), a kursor nadal jest w nim -
            // zostań przy nim. Gdy kursor wyjedzie poza niego, wróć do domyślnego poziomu.
            RectD? selected = _chain.Count > 0 && _levelOffset != 0
                ? _chain[Math.Clamp(_defaultLevel + _levelOffset, 0, _chain.Count - 1)].Rect
                : null;
            _chain = chain;
            _defaultLevel = DefaultLevel(chain, monitor.Scale);
            _levelOffset = 0;
            if (selected is { } sr)
            {
                int same = chain.FindIndex(c => c.Rect.CloseTo(sr, 3));
                if (same >= 0) _levelOffset = same - _defaultLevel;
            }
            _pad = pad;
            PublishLocked();
        }
    }

    private void RefreshRect(double pad)
    {
        if (Stopwatch.GetElapsedTime(_lastRefresh).TotalMilliseconds < RefreshMs && Math.Abs(pad - _pad) < 0.5) return;
        _lastRefresh = Stopwatch.GetTimestamp();
        lock (_lock)
        {
            for (int i = _chain.Count - 1; i >= 0; i--)
            {
                var r = SafeRect(_chain[i].Element);
                if (r is not { } rect) continue;
                if (i + 1 < _chain.Count)
                {
                    var p = _chain[i + 1].Rect;
                    rect = new RectD(Math.Max(rect.Left, p.Left), Math.Max(rect.Top, p.Top), Math.Min(rect.Right, p.Right), Math.Min(rect.Bottom, p.Bottom));
                }
                if (rect.Width >= 2 && rect.Height >= 2) _chain[i].Rect = rect;
            }
            _pad = pad;
            PublishLocked();
        }
    }

    private void NavigateSibling(int dir, double pad, Win32.POINT mouse)
    {
        ElementInfo? from;
        lock (_lock)
        {
            if (_chain.Count == 0) return;
            from = _chain[Math.Clamp(_defaultLevel + _levelOffset, 0, _chain.Count - 1)];
        }

        // Sąsiad na tym samym poziomie; gdy go nie ma (np. pierwszy obrazek w grupie) - sąsiad rodzica, do 3 poziomów w górę.
        var walker = TreeWalker.ControlViewWalker;
        var root = AutomationElement.RootElement;
        AutomationElement? sibling = null;
        AutomationElement? level = from.Element;
        var cache = CreateChainCache(); // sąsiedzi i rodzice przychodzą od razu z prostokątem i rodzajem
        for (int up = 0; up < 4 && level is not null && sibling is null; up++)
        {
            var candidate = level;
            for (int guard = 0; guard < 50; guard++)
            {
                candidate = dir > 0 ? walker.GetNextSibling(candidate, cache) : walker.GetPreviousSibling(candidate, cache);
                if (candidate is null) break;
                var r = ReadRect(candidate, cached: true);
                if (r is { } rect && rect.Width >= 4 && rect.Height >= 4)
                {
                    sibling = candidate;
                    break;
                }
            }
            if (sibling is not null) break;
            var parent = walker.GetParent(level, cache);
            if (parent is null || parent == root || SafeKindIsWindow(parent, cached: true)) break;
            level = parent;
        }
        if (sibling is null) return;

        var chain = BuildChain(sibling);
        if (chain.Count == 0) return;
        lock (_lock)
        {
            _chain = chain;
            _defaultLevel = 0;
            _levelOffset = 0;
            _pad = pad;
            PublishLocked();
        }
        _hasOverride = true;
        _overrideMouseX = mouse.X;
        _overrideMouseY = mouse.Y;
    }

    private void PublishLocked()
    {
        ElementSelection? sel = null;
        if (_chain.Count > 0)
        {
            int level = Math.Clamp(_defaultLevel + _levelOffset, 0, _chain.Count - 1);
            var info = _chain[level];
            var r = info.Rect;
            sel = new ElementSelection
            {
                Rect = new RectD(r.Left - _pad, r.Top - _pad, r.Right + _pad, r.Bottom + _pad),
                Kind = info.Kind,
                Name = info.Name,
                Level = level,
                LevelCount = _chain.Count,
            };
        }

        var old = _current;
        if (sel is null && old is null) return;
        if (sel is not null && old is not null && sel.Rect.CloseTo(old.Rect, 1) && sel.Level == old.Level) return;
        _current = sel;
        if (sel is not null && Log.IsEnabled(LogLevel.Trace, LogCat.Uia))
            Log.Trace(LogCat.Uia, "Element selected", new { level = sel.Level, levels = sel.LevelCount, kind = sel.Kind, name = sel.Name, rect = $"{sel.Rect.Left:0},{sel.Rect.Top:0},{sel.Rect.Right:0},{sel.Rect.Bottom:0}" });
        _updated();
    }

    // ---------------- Łańcuch elementów ----------------

    /// <summary>
    /// Od elementu w górę do okna najwyższego poziomu (bez pulpitu). Elementy o tym samym prostokącie są łączone.
    /// Z <paramref name="useCache"/> (zawsze w programie) każdy element przychodzi od razu z prostokątem, rodzajem
    /// i nazwą - jedno zapytanie do programu pod kursorem na element zamiast czterech-pięciu. Bez pamięci
    /// podręcznej tylko do porównania (`dismantle --dev dev uia`).
    /// </summary>
    internal static List<ElementInfo> BuildChain(AutomationElement deepest, bool useCache = true)
    {
        var chain = new List<ElementInfo>();
        var walker = TreeWalker.ControlViewWalker;
        var root = AutomationElement.RootElement;
        var cache = useCache ? CreateChainCache() : null;
        AutomationElement? el = cache is null ? deepest : WithCache(deepest, cache);
        for (int depth = 0; el is not null && depth < MaxDepth; depth++)
        {
            if (el == root) break;
            var rect = ReadRect(el, useCache);
            if (rect is { } r && r.Width >= 2 && r.Height >= 2)
            {
                var info = new ElementInfo { Element = el, Rect = r, Kind = KindName(el, useCache), Name = ReadName(el, useCache) };
                if (chain.Count > 0 && chain[^1].Rect.CloseTo(r, 1.5))
                    chain[^1] = info; // ten sam prostokąt - zostaw bardziej zewnętrzny (zwykle ma lepszy typ)
                else
                    chain.Add(info);
            }
            AutomationElement? parent;
            try { parent = cache is null ? walker.GetParent(el) : walker.GetParent(el, cache); } // z prośbą: rodzic od razu z właściwościami
            catch (Exception ex) when (IsTransient(ex))
            {
                Diag.Expected(ex, LogCat.Uia, "parent element not available");
                break;
            }
            if (parent is null || parent == root) break;
            el = parent;
        }

        // Przytnij do widocznej części: element przewinięty częściowo poza okno (np. cała strona)
        // jest ograniczany przez prostokąty swoich przodków.
        for (int i = chain.Count - 2; i >= 0; i--)
        {
            var r = chain[i].Rect;
            var p = chain[i + 1].Rect;
            var clipped = new RectD(Math.Max(r.Left, p.Left), Math.Max(r.Top, p.Top), Math.Min(r.Right, p.Right), Math.Min(r.Bottom, p.Bottom));
            if (clipped.Width < 2 || clipped.Height < 2) chain.RemoveAt(i);
            else chain[i].Rect = clipped;
        }
        return chain;
    }

    /// <summary>
    /// Pierwszy (od najgłębszego) element, który ma sens jako "element": co najmniej ~40×20 px logicznych
    /// i wyraźnie mniejszy niż całe okno.
    /// </summary>
    internal static int DefaultLevel(List<ElementInfo> chain, double scale)
    {
        if (chain.Count == 0) return 0;
        var window = chain[^1].Rect;
        double windowArea = Math.Max(1, window.Width * window.Height);
        double minW = 40 * scale, minH = 20 * scale;
        for (int i = 0; i < chain.Count; i++)
        {
            var r = chain[i].Rect;
            if (r.Width < minW || r.Height < minH) continue;
            if (r.Width * r.Height > 0.85 * windowArea) break;
            return i;
        }
        return 0;
    }

    /// <summary>
    /// Prośba o pamięć podręczną: wszystko, czego łańcuch potrzebuje o elemencie, w jednym przejściu między
    /// procesami. Bez niej każdy element to osobne zapytania o prostokąt, rodzaj, nazwę i rodzica - przy
    /// przeglądarce i głębokim drzewie nawet ~150 na jeden ruch myszy, co spowalnia i Dismantle, i tamten program.
    /// Nowa przy każdym użyciu (CacheRequest nie jest bezpieczny dla wątków). Tryb Full: element zostaje
    /// "żywy", więc później można odświeżać jego prostokąt i chodzić po sąsiadach.
    /// </summary>
    private static CacheRequest CreateChainCache()
    {
        var cache = new CacheRequest { TreeScope = TreeScope.Element, AutomationElementMode = AutomationElementMode.Full };
        cache.Add(AutomationElement.BoundingRectangleProperty);
        cache.Add(AutomationElement.ControlTypeProperty);
        cache.Add(AutomationElement.LocalizedControlTypeProperty);
        cache.Add(AutomationElement.NameProperty);
        cache.Add(AutomationElement.ProcessIdProperty);
        return cache;
    }

    /// <summary>Element z pamięcią podręczną (FromPoint przy aktywnej prośbie zwykle już ją ma; inaczej jedno zapytanie).</summary>
    private static AutomationElement WithCache(AutomationElement el, CacheRequest cache)
    {
        try
        {
            _ = el.Cached.BoundingRectangle;
            _ = el.Cached.ProcessId;
            return el;
        }
        catch (InvalidOperationException)
        {
            return el.GetUpdatedCache(cache); // np. element z diagnostyki albo z wcześniejszego łańcucha
        }
    }

    /// <summary>Aktualny prostokąt (odświeżanie po przewinięciu).</summary>
    private static RectD? SafeRect(AutomationElement el) => ReadRect(el, cached: false);

    private static RectD? ReadRect(AutomationElement el, bool cached)
    {
        try
        {
            var r = cached ? el.Cached.BoundingRectangle : el.Current.BoundingRectangle;
            if (r.IsEmpty || double.IsInfinity(r.Width) || r.Width <= 0 || r.Height <= 0) return null;
            return new RectD(r.Left, r.Top, r.Right, r.Bottom);
        }
        catch (Exception ex) when (IsTransient(ex))
        {
            Diag.Expected(ex, LogCat.Uia, "bounding rectangle not available");
            return null;
        }
    }

    private static bool SafeKindIsWindow(AutomationElement el, bool cached)
    {
        try { return (cached ? el.Cached.ControlType : el.Current.ControlType) == ControlType.Window; }
        catch (Exception ex) when (IsTransient(ex))
        {
            Diag.Expected(ex, LogCat.Uia, "control type not available");
            return true;
        }
    }

    private static string ReadName(AutomationElement el, bool cached)
    {
        try { return (cached ? el.Cached.Name : el.Current.Name) ?? string.Empty; }
        catch (Exception ex) when (IsTransient(ex))
        {
            Diag.Expected(ex, LogCat.Uia, "element name not available");
            return string.Empty;
        }
    }

    /// <summary>Rodzaj elementu → klucz tłumaczenia (element.kind.*).</summary>
    private static readonly Dictionary<int, string> Kinds = new()
    {
        [ControlType.Button.Id] = "button",
        [ControlType.Calendar.Id] = "calendar",
        [ControlType.CheckBox.Id] = "checkbox",
        [ControlType.ComboBox.Id] = "combobox",
        [ControlType.Custom.Id] = "element",
        [ControlType.DataGrid.Id] = "table",
        [ControlType.DataItem.Id] = "tableItem",
        [ControlType.Document.Id] = "document",
        [ControlType.Edit.Id] = "edit",
        [ControlType.Group.Id] = "group",
        [ControlType.Header.Id] = "header",
        [ControlType.HeaderItem.Id] = "headerItem",
        [ControlType.Hyperlink.Id] = "link",
        [ControlType.Image.Id] = "image",
        [ControlType.List.Id] = "list",
        [ControlType.ListItem.Id] = "listItem",
        [ControlType.Menu.Id] = "menu",
        [ControlType.MenuBar.Id] = "menuBar",
        [ControlType.MenuItem.Id] = "menuItem",
        [ControlType.Pane.Id] = "pane",
        [ControlType.ProgressBar.Id] = "progressBar",
        [ControlType.RadioButton.Id] = "radio",
        [ControlType.ScrollBar.Id] = "scrollBar",
        [ControlType.Separator.Id] = "separator",
        [ControlType.Slider.Id] = "slider",
        [ControlType.Spinner.Id] = "spinner",
        [ControlType.SplitButton.Id] = "button",
        [ControlType.StatusBar.Id] = "statusBar",
        [ControlType.Tab.Id] = "tabs",
        [ControlType.TabItem.Id] = "tab",
        [ControlType.Table.Id] = "table",
        [ControlType.Text.Id] = "text",
        [ControlType.Thumb.Id] = "thumb",
        [ControlType.TitleBar.Id] = "titleBar",
        [ControlType.ToolBar.Id] = "toolBar",
        [ControlType.ToolTip.Id] = "toolTip",
        [ControlType.Tree.Id] = "tree",
        [ControlType.TreeItem.Id] = "treeItem",
        [ControlType.Window.Id] = "window",
    };

    private static string KindName(AutomationElement el, bool cached)
    {
        try
        {
            var type = cached ? el.Cached.ControlType : el.Current.ControlType;
            if (type is not null && Kinds.TryGetValue(type.Id, out var key)) return Loc.T("element.kind." + key);
            // Nieznany rodzaj - nazwa, którą podaje sam Windows (w języku systemu).
            var local = cached ? el.Cached.LocalizedControlType : el.Current.LocalizedControlType;
            return string.IsNullOrWhiteSpace(local) ? Loc.T("element.kind.element") : local;
        }
        catch (Exception ex) when (IsTransient(ex))
        {
            Diag.Expected(ex, LogCat.Uia, "control type not available");
            return Loc.T("element.kind.element");
        }
    }

    /// <summary>
    /// Wyjątki, które w UI Automation są codziennością: element zniknął, aplikacja nie odpowiada,
    /// połączenie z procesem zerwane. Inne (np. NullReferenceException) to błąd w naszym kodzie.
    /// </summary>
    internal static bool IsTransient(Exception ex) =>
        ex is ElementNotAvailableException or ElementNotEnabledException or System.Runtime.InteropServices.COMException
            or TimeoutException or InvalidOperationException or UnauthorizedAccessException or ArgumentException;

    public void Dispose()
    {
        _stop = true;
        _wake.Set();
        _thread.Join(2000);
        _wake.Dispose();
    }
}
