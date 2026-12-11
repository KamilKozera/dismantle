using System.Windows.Forms;
using Dismantle.Diagnostics;
using Dismantle.Native;

namespace Dismantle.Input;

/// <summary>Akcja wywołana kombinacją z klawiszem Dismantle.</summary>
public enum DismantleAction
{
    Toggle,
    NextMode,
    ToggleAxisLock,
    ToggleFreeze,
    Profile, // + numer profilu (0..8)
    NextText,
    PreviousText,
}

/// <summary>
/// Obsługa "klawisza Dismantle" (domyślnie prawy Ctrl):
/// <list type="bullet">
/// <item>krótkie naciśnięcie (samo) - włącz/wyłącz,</item>
/// <item>przytrzymanie (samo) - chwilowe odwrócenie stanu (zerknięcie / przyciemnienie na chwilę),</item>
/// <item>+1…9 - profil; gdy przyciemnienie jest widoczne: +M - tryb, +B - blokada osi, +P - przypięcie,</item>
/// <item>+kółko myszy - rozmiar (z Shift - szerokość / przyciemnienie),</item>
/// <item>+przeciąganie lewym przyciskiem - rozciąganie jasnego fragmentu.</item>
/// </list>
/// Pozostałe kombinacje (np. prawy Ctrl+C) działają normalnie.
/// Wszystkie zdarzenia są wywoływane w wątku UI, już po powrocie z haka.
/// </summary>
internal sealed class DismantleKeyHandler : IDisposable
{
    private const int VK_SHIFT = 0x10;
    private const int WM_LBUTTONUP = 0x0202;

    private readonly SynchronizationContext _ui;
    private readonly KeyboardHook _keyboard;
    private readonly MouseHook _mouse;
    private readonly System.Windows.Forms.Timer _holdTimer;
    private readonly System.Windows.Forms.Timer _releaseWatch;
    private readonly System.Windows.Forms.Timer _hookRetry;
    private readonly HashSet<uint> _swallowedKeys = new();
    private int _hookFailures;

    private int _vk;
    private bool _swallowSelf; // klawisz, który nie jest modyfikatorem (np. Caps Lock), nie trafia do programów
    private long _downSince;
    private Action<int>? _capture; // wybór klawisza w ustawieniach: następny klawisz zamiast akcji
    private int _captureVk;
    private bool _down;
    private bool _comboUsed;
    private bool _holdActive;
    private bool _dragging;

    public DismantleKeyHandler(SynchronizationContext ui, string keyName, int holdDelayMs)
    {
        _ui = ui;
        _vk = ParseKey(keyName);
        _swallowSelf = !IsModifier(_vk);
        _holdTimer = new System.Windows.Forms.Timer { Interval = Math.Clamp(holdDelayMs, 100, 2000) };
        _holdTimer.Tick += (_, _) => OnHoldTimer();
        _releaseWatch = new System.Windows.Forms.Timer { Interval = 150 };
        _releaseWatch.Tick += (_, _) => CheckStuckKey();
        _mouse = new MouseHook(OnMouse);
        _keyboard = new KeyboardHook(OnKeyboard);

        // Hak klawiatury może się chwilowo nie założyć (bezpieczny pulpit UAC, ekran blokady) - ponawiaj co 2 s.
        _hookRetry = new System.Windows.Forms.Timer { Interval = 2000 };
        _hookRetry.Tick += (_, _) => InstallKeyboardHook();
        InstallKeyboardHook();
    }

    /// <summary>Hak klawiatury nie działa od dłuższego czasu (skróty są wtedy niedostępne).</summary>
    public event Action<int>? KeyboardHookFailed;

    public bool KeyboardHookInstalled => _keyboard.Installed;

    /// <summary>Stan do diagnostyki: haki, klawisz, przytrzymanie, przeciąganie.</summary>
    public object Stats => new
    {
        keyboardHook = _keyboard.Installed,
        keyboardHookFailures = _hookFailures,
        lastHookError = _keyboard.LastError == 0 ? null : HResults.Win32(_keyboard.LastError),
        mouseHook = _mouse.Installed,
        virtualKey = $"0x{_vk:X2}",
        holdDelayMs = _holdTimer.Interval,
        keyDown = _down,
        holding = _holdActive,
        dragging = _dragging,
    };

