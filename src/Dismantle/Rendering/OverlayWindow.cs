using System.Windows.Forms;
using Dismantle.Core;
using Dismantle.Native;

namespace Dismantle.Rendering;

/// <summary>
/// Przezroczyste okno na cały monitor: zawsze na wierzchu, nie przyjmuje kliknięć
/// (WS_EX_TRANSPARENT), nie zabiera fokusu i nie pojawia się na pasku zadań ani w Alt+Tab.
/// Zawartość rysuje DirectComposition (WS_EX_NOREDIRECTIONBITMAP).
/// </summary>
internal sealed class OverlayWindow : NativeWindow, IDisposable
{
    public OverlayWindow(MonitorInfo monitor)
    {
        Monitor = monitor;
        var cp = new CreateParams
        {
            Caption = "Dismantle overlay",
            X = (int)monitor.Bounds.Left,
            Y = (int)monitor.Bounds.Top,
            Width = (int)monitor.Bounds.Width,
            Height = (int)monitor.Bounds.Height,
            Style = Win32.WS_POPUP,
            ExStyle = Win32.WS_EX_TOPMOST | Win32.WS_EX_TRANSPARENT | Win32.WS_EX_LAYERED |
                      Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE | Win32.WS_EX_NOREDIRECTIONBITMAP,
        };
        CreateHandle(cp);
        Win32.SetLayeredWindowAttributes(Handle, 0, 255, Win32.LWA_ALPHA);
        // Przyciemnienie nie trafia do zrzutów ekranu, udostępniania ekranu ani do OCR.
        Win32.ExcludeFromCapture(Handle);
    }

    public MonitorInfo Monitor { get; }

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case Win32.WM_NCHITTEST:
                m.Result = Win32.HTTRANSPARENT;
                return;
            case Win32.WM_MOUSEACTIVATE:
                m.Result = Win32.MA_NOACTIVATE;
                return;
            case Win32.WM_DPICHANGED:
                // Okno ma zawsze pokrywać dokładnie swój monitor - nie zmieniaj rozmiaru.
                m.Result = IntPtr.Zero;
                return;
        }
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        if (Handle != IntPtr.Zero) DestroyHandle();
    }
}
