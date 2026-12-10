using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using Dismantle.Config;
using Dismantle.Native;

namespace Dismantle.UI;

/// <summary>
/// Menu w zasobniku w stylu Windows 11: zaokrąglone rogi i cień systemowy, jasne/ciemne według
/// motywu Windows, zaokrąglone podświetlenie pozycji, ikony po lewej, znacznik w kolorze akcentu.
/// </summary>
internal sealed class ModernMenuRenderer : ToolStripRenderer
{
    public const string IconKey = "dismantle.icon";      // Tag: string = znak ikony (Segoe Fluent Icons)
    public const string HeaderKey = "dismantle.header";  // Tag dla nagłówka (nazwa programu + stan)

    private readonly Font _iconFont = new(Theme.IconFontName, 10.5f, FontStyle.Regular, GraphicsUnit.Point);
    private readonly Font _arrowFont = new(Theme.IconFontName, 7.5f, FontStyle.Regular, GraphicsUnit.Point);
    private readonly Font _headerFont = new(Theme.TextFontName, 10.5f, FontStyle.Bold, GraphicsUnit.Point);
    private readonly Font _subFont = new(Theme.TextFontName, 8.5f, FontStyle.Regular, GraphicsUnit.Point);

    /// <summary>Ikona pozycji: znak z czcionki ikon albo ikona trybu.</summary>
    public sealed record ItemIcon(string? Glyph, FocusMode? Mode);

    /// <summary>
    /// Pusty obrazek-zaślepka: WinForms rysuje miejsce na ikonę tylko, gdy pozycja ma obrazek,
    /// a samą ikonę (znak z czcionki albo ikonę trybu) rysuje ten renderer.
    /// </summary>
    public static Image Placeholder { get; } = new Bitmap(16, 16);

    /// <summary>Utwórz pozycję menu z ikoną.</summary>
    public static ToolStripMenuItem Item(string text, ItemIcon? icon, EventHandler? onClick = null)
    {
        var item = new ToolStripMenuItem(text) { Tag = icon, ImageScaling = ToolStripItemImageScaling.SizeToFit };
        if (icon is not null) item.Image = Placeholder;
        if (onClick is not null) item.Click += onClick;
        return item;
    }

    /// <summary>Przygotuj menu (i podmenu) do tego wyglądu: czcionka, odstępy, zaokrąglenie przez DWM.</summary>
    public static void Apply(ToolStripDropDownMenu menu, ModernMenuRenderer renderer)
    {
        menu.Renderer = renderer;
        menu.Font = new Font(Theme.TextFontName, 9.25f, FontStyle.Regular, GraphicsUnit.Point);
        menu.Padding = new Padding(4, 4, 4, 4);
        menu.ShowImageMargin = true;
        menu.DropShadowEnabled = false; // cień daje DWM razem z zaokrągleniem
        menu.HandleCreated -= OnHandleCreated;
        menu.HandleCreated += OnHandleCreated;
        if (menu.IsHandleCreated) Round(menu.Handle);

        foreach (ToolStripItem item in menu.Items)
        {
            if (item is ToolStripMenuItem mi)
            {
                if (mi.Tag is not HeaderKey) mi.Padding = new Padding(2, 5, 2, 5);
                if (mi.HasDropDownItems && mi.DropDown is ToolStripDropDownMenu sub) Apply(sub, renderer);
            }
        }
    }

    private static void OnHandleCreated(object? sender, EventArgs e)
    {
        if (sender is Control c) Round(c.Handle);
    }

    private static void Round(IntPtr hwnd)
    {
        int pref = Win32.DWMWCP_ROUND;
        Win32.DwmSetWindowAttribute(hwnd, Win32.DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int));
    }

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        using var bg = new SolidBrush(Theme.Background);
        e.Graphics.FillRectangle(bg, e.AffectedBounds);
    }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        // Ramkę i cień rysuje system (zaokrąglone okno DWM).
    }

    protected override void OnRenderImageMargin(ToolStripRenderEventArgs e)
    {
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (e.Item.Tag is HeaderKey) return;
        if (!e.Item.Selected || !e.Item.Enabled) return;
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new RectangleF(2, 1, e.Item.Width - 4, e.Item.Height - 2);
        using var path = ModeIcons.RoundedRect(r, 4);
        using var brush = new SolidBrush(Theme.Hover);
        g.FillPath(brush, path);
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        if (e.Item.Tag is HeaderKey)
        {
            DrawHeader(e);
            return;
        }
        e.TextColor = e.Item.Enabled ? (e.Text == e.Item.Text ? Theme.Text : Theme.TextSecondary) : Theme.TextDisabled;
        base.OnRenderItemText(e);
    }

    private void DrawHeader(ToolStripItemTextRenderEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var item = e.Item;
        float h = item.Height;
        var iconRect = new RectangleF(12, (h - 22) / 2, 22, 22);
        // Mała ikona programu: ciemny kwadrat z jasnym pasem
        using (var path = ModeIcons.RoundedRect(iconRect, 5))
        using (var bg = new SolidBrush(Color.FromArgb(255, 22, 26, 34)))
            g.FillPath(bg, path);
        using (var band = ModeIcons.RoundedRect(new RectangleF(iconRect.X + 4, iconRect.Y + 8, 14, 6), 2))
        using (var bright = new SolidBrush(Color.FromArgb(255, 255, 214, 102)))
            g.FillPath(bright, band);

        float tx = iconRect.Right + 10;
        TextRenderer.DrawText(g, "Dismantle", _headerFont, new Point((int)tx, (int)(h * 0.16)), Theme.Text, TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, item.Text, _subFont, new Point((int)tx, (int)(h * 0.55)), Theme.TextSecondary, TextFormatFlags.NoPadding);
    }

    protected override void OnRenderItemImage(ToolStripItemImageRenderEventArgs e) => DrawIcon(e);

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        // Zaznaczenie: ptaszek w kolorze akcentu (zamiast ikony pozycji).
        var r = e.ImageRectangle;
        TextRenderer.DrawText(e.Graphics, "", _iconFont, Rectangle.Round(r), Theme.Accent,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }

    private void DrawIcon(ToolStripItemImageRenderEventArgs e)
    {
        if (e.Item is not ToolStripMenuItem { Checked: false } || e.Item.Tag is not ItemIcon icon) return;
        var r = e.ImageRectangle;
        var color = e.Item.Enabled ? Theme.Text : Theme.TextDisabled;
        if (icon.Mode is { } mode)
        {
            var box = new RectangleF(r.X + 1, r.Y + 1, r.Width - 2, r.Height - 2);
            ModeIcons.Draw(e.Graphics, mode, box, color);
        }
        else if (icon.Glyph is not null)
        {
            TextRenderer.DrawText(e.Graphics, icon.Glyph, _iconFont, r, color,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        float y = e.Item.Height / 2f;
        using var pen = new Pen(Theme.Separator, 1);
        e.Graphics.DrawLine(pen, 4, y, e.Item.Width - 4, y);
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        var r = e.ArrowRectangle;
        TextRenderer.DrawText(e.Graphics, "", _arrowFont, r,
            e.Item?.Enabled == false ? Theme.TextDisabled : Theme.TextSecondary,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }
}
