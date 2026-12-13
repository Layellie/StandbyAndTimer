using System.Drawing;
using StandbyAndTimer.Core.Models;
using StandbyAndTimer.Services.Tray;

namespace StandbyAndTimer.Tests;

public sealed class TrayMenuPaletteTests
{
    [Theory]
    [InlineData(Theme.Dark,     0x16181B)]
    [InlineData(Theme.Black,    0x0E0F11)]   // Dark's page colour, not its card colour
    [InlineData(Theme.Light,    0xF5F6F8)]
    [InlineData(Theme.White,    0xF5F6F8)]
    [InlineData(Theme.Midnight, 0x111827)]
    [InlineData(Theme.Crimson,  0x181215)]
    [InlineData(Theme.Amethyst, 0x161322)]
    [InlineData(Theme.Amber,    0x181613)]
    [InlineData(Theme.Nord,     0x2E3440)]
    [InlineData(Theme.Oled,     0x000000)]
    [InlineData(Theme.OledLime, 0x000000)]
    [InlineData(Theme.OledRed,  0x000000)]
    [InlineData(Theme.OledBlue,    0x000000)]
    [InlineData(Theme.OledScarlet, 0x000000)]
    [InlineData(Theme.OledOrange,  0x000000)]
    [InlineData(Theme.OledCyan,    0x000000)]
    public void Each_theme_gets_its_own_menu_surface(Theme theme, int rgb)
    {
        Color bg = TrayMenuPalette.For(theme).SurfaceBg;

        Assert.Equal(rgb, bg.ToArgb() & 0xFFFFFF);
    }

    [Fact]
    public void Unresolved_system_theme_falls_back_to_dark() =>
        Assert.Same(TrayMenuPalette.Dark, TrayMenuPalette.For(Theme.System));

    [Fact]
    public void Every_concrete_theme_has_a_distinct_palette_instance()
    {
        foreach (Theme t in Enum.GetValues<Theme>())
        {
            if (t is Theme.Dark or Theme.System) continue;
            Assert.NotSame(TrayMenuPalette.Dark, TrayMenuPalette.For(t));
        }
    }
}
