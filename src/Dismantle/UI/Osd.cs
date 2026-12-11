using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using Dismantle.Config;
using Dismantle.Core;
using Dismantle.Native;

namespace Dismantle.UI;

/// <summary>
/// Krótka podpowiedź na dole ekranu (np. „Linijka” + „Profil 2”), w stylu systemowych podpowiedzi
/// Windows 11 (jak przy zmianie głośności): zaokrąglona, w kolorach motywu, z ikoną trybu.
/// Nie zabiera fokusu, nie przyjmuje kliknięć i nie trafia do zrzutów ekranu.
/// </summary>
internal sealed class Osd : Form
{
    private const int EnterMs = 140;
    private const int HoldMs = 1300;
    private const int ExitMs = 220;

    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 15 };
    private readonly Stopwatch _clock = new();
    private double _clockOffsetMs; // o ile animacja jest już dalej niż wskazuje _clock (podpowiedź odświeżona w trakcie)
    private string _title = string.Empty;
    private string? _subtitle;
    private FocusMode? _mode;
    private string? _glyph;
    private Point _target;
    private float _scale = 1;

    public Osd()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        Opacity = 0;
        DoubleBuffered = true;
        AutoScaleMode = AutoScaleMode.None;
        _timer.Tick += (_, _) => Animate();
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

    /// <summary>Pokaż podpowiedź. <paramref name="mode"/> albo <paramref name="glyph"/> wybiera ikonę.</summary>
    public void ShowMessage(string title, string? subtitle = null, FocusMode? mode = null, string? glyph = null)
    {
        Win32.GetCursorPos(out var cursor);
        var monitors = Monitors.GetAll();
        if (monitors.Count == 0) return;
        var mon = Monitors.FromPoint(monitors, cursor.X, cursor.Y);

        // Podpowiedź już widać (np. kolejne kliknięcia kółka albo przeciąganie przy zmianie rozmiaru): tylko nowa
        // treść i dłuższe trwanie. Bez ponownego wjazdu i rozjaśniania od zera, bo przy szybkich zmianach miga.
        bool shown = Visible && _timer.Enabled && Opacity > 0;
        Prepare(title, subtitle, mode, glyph, (float)mon.Scale, minWidth: shown ? Width : 0); // bez skoków, gdy liczba ma mniej cyfr

        var work = mon.WorkArea;
        _target = new Point((int)(work.CenterX - Width / 2.0), (int)(work.Bottom - Height - 28 * _scale));

        if (shown)
        {
            // Wejście trwa dalej (albo już się skończyło); z wygaszania wraca od razu do pełnej widoczności.
            _clockOffsetMs = Math.Min(_clockOffsetMs + _clock.Elapsed.TotalMilliseconds, EnterMs);
        }
        else
        {
            _clockOffsetMs = 0;
            Location = new Point(_target.X, _target.Y + (int)(8 * _scale));
            Show();
        }
        Win32.SetWindowPos(Handle, Win32.HWND_TOPMOST, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
        Invalidate();
        _clock.Restart();
        _timer.Start();
        Animate();
    }

    /// <summary>Ustaw treść i policz rozmiar (bez pokazywania) - używane też przez `dismantle ui snapshot`.</summary>
    internal void Prepare(string title, string? subtitle, FocusMode? mode, string? glyph, float scale, int minWidth = 0)
    {
        _title = title;
        _subtitle = string.IsNullOrWhiteSpace(subtitle) ? null : subtitle;
        _mode = mode;
        _glyph = glyph;
        _scale = scale;
        BackColor = Theme.IsDark ? Color.FromArgb(255, 43, 43, 43) : Color.FromArgb(255, 249, 249, 249);

        using var g = CreateGraphics();
        using var titleFont = TitleFont();
        using var subFont = SubtitleFont();
        var t = TextRenderer.MeasureText(g, _title, titleFont, Size.Empty, TextFormatFlags.NoPadding);
        var s = _subtitle is null ? Size.Empty : TextRenderer.MeasureText(g, _subtitle, subFont, Size.Empty, TextFormatFlags.NoPadding);
        bool hasIcon = _mode is not null || _glyph is not null;
        int pad = (int)(16 * _scale), gap = (int)(12 * _scale), icon = hasIcon ? (int)(22 * _scale) : 0;
        int textW = Math.Max(t.Width, s.Width);
        int textH = t.Height + (_subtitle is null ? 0 : (int)(2 * _scale) + s.Height);
        Width = Math.Max(minWidth, pad + icon + (hasIcon ? gap : 0) + textW + pad + (int)(4 * _scale));
        Height = Math.Max(textH, icon) + (int)(2 * 13 * _scale);
    }

    // Rozmiary w pikselach monitora (DIP × skala), niezależnie od DPI, z jakim powstało okno.
    private Font TitleFont() => new(Theme.TextFontName, 14.5f * _scale, FontStyle.Bold, GraphicsUnit.Pixel);
    private Font SubtitleFont() => new(Theme.TextFontName, 12f * _scale, FontStyle.Regular, GraphicsUnit.Pixel);

    private void Animate()
    {
        double t = _clockOffsetMs + _clock.Elapsed.TotalMilliseconds;
        if (t < EnterMs)
        {
            double p = 1 - Math.Pow(1 - t / EnterMs, 3);
            Opacity = 0.98 * p;
            Location = new Point(_target.X, _target.Y + (int)((1 - p) * 8 * _scale));
        }
        else if (t < EnterMs + HoldMs)
        {
            if (Opacity < 0.98) Opacity = 0.98;
            if (Location != _target) Location = _target;
        }
        else if (t < EnterMs + HoldMs + ExitMs)
        {
            double p = (t - EnterMs - HoldMs) / ExitMs;
            Opacity = 0.98 * (1 - p * p);
        }
        else
        {
            _timer.Stop();
            Opacity = 0;
            Hide();
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int pad = (int)(16 * _scale), gap = (int)(12 * _scale);
        bool hasIcon = _mode is not null || _glyph is not null;
        int icon = hasIcon ? (int)(22 * _scale) : 0;
        float x = pad;

        if (hasIcon)
        {
            var iconRect = new RectangleF(x, (Height - icon) / 2f, icon, icon);
            if (_mode is { } mode) ModeIcons.Draw(g, mode, iconRect, Theme.Accent);
            else
            {
                using var iconFont = new Font(Theme.IconFontName, 18f * _scale, FontStyle.Regular, GraphicsUnit.Pixel);
                TextRenderer.DrawText(g, _glyph, iconFont, Rectangle.Round(iconRect), Theme.Accent,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
            x += icon + gap;
        }

        using var titleFont = TitleFont();
        using var subFont = SubtitleFont();
        var t = TextRenderer.MeasureText(g, _title, titleFont, Size.Empty, TextFormatFlags.NoPadding);
        var s = _subtitle is null ? Size.Empty : TextRenderer.MeasureText(g, _subtitle, subFont, Size.Empty, TextFormatFlags.NoPadding);
        int textH = t.Height + (_subtitle is null ? 0 : (int)(2 * _scale) + s.Height);
        int y = (Height - textH) / 2;
        TextRenderer.DrawText(g, _title, titleFont, new Point((int)x, y), Theme.Text, TextFormatFlags.NoPadding);
        if (_subtitle is not null)
            TextRenderer.DrawText(g, _subtitle, subFont, new Point((int)x, y + t.Height + (int)(2 * _scale)), Theme.TextSecondary, TextFormatFlags.NoPadding);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _timer.Dispose();
        base.Dispose(disposing);
    }
}
