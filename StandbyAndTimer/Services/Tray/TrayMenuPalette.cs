using System.Drawing;
using StandbyAndTimer.Core.Models;

namespace StandbyAndTimer.Services.Tray;

// Color tokens used by the WinForms tray menu, one instance per theme. Kept
// in sync (by eye) with the WPF Palette.*.xaml files —
// they're separate because WinForms can't resolve DynamicResource lookups,
// so we duplicate the literal values. If you change one palette, change the
// matching one here.
internal sealed class TrayMenuPalette
{
    internal static readonly TrayMenuPalette Dark = new(
        surfaceBg:   Color.FromArgb(0x16, 0x18, 0x1B), // SurfaceBg
        appFg:       Color.FromArgb(0xF3, 0xF5, 0xF8), // AppFg
        hoverBg:     Color.FromArgb(0x1F, 0x22, 0x26), // HoverBg
        pressedBg:   Color.FromArgb(0x1F, 0x2E, 0x0A), // AccentSubtle
        borderColor: Color.FromArgb(0x24, 0x27, 0x2C), // BorderColor
        disabledFg:  Color.FromArgb(0x8E, 0x95, 0x9F), // 5.9:1 on SurfaceBg
        accentColor: Color.FromArgb(0xB8, 0xF0, 0x3A)); // AccentPrimary

    internal static readonly TrayMenuPalette Light = new(
        surfaceBg:   Color.FromArgb(0xF5, 0xF6, 0xF8), // SurfaceBg
        appFg:       Color.FromArgb(0x16, 0x18, 0x1C), // AppFg
        hoverBg:     Color.FromArgb(0xE6, 0xE9, 0xED), // HoverBg
        pressedBg:   Color.FromArgb(0xE1, 0xF3, 0xD8), // AccentSubtle
        borderColor: Color.FromArgb(0xD5, 0xDA, 0xE0), // BorderColor
        disabledFg:  Color.FromArgb(0x68, 0x70, 0x7A), // 4.6:1 on SurfaceBg
        accentColor: Color.FromArgb(0x7A, 0xB3, 0x20));

    // Palette.Black.xaml / Palette.White.xaml: one surface colour everywhere.
    internal static readonly TrayMenuPalette Black = new(
        surfaceBg:   Color.FromArgb(0x0E, 0x0F, 0x11), // SurfaceBg
        appFg:       Color.FromArgb(0xF3, 0xF5, 0xF8), // AppFg
        hoverBg:     Color.FromArgb(0x1A, 0x1C, 0x20), // HoverBg
        pressedBg:   Color.FromArgb(0x1F, 0x2E, 0x0A), // AccentSubtle
        borderColor: Color.FromArgb(0x30, 0x34, 0x3A), // BorderColor
        disabledFg:  Color.FromArgb(0x8E, 0x95, 0x9F),
        accentColor: Color.FromArgb(0xB8, 0xF0, 0x3A));

    internal static readonly TrayMenuPalette White = new(
        surfaceBg:   Color.FromArgb(0xF5, 0xF6, 0xF8), // SurfaceBg
        appFg:       Color.FromArgb(0x16, 0x18, 0x1C), // AppFg
        hoverBg:     Color.FromArgb(0xE8, 0xEB, 0xEF), // HoverBg
        pressedBg:   Color.FromArgb(0xE1, 0xF3, 0xD8), // AccentSubtle
        borderColor: Color.FromArgb(0xC9, 0xCE, 0xD6), // BorderColor
        disabledFg:  Color.FromArgb(0x68, 0x70, 0x7A),
        accentColor: Color.FromArgb(0x7A, 0xB3, 0x20));

    internal static readonly TrayMenuPalette Midnight = new(
        surfaceBg:   Color.FromArgb(0x11, 0x18, 0x27), // SurfaceBg
        appFg:       Color.FromArgb(0xF1, 0xF5, 0xF9), // AppFg
        hoverBg:     Color.FromArgb(0x1B, 0x27, 0x3B), // HoverBg
        pressedBg:   Color.FromArgb(0x10, 0x28, 0x3D), // AccentSubtle
        borderColor: Color.FromArgb(0x1E, 0x2B, 0x40), // BorderColor
        disabledFg:  Color.FromArgb(0x88, 0x99, 0xB2),
        accentColor: Color.FromArgb(0x38, 0xBD, 0xF8));

