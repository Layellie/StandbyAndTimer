using Microsoft.Win32;
using StandbyAndTimer.Core.Models;
using StandbyAndTimer.Services;
using StandbyAndTimer.Services.Tray;

namespace StandbyAndTimer.Tests;

public sealed class CustomThemeTests : IDisposable
{
    private const string ParentPath = @"SOFTWARE\StandbyAndTimer.Tests";
    private readonly string _keyPath = $@"{ParentPath}\{Guid.NewGuid():N}";
    private readonly SettingsService _service;

    public CustomThemeTests() => _service = new SettingsService(_keyPath);

    public void Dispose()
    {
        CustomThemePalette.Configure(CustomThemePalette.DefaultHex, pureBlack: true);
        Registry.CurrentUser.DeleteSubKeyTree(_keyPath, throwOnMissingSubKey: false);
        using (var parent = Registry.CurrentUser.OpenSubKey(ParentPath))
            if (parent is { SubKeyCount: 0, ValueCount: 0 })
                Registry.CurrentUser.DeleteSubKey(ParentPath, throwOnMissingSubKey: false);
    }

    [Theory]
    [InlineData("#ff7a1a", "#FF7A1A")]
    [InlineData("2563eb",  "#2563EB")]
    [InlineData(" #00D4FF ", "#00D4FF")]
    [InlineData("not-a-hex", "#2563EB")]
    [InlineData("",          "#2563EB")]
    [InlineData(null,        "#2563EB")]
    public void NormalizeHex_parses_valid_codes_and_falls_back_cleanly(string? input, string expected) =>
        Assert.Equal(expected, CustomThemePalette.NormalizeHex(input));

    [Theory]
    [InlineData("#000000", true)]
    [InlineData("#101840", true)]
    [InlineData("#2563EB", true)]
    [InlineData("#FF3B3B", true)]
    [InlineData("#FF7A1A", true)]
    [InlineData("#FACC15", true)]
    [InlineData("#FFFFFF", true)]
    [InlineData("#101840", false)]
    [InlineData("#22D399", false)]
    [InlineData("#EC4899", false)]
    public void Computed_palette_always_meets_wcag_contrast_targets(string hex, bool pureBlack)
    {
        var p = CustomThemePalette.Compute(hex, pureBlack);

        double onAccentContrast = CustomThemePalette.ContrastRatio(p.AccentOnText, p.AccentPrimary);
        double textOnBgContrast = CustomThemePalette.ContrastRatio(p.AccentText, p.SurfaceBg);

        Assert.True(onAccentContrast >= 4.5, $"AccentOnText contrast {onAccentContrast:F2} < 4.5 for {hex}");
        Assert.True(textOnBgContrast >= 5.5, $"AccentText contrast {textOnBgContrast:F2} < 5.5 for {hex}");
        Assert.Equal(pureBlack ? 0x00 : 0x16, p.SurfaceBg.R);
    }

    [Fact]
    public void TrayMenuPalette_for_custom_tracks_live_custom_accent_and_surface()
    {
        CustomThemePalette.Configure("#FF7A1A", pureBlack: true);
        var oled = TrayMenuPalette.For(Theme.Custom);
        Assert.Equal(0x000000, oled.SurfaceBg.ToArgb() & 0xFFFFFF);
        Assert.Equal(0xFF7A1A, oled.AccentColor.ToArgb() & 0xFFFFFF);

        CustomThemePalette.Configure("#22D399", pureBlack: false);
        var dark = TrayMenuPalette.For(Theme.Custom);
        Assert.Equal(0x16181B, dark.SurfaceBg.ToArgb() & 0xFFFFFF);
        Assert.Equal(0x22D399, dark.AccentColor.ToArgb() & 0xFFFFFF);
    }

    [Fact]
    public void SettingsService_round_trips_custom_theme_and_omits_defaults()
    {
        _service.Save(new AppSettings
        {
            Theme                = Theme.Custom,
            CustomAccentHex      = "#EC4899",
            CustomThemePureBlack = false,
        });

        var loaded = _service.Load();
        Assert.Equal(Theme.Custom, loaded.Theme);
        Assert.Equal("#EC4899", loaded.CustomAccentHex);
        Assert.False(loaded.CustomThemePureBlack);

        // Defaults write no extra keys so older versions see the same key.
        _service.Save(new AppSettings());
        using var key = Registry.CurrentUser.OpenSubKey(_keyPath)!;
        Assert.Null(key.GetValue("CustomAccentHex"));
        Assert.Null(key.GetValue("CustomThemePureBlack"));
    }

    [Fact]
    public async Task SettingsViewModel_syncs_sliders_hex_presets_and_base_surface()
    {
        var h = new Harness(new AppSettings { Theme = Theme.Dark, FirstRunCompleted = true });
        await h.Main.InitializeAsync();

        h.Settings.SelectedTheme = Theme.Custom;
        Assert.True(h.Settings.IsCustomThemeSelected);
        Assert.True(h.Settings.IsCustomThemeVisible);

        h.Settings.PickCustomPresetCommand.Execute("#FF7A1A");
        Assert.Equal("#FF7A1A", h.Settings.CustomAccentHex);
        Assert.Equal(0xFF, h.Settings.CustomAccentR);
        Assert.Equal(0x7A, h.Settings.CustomAccentG);
        Assert.Equal(0x1A, h.Settings.CustomAccentB);
        Assert.Equal("#FF7A1A", h.LastSaved.CustomAccentHex);

        h.Settings.CustomAccentR = 0x10;
        h.Settings.CustomAccentG = 0xB9;
        h.Settings.CustomAccentB = 0x81;
        Assert.Equal("#10B981", h.Settings.CustomAccentHex);
        Assert.Equal("#10B981", h.Settings.CustomAccentHexInput);

        h.Settings.CustomAccentHexInput = "#a855f7";
        Assert.Equal("#A855F7", h.Settings.CustomAccentHex);
        Assert.Equal(0xA8, h.Settings.CustomAccentR);
        Assert.Equal(0x55, h.Settings.CustomAccentG);
        Assert.Equal(0xF7, h.Settings.CustomAccentB);

        h.Settings.SelectCustomBaseCommand.Execute("dark");
        Assert.False(h.Settings.CustomThemePureBlack);
        Assert.False(h.LastSaved.CustomThemePureBlack);

        h.Settings.CloseCustomThemeCommand.Execute(null);
        Assert.False(h.Settings.IsCustomThemeVisible);
        Assert.Equal("#A855F7", h.LastSaved.CustomAccentHex);
    }
}
