using System.Windows;
using Dismantle.Localization;
using Dismantle.UI.Controls;

namespace Dismantle.UI;

/// <summary>Jeden skrót do pokazania: nazwa, opis i klawisze (np. ["Prawy Ctrl", "@wheel"]).</summary>
internal sealed record ShortcutRow(string Title, string? Description, string[] Keys);

/// <summary>Wszystkie skróty w jednym miejscu: strona "Klawiatura i mysz" i samouczek biorą je stąd.</summary>
internal static class Shortcuts
{
    public static ShortcutRow Toggle(string key) => Row("toggle", [key]);
    public static ShortcutRow Peek(string key) => Row("peek", [key, "~" + Loc.T("key.hold")]);
    public static ShortcutRow Profile(string key) => Row("profile", [key, "1…9"]);
    public static ShortcutRow Mode(string key) => Row("mode", [key, "M"]);
    public static ShortcutRow Next(string key) => Row("next", [key, "↓", "/", "↑"]);
    public static ShortcutRow Axis(string key) => Row("axis", [key, "B"]);
    public static ShortcutRow Pin(string key) => Row("pin", [key, "P"]);
    public static ShortcutRow Wheel(string key) => Row("wheel", [key, "@wheel"]);
    public static ShortcutRow ShiftWheel(string key) => Row("shiftWheel", [key, "Shift", "@wheel"]);
    public static ShortcutRow Drag(string key) => Row("drag", [key, "@drag"]);

    /// <summary>Karta z nazwą skrótu, opisem i narysowanymi klawiszami.</summary>
    public static SettingsCard Card(ShortcutRow row) => new()
    {
        Header = row.Title,
        Description = row.Description,
        Action = KeyVisual.Combo(row.Keys),
        Margin = new Thickness(0, 0, 0, 4),
        MinHeight = 56,
        CompactWidth = 560,
    };

    private static ShortcutRow Row(string name, string[] keys) => new(Loc.T($"shortcut.{name}"), Loc.T($"shortcut.{name}.desc"), keys);
}