    internal static readonly TrayMenuPalette Crimson = new(
        surfaceBg:   Color.FromArgb(0x18, 0x12, 0x15), // SurfaceBg
        appFg:       Color.FromArgb(0xF7, 0xF1, 0xF3), // AppFg
        hoverBg:     Color.FromArgb(0x26, 0x1C, 0x21), // HoverBg
        pressedBg:   Color.FromArgb(0x36, 0x13, 0x1C), // AccentSubtle
        borderColor: Color.FromArgb(0x2E, 0x22, 0x27), // BorderColor
        disabledFg:  Color.FromArgb(0x9E, 0x8F, 0x94),
        accentColor: Color.FromArgb(0xFF, 0x5C, 0x77));

    internal static readonly TrayMenuPalette Amethyst = new(
        surfaceBg:   Color.FromArgb(0x16, 0x13, 0x22), // SurfaceBg
        appFg:       Color.FromArgb(0xF4, 0xF2, 0xFA), // AppFg
        hoverBg:     Color.FromArgb(0x23, 0x1E, 0x34), // HoverBg
        pressedBg:   Color.FromArgb(0x26, 0x1C, 0x42), // AccentSubtle
        borderColor: Color.FromArgb(0x29, 0x23, 0x3C), // BorderColor
        disabledFg:  Color.FromArgb(0x98, 0x92, 0xAE),
        accentColor: Color.FromArgb(0xB1, 0x97, 0xFC));

    internal static readonly TrayMenuPalette Amber = new(
        surfaceBg:   Color.FromArgb(0x18, 0x16, 0x13), // SurfaceBg
        appFg:       Color.FromArgb(0xF6, 0xF3, 0xEE), // AppFg
        hoverBg:     Color.FromArgb(0x25, 0x22, 0x1D), // HoverBg
        pressedBg:   Color.FromArgb(0x33, 0x25, 0x0C), // AccentSubtle
        borderColor: Color.FromArgb(0x2D, 0x28, 0x22), // BorderColor
        disabledFg:  Color.FromArgb(0x9C, 0x95, 0x89),
        accentColor: Color.FromArgb(0xF5, 0xB0, 0x38));

    internal static readonly TrayMenuPalette Nord = new(
        surfaceBg:   Color.FromArgb(0x2E, 0x34, 0x40), // SurfaceBg
        appFg:       Color.FromArgb(0xEC, 0xEF, 0xF4), // AppFg
        hoverBg:     Color.FromArgb(0x37, 0x40, 0x51), // HoverBg
        pressedBg:   Color.FromArgb(0x26, 0x3B, 0x47), // AccentSubtle
        borderColor: Color.FromArgb(0x3E, 0x47, 0x59), // BorderColor
        disabledFg:  Color.FromArgb(0x9B, 0xA6, 0xB8),
        accentColor: Color.FromArgb(0x88, 0xC0, 0xD0));

    internal static readonly TrayMenuPalette Oled = new(
        surfaceBg:   Color.FromArgb(0x00, 0x00, 0x00), // SurfaceBg
        appFg:       Color.FromArgb(0xF4, 0xF7, 0xF6), // AppFg
        hoverBg:     Color.FromArgb(0x10, 0x15, 0x13), // HoverBg
        pressedBg:   Color.FromArgb(0x08, 0x26, 0x1C), // AccentSubtle
        borderColor: Color.FromArgb(0x1F, 0x26, 0x23), // BorderColor
        disabledFg:  Color.FromArgb(0x88, 0x94, 0x8F),
        accentColor: Color.FromArgb(0x22, 0xD3, 0x99));

    internal static readonly TrayMenuPalette OledLime = new(
        surfaceBg:   Color.FromArgb(0x00, 0x00, 0x00), // SurfaceBg
        appFg:       Color.FromArgb(0xF5, 0xF7, 0xF5), // AppFg
        hoverBg:     Color.FromArgb(0x12, 0x15, 0x10), // HoverBg
        pressedBg:   Color.FromArgb(0x17, 0x24, 0x07), // AccentSubtle
        borderColor: Color.FromArgb(0x22, 0x26, 0x1F), // BorderColor
        disabledFg:  Color.FromArgb(0x8B, 0x94, 0x89),
        accentColor: Color.FromArgb(0xB8, 0xF0, 0x3A));

    internal static readonly TrayMenuPalette OledRed = new(
        surfaceBg:   Color.FromArgb(0x00, 0x00, 0x00), // SurfaceBg
        appFg:       Color.FromArgb(0xF8, 0xF5, 0xF5), // AppFg
        hoverBg:     Color.FromArgb(0x16, 0x0F, 0x0F), // HoverBg
        pressedBg:   Color.FromArgb(0x2A, 0x08, 0x08), // AccentSubtle
        borderColor: Color.FromArgb(0x26, 0x1A, 0x1A), // BorderColor
        disabledFg:  Color.FromArgb(0x96, 0x89, 0x89),
        accentColor: Color.FromArgb(0xE0, 0x24, 0x24));