    private void InstallKeyboardHook()
    {
        if (_keyboard.TryInstall())
        {
            if (_hookFailures > 0) Log.Info(LogCat.Input, $"Keyboard hook installed after {_hookFailures} failed attempt(s)");
            else Log.Debug(LogCat.Input, "Keyboard hook installed", new { virtualKey = $"0x{_vk:X2}" });
            _hookFailures = 0;
            _hookRetry.Stop();
            return;
        }

        _hookFailures++;
        Log.Warn(LogCat.Input,
            $"Keyboard hook could not be installed ({HResults.Win32(_keyboard.LastError)}); shortcuts are inactive until it succeeds",
            new { attempt = _hookFailures, retryInMs = _hookRetry.Interval, win32Error = _keyboard.LastError },
            code: ErrorCodes.KeyboardHookFailed.Id);
        if (_hookFailures == 5) KeyboardHookFailed?.Invoke(_keyboard.LastError);
        _hookRetry.Start();
    }

    /// <summary>Akcja z klawiatury (Toggle, NextMode, ...). Drugi parametr: numer profilu dla Profile.</summary>
    public event Action<DismantleAction, int>? Action;

    /// <summary>Przytrzymanie zaczęło się (true) albo skończyło (false).</summary>
    public event Action<bool>? HoldChanged;

    /// <summary>Kółko myszy z klawiszem Dismantle: (liczba "ząbków", czy wciśnięty Shift).</summary>
    public event Action<double, bool>? Wheel;

    /// <summary>Początek (true) / koniec (false) rozciągania fragmentu myszą.</summary>
    public event Action<bool>? DragResize;

    /// <summary>Czy przyciemnienie jest teraz widoczne (wtedy działają M/B/P i kółko).</summary>
    public Func<bool> IsOverlayVisible { get; set; } = () => true;

    /// <summary>Czy w obecnym trybie da się rozciągać fragment myszą.</summary>
    public Func<bool> CanDragResize { get; set; } = () => true;

    /// <summary>Czy strzałki mają przechodzić po tekście (tryb "tekst pod myszką").</summary>
    public Func<bool> CanNavigateText { get; set; } = () => false;

    public void Configure(string keyName, int holdDelayMs)
    {
        _vk = ParseKey(keyName);
        _swallowSelf = !IsModifier(_vk);
        _holdTimer.Interval = Math.Clamp(holdDelayMs, 100, 2000);
    }

    /// <summary>
    /// Przechwyć następny klawisz (wybór klawisza Dismantle w ustawieniach). Nic się wtedy nie włącza, a klawisz nie
    /// trafia do programów. Liczy się ostatni klawisz wciśnięty przed pierwszym puszczeniem: przy AltGr Windows
    /// dokłada sztuczny lewy Ctrl przed prawym Altem. Zwraca akcję, która przerywa przechwytywanie.
    /// </summary>
    public Action BeginCapture(Action<int> onKey)
    {
        if (_down) Release(allowTap: false);
        _captureVk = 0;
        _capture = onKey;
        return () =>
        {
            _capture = null;
            _captureVk = 0;
        };
    }

    // ---------------- Klawiatura ----------------

    private bool OnKeyboard(int message, in Win32.KBDLLHOOKSTRUCT data)
    {
        bool isDown = message is Win32.WM_KEYDOWN or Win32.WM_SYSKEYDOWN;
        bool isUp = message is Win32.WM_KEYUP or Win32.WM_SYSKEYUP;
        uint vk = data.vkCode;

        if (_capture is { } capture)
        {
            if (isDown) _captureVk = (int)vk;
            else if (isUp && _captureVk != 0)
            {
                int key = _captureVk;
                _capture = null;
                _captureVk = 0;
                _ui.Post(_ => capture(key), null);
            }
            return true;
        }

        if (vk == _vk)
        {
            if (isDown)
            {
                if (!_down)
                {
                    _down = true;
                    _downSince = Environment.TickCount64;
                    _comboUsed = false;
                    _holdActive = false;
                    _holdTimer.Stop();
                    _holdTimer.Start();
                    _releaseWatch.Start();
                    _mouse.Install();
                }
                // Autopowtarzanie klawisza - ignoruj.
            }
            else if (isUp && _down)
            {
                Release(allowTap: true);
            }
            // Modyfikatora (np. prawy Ctrl) nie zjadamy - programy widzą normalny Ctrl. Inny klawisz (Caps Lock,
            // Insert, F13…) zjadamy, żeby przy okazji nie robił swojego (nie przełączał wielkich liter itp.).
            return _swallowSelf;
        }

        if (isUp && _swallowedKeys.Remove(vk)) return true;
        if (!_down || !isDown) return false;

        var action = MapCombo(vk, out int profile);
        _comboUsed = true;
        _holdTimer.Stop();
        if (action is null) return false; // zwykły skrót (np. Ctrl+C) - przepuść

        // Litery tylko gdy przyciemnienie jest widoczne - inaczej Ctrl+B/P/M działają w programach normalnie.
        if (action != DismantleAction.Profile && !IsOverlayVisible()) return false;
        // Strzałki tylko w trybie "tekst pod myszką" - inaczej Ctrl+strzałki działają normalnie (skok o słowo).
        if (action is DismantleAction.NextText or DismantleAction.PreviousText && !CanNavigateText()) return false;

        EndHold();
        _swallowedKeys.Add(vk);
        _ui.Post(_ => Action?.Invoke(action.Value, profile), null);
        return true;
    }

