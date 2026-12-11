using System.Windows.Forms;
using Dismantle.Config;
using Dismantle.Core;
using Dismantle.Localization;

namespace Dismantle.UI;

/// <summary>Stan programu potrzebny do zbudowania menu w zasobniku.</summary>
internal sealed record TrayMenuState(
    bool On,
    bool Visible,
    Profile Active,
    FocusMode Mode,
    IReadOnlyList<Profile> Profiles,
    string KeyName,
    AxisLock Axis,
    bool Frozen);

/// <summary>Co robią pozycje menu.</summary>
internal sealed record TrayMenuActions(
    Action Toggle,
    Action<int> SelectProfile,
    Action<FocusMode> SetMode,
    Action<double> SetOpacity,
    Action<string> SetDimColor,
    Action ToggleAxis,
    Action TogglePin,
    Action OpenSettings,
    Action OpenTour,
    Action Quit);

/// <summary>
/// Menu w zasobniku: nagłówek ze stanem, włącz/wyłącz, profile, tryb, siła przyciemnienia,
/// blokada osi, przypięcie, ustawienia, samouczek i zakończenie. Wygląd: <see cref="ModernMenuRenderer"/>.
/// </summary>
internal static class TrayMenu
{
    public static void Populate(ContextMenuStrip menu, ModernMenuRenderer renderer, TrayMenuState s, TrayMenuActions a)
    {
        menu.SuspendLayout();
        var old = menu.Items.Cast<ToolStripItem>().ToList();
        menu.Items.Clear();
        foreach (var item in old) item.Dispose();

        float dpi = menu.DeviceDpi / 96f;
        int Px(int v) => (int)Math.Round(v * dpi);
        var key = s.KeyName;

        // Nagłówek: nazwa programu i stan
        var status = s.On ? Loc.T("tray.header.on", s.Active.Name) : Loc.T("tray.header.off");
        menu.Items.Add(new ToolStripMenuItem(status) { Tag = ModernMenuRenderer.HeaderKey, Padding = new Padding(Px(2), Px(14), Px(2), Px(14)) });
        menu.Items.Add(new ToolStripSeparator());

        var toggle = ModernMenuRenderer.Item(Loc.T(s.On ? "tray.turnOff" : "tray.turnOn"),
            new ModernMenuRenderer.ItemIcon(Glyphs.Brightness, null), (_, _) => a.Toggle());
        toggle.ShortcutKeyDisplayString = key;
        menu.Items.Add(toggle);

        var profiles = ModernMenuRenderer.Item(Loc.T("tray.profiles"), new ModernMenuRenderer.ItemIcon(Glyphs.Profiles, null));
        for (int i = 0; i < s.Profiles.Count; i++)
        {
            int index = i;
            var p = s.Profiles[i];
            var item = ModernMenuRenderer.Item(p.Name, new ModernMenuRenderer.ItemIcon(null, p.Mode), (_, _) => a.SelectProfile(index));
            item.Checked = ReferenceEquals(p, s.Active);
            if (i < 9) item.ShortcutKeyDisplayString = $"{key}+{i + 1}";
            profiles.DropDownItems.Add(item);
        }
        menu.Items.Add(profiles);

        var modes = ModernMenuRenderer.Item(Loc.T("tray.mode"), new ModernMenuRenderer.ItemIcon(null, s.Mode));
        foreach (var m in new[] { FocusMode.Spotlight, FocusMode.Ruler, FocusMode.Text, FocusMode.Element, FocusMode.ActiveWindow })
        {
            var item = ModernMenuRenderer.Item(Profile.ModeName(m), new ModernMenuRenderer.ItemIcon(null, m), (_, _) => a.SetMode(m));
            item.Checked = s.Mode == m;
            modes.DropDownItems.Add(item);
        }
        modes.DropDownItems.Add(new ToolStripSeparator());
        modes.DropDownItems.Add(new ToolStripMenuItem(Loc.T("tray.mode.next")) { ShortcutKeyDisplayString = $"{key}+M", Enabled = false });
        menu.Items.Add(modes);

        // Przyciemnienie: czarne albo białe, potem siła.
        var opacity = ModernMenuRenderer.Item(Loc.T("tray.strength"), new ModernMenuRenderer.ItemIcon(Glyphs.Eye, null));
        bool light = ColorUtil.IsLight(s.Active.DimColor);
        foreach (var (name, color, isChecked) in new[] { ("color.black", ColorUtil.Black, !light), ("color.white", ColorUtil.White, light) })
        {
            var item = new ToolStripMenuItem(Loc.T(name)) { Checked = isChecked };
            item.Click += (_, _) => a.SetDimColor(color);
            opacity.DropDownItems.Add(item);
        }
        opacity.DropDownItems.Add(new ToolStripSeparator());
        foreach (var value in new[] { 0.4, 0.55, 0.7, 0.8, 0.9 })
        {
            var item = new ToolStripMenuItem($"{value * 100:0}%") { Checked = Math.Abs(s.Active.DimOpacity - value) < 0.026 };
            item.Click += (_, _) => a.SetOpacity(value);
            opacity.DropDownItems.Add(item);
        }
        menu.Items.Add(opacity);
        menu.Items.Add(new ToolStripSeparator());

        var axis = ModernMenuRenderer.Item(Loc.T("tray.axisLock"), new ModernMenuRenderer.ItemIcon(Glyphs.Lock, null), (_, _) => a.ToggleAxis());
        axis.Checked = s.Axis != AxisLock.None;
        axis.ShortcutKeyDisplayString = $"{key}+B";
        menu.Items.Add(axis);

        var freeze = ModernMenuRenderer.Item(Loc.T("tray.pin"), new ModernMenuRenderer.ItemIcon(Glyphs.Pin, null), (_, _) => a.TogglePin());
        freeze.Checked = s.Frozen;
        freeze.Enabled = s.Visible;
        freeze.ShortcutKeyDisplayString = $"{key}+P";
        menu.Items.Add(freeze);
        menu.Items.Add(new ToolStripSeparator());

        menu.Items.Add(ModernMenuRenderer.Item(Loc.T("tray.settings"), new ModernMenuRenderer.ItemIcon(Glyphs.Settings, null), (_, _) => a.OpenSettings()));
        menu.Items.Add(ModernMenuRenderer.Item(Loc.T("tray.tour"), new ModernMenuRenderer.ItemIcon(Glyphs.Help, null), (_, _) => a.OpenTour()));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(ModernMenuRenderer.Item(Loc.T("tray.quit"), new ModernMenuRenderer.ItemIcon(Glyphs.Power, null), (_, _) => a.Quit()));

        ModernMenuRenderer.Apply(menu, renderer);
        menu.ResumeLayout();
    }
}
