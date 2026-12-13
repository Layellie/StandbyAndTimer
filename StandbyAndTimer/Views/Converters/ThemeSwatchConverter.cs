using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using StandbyAndTimer.Core.Models;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Point = System.Windows.Point;

namespace StandbyAndTimer.Views.Converters;

/// <summary>
/// Returns frozen preview brushes for each Theme item in Settings → Appearance:
/// parameter "bg" returns the theme's surface colour (or a dark/light split for
/// System) and "accent" returns the theme's signature accent colour.
/// </summary>
[ValueConversion(typeof(Theme), typeof(Brush))]
public sealed class ThemeSwatchConverter : IValueConverter
{
    private static readonly Brush SystemSplitBg = CreateSystemSplitBrush();

    private static readonly Dictionary<Theme, (Brush Bg, Brush Accent)> Swatches = new()
    {
        [Theme.Dark]     = (Frozen(0x16, 0x18, 0x1B), Frozen(0xB8, 0xF0, 0x3A)),
        [Theme.Black]    = (Frozen(0x0E, 0x0F, 0x11), Frozen(0xB8, 0xF0, 0x3A)),
        [Theme.Oled]     = (Frozen(0x00, 0x00, 0x00), Frozen(0x22, 0xD3, 0x99)),
        [Theme.OledLime] = (Frozen(0x00, 0x00, 0x00), Frozen(0xB8, 0xF0, 0x3A)),
        [Theme.OledRed]  = (Frozen(0x00, 0x00, 0x00), Frozen(0xE0, 0x24, 0x24)),
        [Theme.OledBlue]    = (Frozen(0x00, 0x00, 0x00), Frozen(0x25, 0x63, 0xEB)),
        [Theme.OledScarlet] = (Frozen(0x00, 0x00, 0x00), Frozen(0xFF, 0x3B, 0x3B)),
        [Theme.OledOrange]  = (Frozen(0x00, 0x00, 0x00), Frozen(0xFF, 0x7A, 0x1A)),
        [Theme.OledCyan]    = (Frozen(0x00, 0x00, 0x00), Frozen(0x00, 0xD4, 0xFF)),
        [Theme.Midnight] = (Frozen(0x11, 0x18, 0x27), Frozen(0x38, 0xBD, 0xF8)),
        [Theme.Crimson]  = (Frozen(0x18, 0x12, 0x15), Frozen(0xFF, 0x5C, 0x77)),
        [Theme.Amethyst] = (Frozen(0x16, 0x13, 0x22), Frozen(0xB1, 0x97, 0xFC)),
        [Theme.Amber]    = (Frozen(0x18, 0x16, 0x13), Frozen(0xF5, 0xB0, 0x38)),
        [Theme.Nord]     = (Frozen(0x2E, 0x34, 0x40), Frozen(0x88, 0xC0, 0xD0)),
        [Theme.Light]    = (Frozen(0xE9, 0xEC, 0xEF), Frozen(0x7A, 0xB3, 0x20)),
        [Theme.White]    = (Frozen(0xF5, 0xF6, 0xF8), Frozen(0x7A, 0xB3, 0x20)),
        [Theme.System]   = (SystemSplitBg,            Frozen(0x8E, 0x96, 0xA2)),
    };

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not Theme t) return Brushes.Transparent;

        if (t == Theme.Custom)
        {
            var c = StandbyAndTimer.Services.CustomThemePalette.Compute(
                StandbyAndTimer.Services.CustomThemePalette.CurrentHex,
                StandbyAndTimer.Services.CustomThemePalette.CurrentPureBlack);
            var col = string.Equals(parameter as string, "accent", StringComparison.OrdinalIgnoreCase)
                ? c.AccentPrimary
                : c.SurfaceBg;
            return Frozen(col.R, col.G, col.B);
        }

        if (!Swatches.TryGetValue(t, out var pair))
            return Brushes.Transparent;

        return string.Equals(parameter as string, "accent", StringComparison.OrdinalIgnoreCase)
            ? pair.Accent
            : pair.Bg;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private static LinearGradientBrush CreateSystemSplitBrush()
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint   = new Point(1, 1),
        };
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x16, 0x18, 0x1B), 0.0));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0x16, 0x18, 0x1B), 0.49));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0xF5, 0xF6, 0xF8), 0.51));
        brush.GradientStops.Add(new GradientStop(Color.FromRgb(0xF5, 0xF6, 0xF8), 1.0));
        brush.Freeze();
        return brush;
    }
}
