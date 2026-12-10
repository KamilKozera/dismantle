using System.Runtime.InteropServices;
using Dismantle.Diagnostics;
using Dismantle.Native;

namespace Dismantle.Input;

/// <summary>Globalny hak klawiatury (WH_KEYBOARD_LL). Musi działać w wątku z pętlą komunikatów.</summary>
internal sealed class KeyboardHook : IDisposable
{
    /// <summary>Zwraca true, jeśli zdarzenie ma zostać "zjedzone" (nie trafi do innych programów).</summary>
    public delegate bool Handler(int message, in Win32.KBDLLHOOKSTRUCT data);

    private readonly Win32.HookProc _proc; // referencja, żeby GC nie zebrał delegata
    private readonly Handler _handler;
    private IntPtr _hook;

    public KeyboardHook(Handler handler)
    {
        _handler = handler;
        _proc = Callback;
    }

    public bool Installed => _hook != IntPtr.Zero;

    /// <summary>Ostatni kod błędu Windows, gdy instalacja się nie udała.</summary>
    public int LastError { get; private set; }

    /// <summary>
    /// Załóż hak. Może się chwilowo nie udać (np. gdy aktywny jest bezpieczny pulpit UAC albo ekran blokady) -
    /// wtedy zwraca false, a wywołujący spróbuje ponownie później. Nigdy nie rzuca wyjątku.
    /// </summary>
    public bool TryInstall()
    {
        if (_hook != IntPtr.Zero) return true;
        _hook = Win32.SetWindowsHookEx(Win32.WH_KEYBOARD_LL, _proc, Win32.GetModuleHandle(null), 0);
        LastError = _hook == IntPtr.Zero ? Marshal.GetLastWin32Error() : 0;
        return _hook != IntPtr.Zero;
    }

    private IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode == Win32.HC_ACTION)
        {
            var data = Marshal.PtrToStructure<Win32.KBDLLHOOKSTRUCT>(lParam);
            try
            {
                if (_handler((int)wParam, data)) return 1;
            }
            catch (Exception ex)
            {
                // Wyjątek w haku nie może zablokować klawiatury: zapisz go, a w trybie ścisłym
                // wywróć program dopiero po wyjściu z haka (na wątku UI).
                Diag.Unexpected(ex, LogCat.Input, "handling a keyboard event in the low-level hook",
                    new { message = $"0x{(int)wParam:X4}", vk = $"0x{data.vkCode:X2}", flags = $"0x{data.flags:X}" }, canThrow: false);
            }
        }
        return Win32.CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        if (_hook != IntPtr.Zero)
        {
            Win32.UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }
    }
}

/// <summary>Globalny hak myszy (WH_MOUSE_LL). Instalowany tylko na czas trzymania klawisza Dismantle.</summary>
internal sealed class MouseHook : IDisposable
{
    public delegate bool Handler(int message, in Win32.MSLLHOOKSTRUCT data);

    private readonly Win32.HookProc _proc;
    private readonly Handler _handler;
    private IntPtr _hook;

    public MouseHook(Handler handler)
    {
        _handler = handler;
        _proc = Callback;
    }

    public bool Installed => _hook != IntPtr.Zero;

    public void Install()
    {
        if (_hook != IntPtr.Zero) return;
        _hook = Win32.SetWindowsHookEx(Win32.WH_MOUSE_LL, _proc, Win32.GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero)
        {
            int error = Marshal.GetLastWin32Error();
            Log.Warn(LogCat.Input, $"Mouse hook could not be installed ({HResults.Win32(error)}); wheel and drag shortcuts are inactive",
                new { win32Error = error }, code: ErrorCodes.MouseHookFailed.Id);
        }
    }

    public void Uninstall()
    {
        if (_hook == IntPtr.Zero) return;
        Win32.UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
    }

    private IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode == Win32.HC_ACTION)
        {
            var data = Marshal.PtrToStructure<Win32.MSLLHOOKSTRUCT>(lParam);
            try
            {
                if (_handler((int)wParam, data)) return 1;
            }
            catch (Exception ex)
            {
                Diag.Unexpected(ex, LogCat.Input, "handling a mouse event in the low-level hook",
                    new { message = $"0x{(int)wParam:X4}", x = data.pt.X, y = data.pt.Y }, canThrow: false);
            }
        }
        return Win32.CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    public void Dispose() => Uninstall();
}
