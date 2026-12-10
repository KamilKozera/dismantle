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
    private bool _down;
    private bool _comboUsed;
    private bool _holdActive;
    private bool _dragging;

    public DismantleKeyHandler(SynchronizationContext ui, string keyName, int holdDelayMs)
    {
        _ui = ui;
        _vk = ParseKey(keyName);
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
        _holdTimer.Interval = Math.Clamp(holdDelayMs, 100, 2000);
    }

    // ---------------- Klawiatura ----------------

    private bool OnKeyboard(int message, in Win32.KBDLLHOOKSTRUCT data)
    {
        bool isDown = message is Win32.WM_KEYDOWN or Win32.WM_SYSKEYDOWN;
        bool isUp = message is Win32.WM_KEYUP or Win32.WM_SYSKEYUP;
        uint vk = data.vkCode;

        if (vk == _vk)
        {
            if (isDown)
            {
                if (!_down)
                {
                    _down = true;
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
            return false; // samego klawisza nie zjadamy - programy widzą normalny Ctrl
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
        if (_down && !Win32.IsKeyDown(_vk)) Release(allowTap: false);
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

    /// <summary>Klawisze, które można wybrać w ustawieniach: (wartość w config.json, nazwa w bieżącym języku).</summary>
    public static IReadOnlyList<(string Value, string Display)> SupportedKeys =>
    [
        ("RightCtrl", Localization.Loc.T("key.rightCtrl")),
        ("RightShift", Localization.Loc.T("key.rightShift")),
        ("Apps", Localization.Loc.T("key.apps")),
        ("ScrollLock", "Scroll Lock"),
        ("Pause", "Pause / Break"),
        ("Insert", "Insert"),
        ("F13", "F13"), ("F14", "F14"), ("F15", "F15"), ("F16", "F16"),
        ("F17", "F17"), ("F18", "F18"), ("F19", "F19"), ("F20", "F20"),
    ];

    /// <summary>Krótka nazwa klawisza do podpowiedzi i skrótów (np. „Prawy Ctrl”).</summary>
    public static string KeyDisplayName(string keyName) => ParseKey(keyName) switch
    {
        0xA3 => Localization.Loc.T("key.rightCtrl"),
        0xA1 => Localization.Loc.T("key.rightShift"),
        0x5D => Localization.Loc.T("key.menu"),
        0x91 => "Scroll Lock",
        0x13 => "Pause",
        0x2D => "Insert",
        var vk when vk is >= 0x7C and <= 0x87 => $"F{vk - 0x7C + 13}",
        var vk => ((Keys)vk).ToString(),
    };

    public static int ParseKey(string? name) => TryParseKey(name, out var vk) ? vk : 0xA3;

    /// <summary>Czy nazwa klawisza jest znana (bez cichego zastępowania prawym Ctrl) - do walidacji.</summary>
    public static bool IsKnownKey(string? name) => !string.IsNullOrWhiteSpace(name) && TryParseKey(name, out _);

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
            case "rightshift":
            case "rshift":
            case "rshiftkey":
                vk = 0xA1;
                return true;
            case "apps":
            case "menu":
            case "contextmenu":
                vk = 0x5D;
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
        }
        if (n.Length >= 3 && n[0] == 'f' && int.TryParse(n[1..], out var f) && f is >= 13 and <= 24)
        {
            vk = 0x7C + (f - 13);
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
