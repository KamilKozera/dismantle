using Dismantle.Config;

namespace Dismantle.Core;

/// <summary>
/// Krótka informacja zwrotna do pokazania na ekranie (podpowiedź na dole ekranu):
/// tytuł, opcjonalny podtytuł i ikona — ikona trybu albo znak z czcionki Segoe Fluent Icons.
/// </summary>
public readonly record struct Feedback(string Title, string? Subtitle = null, FocusMode? Mode = null, string? Glyph = null);

/// <summary>Znaki ikon z czcionki Segoe Fluent Icons / Segoe MDL2 Assets używane w podpowiedziach i menu.</summary>
public static class Glyphs
{
    public const string Brightness = "";
    public const string Settings = "";
    public const string Pin = "";
    public const string Unpin = "";
    public const string Lock = "";
    public const string Unlock = "";
    public const string Refresh = "";
    public const string Warning = "";
    public const string Info = "";
    public const string Help = "";
    public const string Power = "";
    public const string Resize = "";
    public const string Keyboard = "";
    public const string Mouse = "";
    public const string Home = "";
    public const string Profiles = "";
    public const string Globe = "";
    public const string Eye = "";
    public const string Hide = "";
    public const string Add = "";
    public const string Copy = "";
    public const string Delete = "";
    public const string Up = "";
    public const string Down = "";
    public const string Undo = "";
    public const string Folder = "";
    public const string Document = "";
    public const string Accept = "";
    public const string Play = "";
    public const string Text = "";
    public const string Shield = "";
    public const string Lightbulb = "";
}