    private static DismantleAction? MapCombo(uint vk, out int profile)
    {
        profile = -1;
        if (vk is >= 0x31 and <= 0x39) { profile = (int)vk - 0x31; return DismantleAction.Profile; }   // 1..9
        if (vk is >= 0x61 and <= 0x69) { profile = (int)vk - 0x61; return DismantleAction.Profile; }   // NumPad 1..9
        return vk switch
        {
            0x4D => DismantleAction.NextMode,       // M
            0x42 => DismantleAction.ToggleAxisLock, // B
            0x50 => DismantleAction.ToggleFreeze,   // P
            0x28 => DismantleAction.NextText,       // strzałka w dół
            0x26 => DismantleAction.PreviousText,   // strzałka w górę
            _ => null,
        };
    }

    private void Release(bool allowTap)
    {
        _down = false;
        _holdTimer.Stop();
        _releaseWatch.Stop();
        if (!_dragging) _mouse.Uninstall(); // przy przeciąganiu odinstaluj dopiero po puszczeniu przycisku

        if (_holdActive)
        {
            EndHold();
        }
        else if (allowTap && !_comboUsed)
        {
            _ui.Post(_ => Action?.Invoke(DismantleAction.Toggle, -1), null);
        }
    }

    private void OnHoldTimer()
    {
        _holdTimer.Stop();
        if (_down && !_comboUsed && !_holdActive)
        {
            _holdActive = true;
            HoldChanged?.Invoke(true);
        }
    }

    private void EndHold()
    {
        if (!_holdActive) return;
        _holdActive = false;
        _ui.Post(_ => HoldChanged?.Invoke(false), null);
    }

    /// <summary>Gdyby zdarzenie puszczenia klawisza nie dotarło (np. ekran blokady), nie zostawiaj stanu "wciśnięty".</summary>
    private void CheckStuckKey()
    {
        if (!_down) return;
        // Zjadany klawisz nie zmienia stanu, który widzi GetAsyncKeyState - wtedy tylko limit czasu (30 s).
        bool released = _swallowSelf ? Environment.TickCount64 - _downSince > 30_000 : !Win32.IsKeyDown(_vk);
        if (released) Release(allowTap: false);
    }

    // ---------------- Mysz ----------------

    private bool OnMouse(int message, in Win32.MSLLHOOKSTRUCT data)
    {
        if (_dragging)
        {
            if (message == WM_LBUTTONUP)
            {
                _dragging = false;
                if (!_down) _mouse.Uninstall();
                _ui.Post(_ => DragResize?.Invoke(false), null);
                return true; // zjedz puszczenie - wciśnięcie też zjedliśmy
            }
            return false; // ruch myszy przepuszczamy (kursor ma się ruszać)
        }

        if (!_down) return false;

        switch (message)
        {
            case Win32.WM_MOUSEWHEEL:
            case Win32.WM_MOUSEHWHEEL:
            {
                _comboUsed = true;
                _holdTimer.Stop();
                EndHold();
                if (!IsOverlayVisible()) return false;

                double notches = (short)(data.mouseData >> 16) / 120.0;
                bool shift = message == Win32.WM_MOUSEHWHEEL || Win32.IsKeyDown(VK_SHIFT);
                _ui.Post(_ => Wheel?.Invoke(notches, shift), null);
                return true;
            }
            case Win32.WM_LBUTTONDOWN:
            {
                _comboUsed = true;
                _holdTimer.Stop();
                if (_holdActive || !IsOverlayVisible() || !CanDragResize()) return false;

                _dragging = true;
                _ui.Post(_ => DragResize?.Invoke(true), null);
                return true; // klik nie trafi do programu pod spodem
            }
            case Win32.WM_RBUTTONDOWN:
            case Win32.WM_MBUTTONDOWN:
            case Win32.WM_XBUTTONDOWN:
                // Ctrl+klik itp. - to nie jest "samo naciśnięcie" klawisza Dismantle.
                if (!_holdActive)
                {
                    _comboUsed = true;
                    _holdTimer.Stop();
                }
                return false;
        }
        return false;
    }

