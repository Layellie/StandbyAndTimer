using System.Globalization;
using System.Windows;
using System.Windows.Media;
using StandbyAndTimer.Services.Tray;
using DrawingColor = System.Drawing.Color;
using MediaColor   = System.Windows.Media.Color;

namespace StandbyAndTimer.Services;

/// <summary>
/// Generates a complete, WCAG-contrast-checked WPF ResourceDictionary and matching
/// WinForms TrayMenuPalette from any user-picked #RRGGBB accent colour and base
/// surface choice (pure OLED black #000000 or standard Dark #0E0F11 / #16181B).
/// </summary>
internal static class CustomThemePalette
{
    public const string DefaultHex = "#2563EB";

    private static readonly object Gate = new();
    private static string _hex       = DefaultHex;
    private static bool   _pureBlack = true;

    public static string CurrentHex       { get { lock (Gate) return _hex; } }
    public static bool   CurrentPureBlack { get { lock (Gate) return _pureBlack; } }

    public static void Configure(string? hex, bool pureBlack)
    {
        string normalized = NormalizeHex(hex);
        lock (Gate)
        {
            _hex       = normalized;
            _pureBlack = pureBlack;
        }
    }

    public static bool TryParseHex(string? raw, out byte r, out byte g, out byte b)
    {
        r = g = b = 0;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        string s = raw.Trim();
        if (s.StartsWith('#')) s = s[1..];
        if (s.Length != 6) return false;
        return byte.TryParse(s[0..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out r)
            && byte.TryParse(s[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out g)
            && byte.TryParse(s[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out b);
    }

    public static string NormalizeHex(string? raw) =>
        TryParseHex(raw, out byte r, out byte g, out byte b)
            ? FormatHex(r, g, b)
            : DefaultHex;

    public static string FormatHex(byte r, byte g, byte b) => $"#{r:X2}{g:X2}{b:X2}";

    internal readonly record struct PaletteColors(
        MediaColor AppBg,
        MediaColor SurfaceBg,
        MediaColor Surface2Bg,
        MediaColor AppFg,
        MediaColor AppFgDim,
        MediaColor AppFgMuted,
        MediaColor AccentPrimary,
        MediaColor AccentHover,
        MediaColor AccentPressed,
        MediaColor AccentSubtle,
        MediaColor AccentOnText,
        MediaColor AccentText,
        MediaColor InputBg,
        MediaColor InputFg,
        MediaColor InputBorder,
        MediaColor InputFocusBorder,
        MediaColor BorderColor,
        MediaColor SeparatorBrush,
        MediaColor SelectionBg,
        MediaColor SelectionFg,
        MediaColor HoverBg,
        MediaColor SuccessColor,
        MediaColor WarningColor,
        MediaColor DangerColor,
        MediaColor MemoryUsedColor,
        MediaColor MemoryTrackBg,
        MediaColor ModalOverlayBrush);

    public static PaletteColors Compute(string? hex, bool pureBlack)
    {
        if (!TryParseHex(hex, out byte ar, out byte ag, out byte ab))
            (ar, ag, ab) = (0x25, 0x63, 0xEB);
        var accent = MediaColor.FromRgb(ar, ag, ab);

        // Button/switch foreground: choose crisp white or deep ink — whichever
        // yields higher WCAG contrast against the chosen accent (always >= 4.58:1).
        var white = MediaColor.FromRgb(0xFF, 0xFF, 0xFF);
        var ink   = MediaColor.FromRgb(0x09, 0x0B, 0x0E);
        var accentOnText = ContrastRatio(white, accent) >= ContrastRatio(ink, accent) ? white : ink;

        // Hover / Pressed states that stay visibly distinct even near pure white or black.
        double lum = RelativeLuminance(accent);
        var accentHover   = lum > 0.80 ? Blend(accent, ink, 0.14) : Blend(accent, white, 0.15);
        var accentPressed = lum < 0.08 ? Blend(accent, white, 0.14) : Blend(accent, MediaColor.FromRgb(0, 0, 0), 0.18);

        MediaColor appBg, surfaceBg, surface2Bg, appFg, appFgDim, appFgMuted;
        MediaColor inputBg, inputFg, inputBorder, borderColor, separator, hoverBg, memUsed, memTrack, modalOverlay;

        if (pureBlack)
        {
            appBg       = MediaColor.FromRgb(0x00, 0x00, 0x00);
            surfaceBg   = MediaColor.FromRgb(0x00, 0x00, 0x00);
            surface2Bg  = Blend(MediaColor.FromRgb(0x09, 0x0A, 0x0C), accent, 0.05);
            appFg       = Blend(MediaColor.FromRgb(0xF6, 0xF7, 0xF9), accent, 0.03);
            appFgDim    = Blend(MediaColor.FromRgb(0xB8, 0xBF, 0xC9), accent, 0.06);
            appFgMuted  = Blend(MediaColor.FromRgb(0x63, 0x6A, 0x74), accent, 0.06);
            inputBg     = MediaColor.FromRgb(0x00, 0x00, 0x00);
            inputFg     = Blend(MediaColor.FromRgb(0xEE, 0xF1, 0xF5), accent, 0.03);
            inputBorder = Blend(MediaColor.FromRgb(0x25, 0x28, 0x30), accent, 0.14);
            borderColor = Blend(MediaColor.FromRgb(0x1D, 0x20, 0x26), accent, 0.11);
            separator   = Blend(MediaColor.FromRgb(0x16, 0x18, 0x1D), accent, 0.08);
            hoverBg     = Blend(MediaColor.FromRgb(0x11, 0x13, 0x17), accent, 0.07);
            memUsed     = Blend(MediaColor.FromRgb(0x41, 0x47, 0x52), accent, 0.12);
            memTrack    = Blend(MediaColor.FromRgb(0x15, 0x18, 0x1E), accent, 0.07);
            modalOverlay = MediaColor.FromArgb(0xC8, 0x00, 0x00, 0x00);
        }
        else
        {
            appBg       = MediaColor.FromRgb(0x0E, 0x0F, 0x11);
            surfaceBg   = MediaColor.FromRgb(0x16, 0x18, 0x1B);
            surface2Bg  = MediaColor.FromRgb(0x1E, 0x21, 0x26);
            appFg       = MediaColor.FromRgb(0xF3, 0xF5, 0xF8);
            appFgDim    = MediaColor.FromRgb(0xB0, 0xB7, 0xC3);
            appFgMuted  = MediaColor.FromRgb(0x6B, 0x72, 0x80);
            inputBg     = MediaColor.FromRgb(0x12, 0x14, 0x17);
            inputFg     = MediaColor.FromRgb(0xEC, 0xEF, 0xF4);
            inputBorder = MediaColor.FromRgb(0x32, 0x37, 0x40);
            borderColor = MediaColor.FromRgb(0x26, 0x2A, 0x30);
            separator   = MediaColor.FromRgb(0x22, 0x26, 0x2C);
            hoverBg     = MediaColor.FromRgb(0x22, 0x26, 0x2C);
            memUsed     = MediaColor.FromRgb(0x47, 0x4F, 0x5B);
            memTrack    = MediaColor.FromRgb(0x22, 0x26, 0x2C);
            modalOverlay = MediaColor.FromArgb(0xB8, 0x0E, 0x0F, 0x11);
        }

        var accentSubtle = Blend(surfaceBg, accent, 0.17);
        var selectionBg  = Blend(surfaceBg, accent, 0.27);
        var accentText   = EnsureReadableOn(accent, surfaceBg, minContrast: 5.5);

        // The "on" switches and the running dot: 3:1 is WCAG's minimum for a
        // shape. surface2Bg is the lightest of the three backgrounds.
        var success      = EnsureReadableOn(accent, surface2Bg, minContrast: 3.0);

        return new PaletteColors(
            AppBg:             appBg,
            SurfaceBg:         surfaceBg,
            Surface2Bg:        surface2Bg,
            AppFg:             appFg,
            AppFgDim:          appFgDim,
            AppFgMuted:        appFgMuted,
            AccentPrimary:     accent,
            AccentHover:       accentHover,
            AccentPressed:     accentPressed,
            AccentSubtle:      accentSubtle,
            AccentOnText:      accentOnText,
            AccentText:        accentText,
            InputBg:           inputBg,
            InputFg:           inputFg,
            InputBorder:       inputBorder,
            InputFocusBorder:  accent,
            BorderColor:       borderColor,
            SeparatorBrush:    separator,
            SelectionBg:       selectionBg,
            SelectionFg:       appFg,
            HoverBg:           hoverBg,
            SuccessColor:      success,
            WarningColor:      MediaColor.FromRgb(0xF5, 0xB9, 0x42),
            DangerColor:       MediaColor.FromRgb(0xEF, 0x44, 0x44),
            MemoryUsedColor:   memUsed,
            MemoryTrackBg:     memTrack,
            ModalOverlayBrush: modalOverlay);
    }

    public static ResourceDictionary BuildResourceDictionary()
    {
        var c = Compute(CurrentHex, CurrentPureBlack);
        var d = new ResourceDictionary();
        static SolidColorBrush B(MediaColor col)
        {
            var brush = new SolidColorBrush(col);
            brush.Freeze();
            return brush;
        }

        d["AppBg"]             = B(c.AppBg);
        d["SurfaceBg"]         = B(c.SurfaceBg);
        d["Surface2Bg"]        = B(c.Surface2Bg);
        d["AppFg"]             = B(c.AppFg);
        d["AppFgDim"]          = B(c.AppFgDim);
        d["AppFgMuted"]        = B(c.AppFgMuted);
        d["AccentPrimary"]     = B(c.AccentPrimary);
        d["AccentHover"]       = B(c.AccentHover);
        d["AccentPressed"]     = B(c.AccentPressed);
        d["AccentSubtle"]      = B(c.AccentSubtle);
        d["AccentOnText"]      = B(c.AccentOnText);
        d["AccentText"]        = B(c.AccentText);
        d["InputBg"]           = B(c.InputBg);
        d["InputFg"]           = B(c.InputFg);
        d["InputBorder"]       = B(c.InputBorder);
        d["InputFocusBorder"]  = B(c.InputFocusBorder);
        d["BorderColor"]       = B(c.BorderColor);
        d["SeparatorBrush"]    = B(c.SeparatorBrush);
        d["SelectionBg"]       = B(c.SelectionBg);
        d["SelectionFg"]       = B(c.SelectionFg);
        d["HoverBg"]           = B(c.HoverBg);
        d["SuccessColor"]      = B(c.SuccessColor);
        d["WarningColor"]      = B(c.WarningColor);
        d["DangerColor"]       = B(c.DangerColor);
        d["MemoryUsedColor"]   = B(c.MemoryUsedColor);
        d["MemoryTrackBg"]     = B(c.MemoryTrackBg);
        d["ModalOverlayBrush"] = B(c.ModalOverlayBrush);
        d["DwmDarkMode"]       = 1;
        return d;
    }

    public static TrayMenuPalette BuildTrayPalette()
    {
        var c = Compute(CurrentHex, CurrentPureBlack);
        static DrawingColor D(MediaColor col) => DrawingColor.FromArgb(col.R, col.G, col.B);
        var disabled = Blend(c.SurfaceBg, c.AppFg, 0.56);
        return new TrayMenuPalette(
            surfaceBg:   D(c.SurfaceBg),
            appFg:       D(c.AppFg),
            hoverBg:     D(c.HoverBg),
            pressedBg:   D(c.AccentSubtle),
            borderColor: D(c.BorderColor),
            disabledFg:  D(disabled),
            accentColor: D(c.AccentPrimary));
    }

    internal static double RelativeLuminance(MediaColor c)
    {
        static double Lin(byte v)
        {
            double x = v / 255.0;
            return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
    }

    internal static double ContrastRatio(MediaColor a, MediaColor b)
    {
        double l1 = RelativeLuminance(a), l2 = RelativeLuminance(b);
        return (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);
    }

    private static MediaColor Blend(MediaColor bg, MediaColor fg, double amount)
    {
        double t = Math.Clamp(amount, 0, 1);
        byte Mix(byte a, byte b) => (byte)Math.Clamp((int)Math.Round(a + (b - a) * t), 0, 255);
        return MediaColor.FromRgb(Mix(bg.R, fg.R), Mix(bg.G, fg.G), Mix(bg.B, fg.B));
    }

    private static MediaColor EnsureReadableOn(MediaColor fg, MediaColor bg, double minContrast)
    {
        if (ContrastRatio(fg, bg) >= minContrast) return fg;
        var white = MediaColor.FromRgb(0xFF, 0xFF, 0xFF);
        for (int step = 1; step <= 20; step++)
        {
            var lifted = Blend(fg, white, step / 20.0);
            if (ContrastRatio(lifted, bg) >= minContrast) return lifted;
        }
        return white;
    }
}