    internal static readonly TrayMenuPalette OledBlue = new(
        surfaceBg:   Color.FromArgb(0x00, 0x00, 0x00), // SurfaceBg
        appFg:       Color.FromArgb(0xF4, 0xF7, 0xFC), // AppFg
        hoverBg:     Color.FromArgb(0x0E, 0x14, 0x22), // HoverBg
        pressedBg:   Color.FromArgb(0x0A, 0x1B, 0x3D), // AccentSubtle
        borderColor: Color.FromArgb(0x18, 0x22, 0x36), // BorderColor
        disabledFg:  Color.FromArgb(0x88, 0x97, 0xB0),
        accentColor: Color.FromArgb(0x25, 0x63, 0xEB));

    internal static readonly TrayMenuPalette OledScarlet = new(
        surfaceBg:   Color.FromArgb(0x00, 0x00, 0x00), // SurfaceBg
        appFg:       Color.FromArgb(0xFA, 0xF5, 0xF5), // AppFg
        hoverBg:     Color.FromArgb(0x1A, 0x10, 0x10), // HoverBg
        pressedBg:   Color.FromArgb(0x2E, 0x09, 0x09), // AccentSubtle
        borderColor: Color.FromArgb(0x2B, 0x1B, 0x1B), // BorderColor
        disabledFg:  Color.FromArgb(0x9C, 0x8D, 0x8D),
        accentColor: Color.FromArgb(0xFF, 0x3B, 0x3B));

    internal static readonly TrayMenuPalette OledOrange = new(
        surfaceBg:   Color.FromArgb(0x00, 0x00, 0x00), // SurfaceBg
        appFg:       Color.FromArgb(0xFA, 0xF7, 0xF2), // AppFg
        hoverBg:     Color.FromArgb(0x1A, 0x13, 0x0C), // HoverBg
        pressedBg:   Color.FromArgb(0x2B, 0x13, 0x04), // AccentSubtle
        borderColor: Color.FromArgb(0x2B, 0x1F, 0x14), // BorderColor
        disabledFg:  Color.FromArgb(0x9C, 0x92, 0x87),
        accentColor: Color.FromArgb(0xFF, 0x7A, 0x1A));

    internal static readonly TrayMenuPalette OledCyan = new(
        surfaceBg:   Color.FromArgb(0x00, 0x00, 0x00), // SurfaceBg
        appFg:       Color.FromArgb(0xF2, 0xFA, 0xFC), // AppFg
        hoverBg:     Color.FromArgb(0x0B, 0x16, 0x1A), // HoverBg
        pressedBg:   Color.FromArgb(0x04, 0x26, 0x30), // AccentSubtle
        borderColor: Color.FromArgb(0x14, 0x27, 0x2E), // BorderColor
        disabledFg:  Color.FromArgb(0x86, 0x9C, 0xA3),
        accentColor: Color.FromArgb(0x00, 0xD4, 0xFF));

    /// <summary>Palette for an effective theme; System (unresolved) falls back to Dark.</summary>
    internal static TrayMenuPalette For(Theme theme) => theme switch
    {
        Theme.Light    => Light,
        Theme.Black    => Black,
        Theme.White    => White,
        Theme.Midnight => Midnight,
        Theme.Crimson  => Crimson,
        Theme.Amethyst => Amethyst,
        Theme.Amber    => Amber,
        Theme.Nord     => Nord,
        Theme.Oled     => Oled,
        Theme.OledLime => OledLime,
        Theme.OledRed  => OledRed,
        Theme.OledBlue    => OledBlue,
        Theme.OledScarlet => OledScarlet,
        Theme.OledOrange  => OledOrange,
        Theme.OledCyan    => OledCyan,
        Theme.Custom      => CustomThemePalette.BuildTrayPalette(),
        _                 => Dark,
    };

    internal Color SurfaceBg   { get; }
    internal Color AppFg       { get; }
    internal Color HoverBg     { get; }
    internal Color PressedBg   { get; }
    internal Color BorderColor { get; }
    internal Color DisabledFg  { get; }
    internal Color AccentColor { get; }

    internal TrayMenuPalette(Color surfaceBg, Color appFg, Color hoverBg,
                            Color pressedBg, Color borderColor, Color disabledFg,
                            Color accentColor)
    {
        SurfaceBg   = surfaceBg;
        AppFg       = appFg;
        HoverBg     = hoverBg;
        PressedBg   = pressedBg;
        BorderColor = borderColor;
        DisabledFg  = disabledFg;
        AccentColor = accentColor;
    }
}