    // ---------------- Nazwy klawiszy ----------------

    private static string T(string key) => Localization.Loc.T(key);

    /// <summary>Klawisze z listy w ustawieniach: (wartość w config.json, nazwa w bieżącym języku). Inne: "Inny klawisz…".</summary>
    public static IReadOnlyList<(string Value, string Display)> SupportedKeys =>
    [
        ("RightCtrl", T("key.rightCtrl")),
        ("RightShift", T("key.rightShift")),
        ("CapsLock", "Caps Lock"),
        ("Apps", T("key.apps")),
        ("ScrollLock", "Scroll Lock"),
        ("Pause", "Pause / Break"),
        ("Insert", "Insert"),
        ("F13", "F13"), ("F14", "F14"), ("F15", "F15"), ("F16", "F16"),
        ("F17", "F17"), ("F18", "F18"), ("F19", "F19"), ("F20", "F20"),
    ];

    /// <summary>Krótka nazwa klawisza do podpowiedzi i skrótów (np. „Prawy Ctrl”).</summary>
    public static string KeyDisplayName(string keyName) => KeyDisplayName(ParseKey(keyName));

    /// <summary>Krótka nazwa klawisza o kodzie <paramref name="vk"/> (także klawiszy do pisania, do komunikatów).</summary>
    public static string KeyDisplayName(int vk)
    {
        switch (vk)
        {
            case 0xA3: return T("key.rightCtrl");
            case 0xA2: return T("key.leftCtrl");
            case 0xA1: return T("key.rightShift");
            case 0xA0: return T("key.leftShift");
            case 0xA5: return T("key.rightAlt");
            case 0xA4: return T("key.leftAlt");
            case 0x5B: return T("key.leftWin");
            case 0x5C: return T("key.rightWin");
            case 0x5D: return T("key.menu");
            case 0x20: return T("key.space");
            case 0x14: return "Caps Lock";
            case 0x90: return "Num Lock";
            case 0x91: return "Scroll Lock";
            case 0x13: return "Pause";
            case 0x2D: return "Insert";
            case 0x2E: return "Delete";
            case 0x24: return "Home";
            case 0x23: return "End";
            case 0x21: return "Page Up";
            case 0x22: return "Page Down";
            case 0x2C: return "Print Screen";
            case 0x0D: return "Enter";
            case 0x09: return "Tab";
            case 0x08: return "Backspace";
            case 0x1B: return "Esc";
            case 0x25: return "←";
            case 0x26: return "↑";
            case 0x27: return "→";
            case 0x28: return "↓";
        }
        if (vk is >= 0x70 and <= 0x87) return $"F{vk - 0x70 + 1}";
        if (vk is >= 0x60 and <= 0x69) return $"Num {vk - 0x60}";
        // Klawisz, który pisze znak (litera, cyfra, interpunkcja): ten znak w bieżącym układzie klawiatury.
        var ch = (char)(Win32.MapVirtualKey((uint)vk, Win32.MAPVK_VK_TO_CHAR) & 0xFFFF);
        if (ch > ' ' && !char.IsControl(ch)) return char.ToUpper(ch, System.Globalization.CultureInfo.CurrentCulture).ToString();
        return ((Keys)vk).ToString();
    }

    /// <summary>Nazwa klawisza do config.json (odczytywana z powrotem przez <see cref="TryParseKey"/>).</summary>
    public static string KeyName(int vk) => vk switch
    {
        0xA3 => "RightCtrl",
        0xA2 => "LeftCtrl",
        0xA1 => "RightShift",
        0xA0 => "LeftShift",
        0xA5 => "RightAlt",
        0xA4 => "LeftAlt",
        0x5B => "LeftWin",
        0x5C => "RightWin",
        0x5D => "Apps",
        0x14 => "CapsLock",
        0x90 => "NumLock",
        0x91 => "ScrollLock",
        0x13 => "Pause",
        0x2D => "Insert",
        0x2E => "Delete",
        >= 0x70 and <= 0x87 => $"F{vk - 0x70 + 1}",
        _ => ((Keys)vk).ToString(),
    };

