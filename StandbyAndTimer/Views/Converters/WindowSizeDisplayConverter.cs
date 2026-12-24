using System.Globalization;
using System.Windows;
using System.Windows.Data;
using StandbyAndTimer.Core.Models;

namespace StandbyAndTimer.Views.Converters;

[ValueConversion(typeof(WindowSize), typeof(string))]
public sealed class WindowSizeDisplayConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is WindowSize size
            ? Application.Current?.Resources[$"Str_Size_{size}"] as string ?? size.ToString()
            : string.Empty;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
