using System.Windows;
using Microsoft.Win32;
using StandbyAndTimer.Core.Interfaces;
using StandbyAndTimer.Core.Models;

namespace StandbyAndTimer.Services;

internal sealed class ThemeService : IThemeService
{
    private static readonly Dictionary<Theme, string> PalettePaths = new()
    {
        [Theme.Dark]     = "Views/Styles/Palette.Dark.xaml",
        [Theme.Light]    = "Views/Styles/Palette.Light.xaml",
        [Theme.Black]    = "Views/Styles/Palette.Black.xaml",
        [Theme.White]    = "Views/Styles/Palette.White.xaml",
        [Theme.Midnight] = "Views/Styles/Palette.Midnight.xaml",
        [Theme.Crimson]  = "Views/Styles/Palette.Crimson.xaml",
        [Theme.Amethyst] = "Views/Styles/Palette.Amethyst.xaml",
        [Theme.Amber]    = "Views/Styles/Palette.Amber.xaml",
        [Theme.Nord]     = "Views/Styles/Palette.Nord.xaml",
        [Theme.Oled]     = "Views/Styles/Palette.Oled.xaml",
        [Theme.OledLime] = "Views/Styles/Palette.OledLime.xaml",
        [Theme.OledRed]  = "Views/Styles/Palette.OledRed.xaml",
        [Theme.OledBlue]    = "Views/Styles/Palette.OledBlue.xaml",
        [Theme.OledScarlet] = "Views/Styles/Palette.OledScarlet.xaml",
        [Theme.OledOrange]  = "Views/Styles/Palette.OledOrange.xaml",
        [Theme.OledCyan]    = "Views/Styles/Palette.OledCyan.xaml",
    };

    // Slot 0 = Theme.xaml (styles), Slot 1 = Palette.*.xaml (swapped here),
    // Slot 2 = Strings.*.xaml (swapped by LocalizationService).
    private const int PaletteSlot = 1;

    private bool _disposed;

    public Theme CurrentTheme   { get; private set; } = Theme.Dark;
    public Theme EffectiveTheme => CurrentTheme == Theme.System ? DetectSystemTheme() : CurrentTheme;

    public event EventHandler? ThemeChanged;

    public ThemeService()
    {
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
    }

    public void SetTheme(Theme theme)
    {
        if (theme == CurrentTheme) return;
        CurrentTheme = theme;

        // MergedDictionaries mutation must happen on the UI thread — same
        // requirement LocalizationService.SetLanguage observes. SetTheme can
        // be called from a background thread (e.g. the settings import path
        // running on a Task), so wrap the ResourceDictionary swap.
        Application.Current.Dispatcher.Invoke(() => ApplyPalette(EffectiveTheme));
        ThemeChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetCustomAccent(string hex, bool pureBlack)
    {
        CustomThemePalette.Configure(hex, pureBlack);
        if (CurrentTheme != Theme.Custom) return;
        Application.Current.Dispatcher.Invoke(() => ApplyPalette(Theme.Custom));
        ThemeChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category != UserPreferenceCategory.General) return;
        if (CurrentTheme != Theme.System) return;

        Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            ApplyPalette(EffectiveTheme);
            ThemeChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    private static void ApplyPalette(Theme effective)
    {
        ResourceDictionary dict;
        if (effective == Theme.Custom)
        {
            dict = CustomThemePalette.BuildResourceDictionary();
        }
        else
        {
            // System is resolved before this; anything unknown keeps Dark.
            var key = PalettePaths.ContainsKey(effective) ? effective : Theme.Dark;
            var uri = new Uri(PalettePaths[key], UriKind.Relative);
            dict = new ResourceDictionary { Source = uri };
        }
        var merged = Application.Current.Resources.MergedDictionaries;

        if (merged.Count > PaletteSlot)
            merged[PaletteSlot] = dict;
        else
            merged.Insert(PaletteSlot, dict);
    }

    private static Theme DetectSystemTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            var v = key?.GetValue("AppsUseLightTheme");
            if (v is int i) return i == 0 ? Theme.Dark : Theme.Light;
        }
        catch { /* fall through */ }
        return Theme.Dark;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
    }
}
