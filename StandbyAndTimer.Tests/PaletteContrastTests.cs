using System.Windows;
using System.Windows.Media;
using StandbyAndTimer.Services;
using StandbyAndTimer.Services.Maintenance;

namespace StandbyAndTimer.Tests;

// SuccessColor fills the "on" switches and the running dot. WCAG asks 3:1
// for such shapes and 4.5:1 for the On / Off word inside the switch.
public sealed class PaletteContrastTests
{
    private static void AssertSwitchesAreVisible(Func<string, Color> colour)
    {
        Color on = colour("SuccessColor");
        foreach (string bg in new[] { "AppBg", "SurfaceBg", "Surface2Bg" })
        {
            double shape = CustomThemePalette.ContrastRatio(on, colour(bg));
            Assert.True(shape >= 3.0, $"SuccessColor on {bg}: {shape:F2}");
        }
        double word = CustomThemePalette.ContrastRatio(colour("AccentOnText"), on);
        Assert.True(word >= 4.5, $"AccentOnText on SuccessColor: {word:F2}");
    }

    // Error texts and the armed "reset" button: 4.5:1 is WCAG's minimum for text.
    private static void AssertErrorsAreReadable(Func<string, Color> colour)
    {
        foreach (string bg in new[] { "AppBg", "SurfaceBg" })
        {
            double text = CustomThemePalette.ContrastRatio(colour("DangerColor"), colour(bg));
            Assert.True(text >= 4.5, $"DangerColor on {bg}: {text:F2}");
        }
    }

    [Theory]
    [InlineData("Dark")]
    [InlineData("Black")]
    [InlineData("Light")]
    [InlineData("White")]
    [InlineData("Midnight")]
    [InlineData("Crimson")]
    [InlineData("Amethyst")]
    [InlineData("Amber")]
    [InlineData("Nord")]
    [InlineData("Oled")]
    [InlineData("OledLime")]
    [InlineData("OledRed")]
    [InlineData("OledBlue")]
    [InlineData("OledScarlet")]
    [InlineData("OledOrange")]
    [InlineData("OledCyan")]
    public Task Switches_and_errors_stand_out_in_every_theme(string palette) => StaTask.Run(() =>
    {
        var d = (ResourceDictionary)Application.LoadComponent(
            new Uri($"/StandbyAndTimer;component/Views/Styles/Palette.{palette}.xaml", UriKind.Relative));
        AssertSwitchesAreVisible(key => ((SolidColorBrush)d[key]).Color);
        AssertErrorsAreReadable(key => ((SolidColorBrush)d[key]).Color);
        return true;
    });

    [Theory]
    [InlineData("#000000")]
    [InlineData("#000080")]
    [InlineData("#400000")]
    [InlineData("#0000FF")]
    [InlineData("#2563EB")]
    [InlineData("#808080")]
    [InlineData("#FF0000")]
    [InlineData("#FFFF00")]
    [InlineData("#FFFFFF")]
    public void Switches_and_errors_stand_out_with_any_custom_accent(string hex)
    {
        foreach (bool pureBlack in new[] { true, false })
        {
            var p = CustomThemePalette.Compute(hex, pureBlack);
            Color Colour(string key) => key switch
            {
                "SuccessColor" => p.SuccessColor,
                "DangerColor"  => p.DangerColor,
                "AccentOnText" => p.AccentOnText,
                "AppBg"        => p.AppBg,
                "SurfaceBg"    => p.SurfaceBg,
                _              => p.Surface2Bg,
            };
            AssertSwitchesAreVisible(Colour);
            AssertErrorsAreReadable(Colour);
        }
    }

    // An accent that is already visible stays exactly what the user picked.
    [Fact]
    public void A_visible_custom_accent_is_not_changed() =>
        Assert.Equal(Color.FromRgb(0xFF, 0x7A, 0x1A), CustomThemePalette.Compute("#FF7A1A", pureBlack: true).SuccessColor);
}
