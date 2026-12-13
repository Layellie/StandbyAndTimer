using System.Globalization;
using System.Windows;
using System.Windows.Data;
using StandbyAndTimer.Core.Models;

namespace StandbyAndTimer.Views.Converters;

[ValueConversion(typeof(Theme), typeof(string))]
public sealed class ThemeDisplayConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not Theme t) return string.Empty;

        string key = t switch
        {
            Theme.Dark     => "Str_Theme_Dark",
            Theme.Light    => "Str_Theme_Light",
            Theme.Black    => "Str_Theme_Black",
            Theme.White    => "Str_Theme_White",
            Theme.Midnight => "Str_Theme_Midnight",
            Theme.Crimson  => "Str_Theme_Crimson",
            Theme.Amethyst => "Str_Theme_Amethyst",
            Theme.Amber    => "Str_Theme_Amber",
            Theme.Nord     => "Str_Theme_Nord",
            Theme.Oled     => "Str_Theme_Oled",
            Theme.OledLime => "Str_Theme_OledLime",
            Theme.OledRed  => "Str_Theme_OledRed",
            Theme.OledBlue    => "Str_Theme_OledBlue",
            Theme.OledScarlet => "Str_Theme_OledScarlet",
            Theme.OledOrange  => "Str_Theme_OledOrange",
            Theme.OledCyan    => "Str_Theme_OledCyan",
            Theme.Custom      => "Str_Theme_Custom",
            Theme.System      => "Str_Theme_System",
            _              => string.Empty
        };

        return Application.Current?.Resources[key] as string ?? t.ToString();
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
