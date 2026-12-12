using System.Windows;
using System.Windows.Media;

namespace InterpolatIt.App;

/// <summary>A colour scheme: the window's own colours and the accent the Fluent controls use.</summary>
public sealed record Theme(string Key, bool Light, Color Background, Color Surface, Color Text, Color Muted,
    Color Accent, Color AccentText, Color Warning)
{
    /// <summary>The name in the current language.</summary>
    public string Label => Loc.T("theme." + Key);

    public override string ToString() => Label;
}

/// <summary>
/// The colour schemes on offer and switching between them. Windows reference the colours as dynamic resources
/// (AppBackground, AppSurface, AppText, AppMuted, AppAccent, AppAccentText, AppWarning), so a switch applies at
/// once; the accent also goes to the keys the Fluent theme draws check boxes, sliders and focus with.
/// </summary>
public static class Themes
{
    private static Color Rgb(uint value) => Color.FromRgb((byte)(value >> 16), (byte)(value >> 8), (byte)value);

    public static IReadOnlyList<Theme> All { get; } =
    [
        new("green", false, Rgb(0x14191A), Rgb(0x1E2727), Rgb(0xE7EFE9), Rgb(0xA5B6AD), Rgb(0x94DF52), Rgb(0x142006), Rgb(0xE8C46A)),
        new("blue", false, Rgb(0x111821), Rgb(0x1A2431), Rgb(0xE6EEF7), Rgb(0x9FB1C6), Rgb(0x5AB0FF), Rgb(0x04172B), Rgb(0xE8C46A)),
        new("teal", false, Rgb(0x111A1A), Rgb(0x192827), Rgb(0xE4F2F0), Rgb(0x9DBAB5), Rgb(0x3FD6C0), Rgb(0x032521), Rgb(0xE8C46A)),
        new("violet", false, Rgb(0x16141E), Rgb(0x221E2D), Rgb(0xEDE8F7), Rgb(0xB0A7C4), Rgb(0xB592FF), Rgb(0x1D0E3D), Rgb(0xE8C46A)),
        new("rose", false, Rgb(0x1A1418), Rgb(0x281E25), Rgb(0xF5E9EF), Rgb(0xC4A7B5), Rgb(0xFF85BA), Rgb(0x380720), Rgb(0xE8C46A)),
        new("crimson", false, Rgb(0x1A1314), Rgb(0x291C1E), Rgb(0xF4E8E9), Rgb(0xC3A6A9), Rgb(0xFF6B78), Rgb(0x330609), Rgb(0xF0C866)),
        new("amber", false, Rgb(0x1A1712), Rgb(0x28221A), Rgb(0xF3EDE2), Rgb(0xC0B39D), Rgb(0xFFB547), Rgb(0x2E1B00), Rgb(0xFF8A65)),
        new("graphite", false, Rgb(0x151515), Rgb(0x222222), Rgb(0xEDEDED), Rgb(0xA9A9A9), Rgb(0xDADADA), Rgb(0x141414), Rgb(0xE8C46A)),
        new("light", true, Rgb(0xF4F6F4), Rgb(0xE6EBE7), Rgb(0x18201B), Rgb(0x56645B), Rgb(0x3E8E1E), Rgb(0xFFFFFF), Rgb(0x9A6A00)),
    ];

    public static Theme Default => All[0];

    public static Theme Find(string? key) => All.FirstOrDefault(theme => theme.Key == key) ?? Default;

    public static Theme Current { get; private set; } = Default;

    public static void Apply(Theme theme)
    {
        var app = Application.Current;
        var r = app.Resources;
        Color hover = Mix(theme.Accent, theme.Light ? Colors.Black : Colors.White, 0.15);
        Color pressed = Mix(theme.Accent, theme.Light ? Colors.White : Colors.Black, 0.15);

        r["AppBackground"] = Brush(theme.Background);
        r["AppSurface"] = Brush(theme.Surface);
        r["AppText"] = Brush(theme.Text);
        r["AppMuted"] = Brush(theme.Muted);
        r["AppAccent"] = Brush(theme.Accent);
        r["AppAccentText"] = Brush(theme.AccentText);
        r["AppWarning"] = Brush(theme.Warning);

        r["SystemAccentColor"] = theme.Accent;
        r["SystemAccentColorBrush"] = Brush(theme.Accent);
        foreach (string key in new[] { "AccentFillColorDefaultBrush", "AccentFillColorSecondaryBrush", "AccentFillColorTertiaryBrush",
                     "CheckBoxCheckBackgroundFillChecked", "CheckBoxCheckBackgroundStrokeChecked", "SliderTrackValueFill",
                     "SliderTrackValueFillPointerOver", "SliderTrackValueFillPressed", "SliderThumbBackground" })
            r[key] = Brush(theme.Accent);
        r["CheckBoxCheckBackgroundFillCheckedPointerOver"] = Brush(hover);
        r["CheckBoxCheckBackgroundStrokeCheckedPointerOver"] = Brush(hover);
        r["SliderThumbBackgroundPointerOver"] = Brush(hover);
        r["CheckBoxCheckBackgroundFillCheckedPressed"] = Brush(pressed);
        r["SliderThumbBackgroundPressed"] = Brush(pressed);
        r["CheckBoxCheckGlyphForegroundChecked"] = Brush(theme.AccentText);
        r["CheckBoxCheckGlyphForegroundCheckedPointerOver"] = Brush(theme.AccentText);
        r["CheckBoxCheckGlyphForegroundCheckedPressed"] = Brush(theme.AccentText);

        // The Fluent control templates take the accent once, when they are built. Setting the theme mode (again)
        // reloads them, so check boxes and sliders change colour at once too, not only after a restart.
#pragma warning disable WPF0001     // ThemeMode is still marked experimental
        var mode = theme.Light ? ThemeMode.Light : ThemeMode.Dark;
        if (app.ThemeMode == mode && theme != Current) app.ThemeMode = theme.Light ? ThemeMode.Dark : ThemeMode.Light;
        app.ThemeMode = mode;
#pragma warning restore WPF0001
        Current = theme;
    }

    private static SolidColorBrush Brush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Color Mix(Color a, Color b, double share) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * share), (byte)(a.G + (b.G - a.G) * share), (byte)(a.B + (b.B - a.B) * share));
}
