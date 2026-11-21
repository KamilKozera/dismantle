using Dimmer.Native;

namespace Dimmer.Input;

/// <summary>Akcja wywołana kombinacją z klawiszem dimmera.</summary>
public enum DimmerAction
{
    Toggle,
    NextMode,
    ToggleAxisLock,
    ToggleFreeze,
    Profile, // + numer profilu (0..8)
}

/// <summary>
/// Obsługa "klawisza dimmera" (domyślnie prawy Ctrl):
/// <list type="bullet">
/// <item>krótkie naciśnięcie (samo) — włącz/wyłącz,</item>
/// <item>przytrzymanie (samo) — chwilowe odwrócenie stanu (zerknięcie / przyciemnienie na chwilę),</item>
/// <item>+1…9 — profil, +M — tryb, +B — blokada osi, +P — przypięcie,</item>
/// <item>+kółko myszy — rozmiar (z Shift — szerokość / przyciemnienie).</item>
/// </list>
/// Pozostałe kombinacje (np. prawy Ctrl+C) działają normalnie.
/// Wszystkie zdarzenia są wywoływane w wątku UI, już po powrocie z haka.
/// </summary>
internal sealed class DimmerKeyHandler : IDisposable
{
    private const int VK_SHIFT = 0x10;

    private readonly SynchronizationContext _ui;
    private readonly KeyboardHook _keyboard;
    private readonly MouseHook _mouse;
    private readonly System.Windows.Forms.Timer _holdTimer;
    private readonly System.Windows.Forms.Timer _releaseWatch;
    private readonly HashSet<uint> _swallowedKeys = new();

    private int _vk;
    private bool _down;
    private bool _comboUsed;
    private bool _holdActive;

    public DimmerKeyHandler(SynchronizationContext ui, string keyName, int holdDelayMs)
    {
        _ui = ui;
        _vk = ParseKey(keyName);
        _holdTimer = new System.Windows.Forms.Timer { Interval = holdDelayMs };
        _holdTimer.Tick += (_, _) => OnHoldTimer();
        _releaseWatch = new System.Windows.Forms.Timer { Interval = 150 };
        _releaseWatch.Tick += (_, _) => CheckStuckKey();
        _mouse = new MouseHook(OnMouse);
        _keyboard = new KeyboardHook(OnKeyboard);
    }

    /// <summary>Akcja z klawiatury (Toggle, NextMode, ...). Drugi parametr: numer profilu dla Profile.</summary>
    public event Action<DimmerAction, int>? Action;

    /// <summary>Przytrzymanie zaczęło się (true) albo skończyło (false).</summary>
    public event Action<bool>? HoldChanged;

    /// <summary>Kółko myszy z klawiszem dimmera: (liczba "ząbków", czy wciśnięty Shift).</summary>
    public event Action<double, bool>? Wheel;

    /// <summary>Czy kółko ma zmieniać rozmiar (tylko gdy przyciemnienie jest widoczne).</summary>
    public Func<bool> CanUseWheel { get; set; } = () => true;

    public void Configure(string keyName, int holdDelayMs)
    {
        _vk = ParseKey(keyName);
        _holdTimer.Interval = Math.Clamp(holdDelayMs, 100, 2000);
    }

    public static string KeyDisplayName(string keyName) => ParseKey(keyName) switch
    {
        0xA3 => "Prawy Ctrl",
        0xA1 => "Prawy Shift",
        0x5D => "Menu",
        0x91 => "Scroll Lock",
        0x13 => "Pause",
        0x2D => "Insert",
        var vk when vk is >= 0x7C and <= 0x87 => $"F{vk - 0x7C + 13}",
        var vk => ((Keys)vk).ToString(),
    };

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
                // Autopowtarzanie klawisza — ignoruj.
            }
            else if (isUp && _down)
            {
                Release(allowTap: true);
            }
            return false; // samego klawisza nie zjadamy — programy widzą normalny Ctrl
        }

        if (isUp && _swallowedKeys.Remove(vk)) return true;
        if (!_down || !isDown) return false;

        var action = MapCombo(vk, out int profile);
        _comboUsed = true;
        _holdTimer.Stop();
        if (action is null) return false; // zwykły skrót (np. Ctrl+C) — przepuść

        EndHold();
        _swallowedKeys.Add(vk);
        _ui.Post(_ => Action?.Invoke(action.Value, profile), null);
        return true;
    }

    private static DimmerAction? MapCombo(uint vk, out int profile)
    {
        profile = -1;
        if (vk is >= 0x31 and <= 0x39) { profile = (int)vk - 0x31; return DimmerAction.Profile; }   // 1..9
        if (vk is >= 0x61 and <= 0x69) { profile = (int)vk - 0x61; return DimmerAction.Profile; }   // NumPad 1..9
        return vk switch
        {
            0x4D => DimmerAction.NextMode,       // M
            0x42 => DimmerAction.ToggleAxisLock, // B
            0x50 => DimmerAction.ToggleFreeze,   // P
            _ => null,
        };
    }

    private void Release(bool allowTap)
    {
        _down = false;
        _holdTimer.Stop();
        _releaseWatch.Stop();
        _mouse.Uninstall();

        if (_holdActive)
        {
            EndHold();
        }
        else if (allowTap && !_comboUsed)
        {
            _ui.Post(_ => Action?.Invoke(DimmerAction.Toggle, -1), null);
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
        if (!_down) return false;

        switch (message)
        {
            case Win32.WM_MOUSEWHEEL:
            case Win32.WM_MOUSEHWHEEL:
            {
                _comboUsed = true;
                _holdTimer.Stop();
                EndHold();
                if (!CanUseWheel()) return false;

                double notches = (short)(data.mouseData >> 16) / 120.0;
                bool shift = message == Win32.WM_MOUSEHWHEEL || Win32.IsKeyDown(VK_SHIFT);
                _ui.Post(_ => Wheel?.Invoke(notches, shift), null);
                return true;
            }
            case Win32.WM_LBUTTONDOWN:
            case Win32.WM_RBUTTONDOWN:
            case Win32.WM_MBUTTONDOWN:
            case Win32.WM_XBUTTONDOWN:
                // Ctrl+klik itp. — to nie jest "samo naciśnięcie" klawisza dimmera.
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

    public static int ParseKey(string? name)
    {
        var n = (name ?? string.Empty).Trim().Replace(" ", "").Replace("_", "").Replace("-", "").ToLowerInvariant();
        switch (n)
        {
            case "":
            case "rightctrl":
            case "rctrl":
            case "rightcontrol":
            case "rcontrol":
            case "rcontrolkey":
                return 0xA3;
            case "rightshift":
            case "rshift":
            case "rshiftkey":
                return 0xA1;
            case "apps":
            case "menu":
            case "contextmenu":
                return 0x5D;
            case "scrolllock":
            case "scroll":
                return 0x91;
            case "pause":
            case "break":
                return 0x13;
            case "insert":
            case "ins":
                return 0x2D;
        }
        if (n.Length >= 3 && n[0] == 'f' && int.TryParse(n[1..], out var f) && f is >= 13 and <= 24)
            return 0x7C + (f - 13);
        if (Enum.TryParse<Keys>(name, ignoreCase: true, out var key) && (int)key is > 0 and < 256)
            return (int)key;
        return 0xA3;
    }

    public void Dispose()
    {
        _keyboard.Dispose();
        _mouse.Dispose();
        _holdTimer.Dispose();
        _releaseWatch.Dispose();
    }
}
