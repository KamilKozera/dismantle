using System.Drawing;
using System.Windows.Forms;
using Dismantle.Core;
using Dismantle.Native;

namespace Dismantle.UI;

/// <summary>
/// Mała podpowiedź na dole ekranu (np. "Tryb: Linijka"), która sama znika.
/// Nie zabiera fokusu i nie przyjmuje kliknięć.
/// </summary>
internal sealed class Osd : Form
{
    private readonly System.Windows.Forms.Timer _hideTimer = new() { Interval = 1300 };
    private readonly System.Windows.Forms.Timer _fadeTimer = new() { Interval = 16 };
    private string _text = string.Empty;

    public Osd()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        BackColor = Color.FromArgb(28, 30, 36);
        ForeColor = Color.White;
        Font = new Font("Segoe UI", 13f, FontStyle.Regular, GraphicsUnit.Point);
        Opacity = 0;
        DoubleBuffered = true;
        AutoScaleMode = AutoScaleMode.Dpi;

        _hideTimer.Tick += (_, _) =>
        {
            _hideTimer.Stop();
            _fadeTimer.Start();
        };
        _fadeTimer.Tick += (_, _) =>
        {
            Opacity = Math.Max(0, Opacity - 0.08);
            if (Opacity <= 0)
            {
                _fadeTimer.Stop();
                Hide();
            }
        };
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE | Win32.WS_EX_TOPMOST | Win32.WS_EX_TRANSPARENT;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int pref = Win32.DWMWCP_ROUND;
        Win32.DwmSetWindowAttribute(Handle, Win32.DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int));
        Win32.ExcludeFromCapture(Handle);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Win32.WM_MOUSEACTIVATE)
        {
            m.Result = Win32.MA_NOACTIVATE;
            return;
        }
        base.WndProc(ref m);
    }

    public void ShowMessage(string text)
    {
        _text = text;
        _fadeTimer.Stop();
        _hideTimer.Stop();

        // Monitor z kursorem
        Win32.GetCursorPos(out var cursor);
        var monitors = Monitors.GetAll();
        if (monitors.Count == 0) return;
        var mon = Monitors.FromPoint(monitors, cursor.X, cursor.Y);
        double s = mon.Scale;

        using (var g = CreateGraphics())
        {
            var size = TextRenderer.MeasureText(g, _text, Font);
            int padX = (int)(22 * s), padY = (int)(12 * s);
            Width = size.Width + 2 * padX;
            Height = size.Height + 2 * padY;
        }

        var work = mon.WorkArea;
        Left = (int)(work.CenterX - Width / 2.0);
        Top = (int)(work.Bottom - Height - 56 * s);

        if (!Visible) Show();
        Win32.SetWindowPos(Handle, Win32.HWND_TOPMOST, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
        Opacity = 0.94;
        Invalidate();
        _hideTimer.Start();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        TextRenderer.DrawText(e.Graphics, _text, Font, ClientRectangle, ForeColor,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _hideTimer.Dispose();
            _fadeTimer.Dispose();
        }
        base.Dispose(disposing);
    }
}