    /// <summary>
    /// Czy klawisz może być klawiszem Dismantle. Nie mogą: klawisze do pisania (litery, cyfry, spacja, interpunkcja,
    /// klawiatura numeryczna, Enter, Tab, Backspace, Esc) i strzałki - są potrzebne w programach i w skrótach
    /// Dismantle (cyfry, M, B, P, strzałki). Każdy inny klawisz może.
    /// </summary>
    public static bool CanBeDismantleKey(int vk) => vk switch
    {
        <= 0x07 or >= 0xFF => false,                       // brak klawisza i przyciski myszy
        0x08 or 0x09 or 0x0D or 0x1B or 0x20 => false,     // Backspace, Tab, Enter, Esc, spacja
        0x10 or 0x11 or 0x12 => false,                     // Shift, Ctrl, Alt bez strony (hak podaje lewy albo prawy)
        >= 0x25 and <= 0x28 => false,                      // strzałki
        >= 0x30 and <= 0x39 => false,                      // cyfry
        >= 0x41 and <= 0x5A => false,                      // litery
        >= 0x60 and <= 0x6F => false,                      // klawiatura numeryczna
        >= 0xBA and <= 0xC0 => false,                      // interpunkcja (OEM)
        >= 0xDB and <= 0xDF => false,
        0xE2 => false,
        _ => true,
    };

    /// <summary>Modyfikator (Ctrl, Shift, Alt, Windows): nie jest zjadany, bo programy używają go w skrótach.</summary>
    private static bool IsModifier(int vk) => vk is >= 0xA0 and <= 0xA5 or 0x5B or 0x5C;

    /// <summary>Kod klawisza z config.json; nieznana albo niedozwolona nazwa (np. litera) → prawy Ctrl.</summary>
    public static int ParseKey(string? name) => TryParseKey(name, out var vk) && CanBeDismantleKey(vk) ? vk : 0xA3;

    /// <summary>Czy nazwa klawisza jest znana (bez cichego zastępowania prawym Ctrl) - do walidacji.</summary>
    public static bool IsKnownKey(string? name) => !string.IsNullOrWhiteSpace(name) && TryParseKey(name, out _);

    /// <summary>Znana nazwa klawisza, który może być klawiszem Dismantle (pusta = domyślny prawy Ctrl).</summary>
    public static bool IsAllowedKey(string? name) => TryParseKey(name, out var vk) && CanBeDismantleKey(vk);

    public static bool TryParseKey(string? name, out int vk)
    {
        vk = 0xA3;
        var n = (name ?? string.Empty).Trim().Replace(" ", "").Replace("_", "").Replace("-", "").ToLowerInvariant();
        switch (n)
        {
            case "":
                return true;
            case "rightctrl":
            case "rctrl":
            case "rightcontrol":
            case "rcontrol":
            case "rcontrolkey":
                vk = 0xA3;
                return true;
            case "leftctrl":
            case "lctrl":
            case "leftcontrol":
            case "lcontrol":
            case "lcontrolkey":
                vk = 0xA2;
                return true;
            case "rightshift":
            case "rshift":
            case "rshiftkey":
                vk = 0xA1;
                return true;
            case "leftshift":
            case "lshift":
            case "lshiftkey":
                vk = 0xA0;
                return true;
            case "rightalt":
            case "ralt":
            case "altgr":
            case "rmenu":
                vk = 0xA5;
                return true;
            case "leftalt":
            case "lalt":
            case "lmenu":
                vk = 0xA4;
                return true;
            case "leftwin":
            case "lwin":
            case "leftwindows":
                vk = 0x5B;
                return true;
            case "rightwin":
            case "rwin":
            case "rightwindows":
                vk = 0x5C;
                return true;
            case "apps":
            case "menu":
            case "contextmenu":
                vk = 0x5D;
                return true;
            case "capslock":
            case "caps":
            case "capital":
                vk = 0x14;
                return true;
            case "numlock":
                vk = 0x90;
                return true;
            case "scrolllock":
            case "scroll":
                vk = 0x91;
                return true;
            case "pause":
            case "break":
                vk = 0x13;
                return true;
            case "insert":
            case "ins":
                vk = 0x2D;
                return true;
            case "delete":
            case "del":
                vk = 0x2E;
                return true;
        }
        if (n.Length >= 2 && n[0] == 'f' && int.TryParse(n[1..], out var f) && f is >= 1 and <= 24)
        {
            vk = 0x70 + (f - 1);
            return true;
        }
        if (Enum.TryParse<Keys>(name, ignoreCase: true, out var key) && (int)key is > 0 and < 256)
        {
            vk = (int)key;
            return true;
        }
        return false;
    }

    public void Dispose()
    {
        _hookRetry.Dispose();
        _keyboard.Dispose();
        _mouse.Dispose();
        _holdTimer.Dispose();
        _releaseWatch.Dispose();
    }
}
