using System.Globalization;
using System.Windows;
using System.Windows.Data;
using GerberPanelizer.Core.Formatting;

namespace GerberPanelizer.App;

public sealed class FlexibleDoubleConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not double number) return string.Empty;
        var format = parameter as string;
        return number.ToString(string.IsNullOrWhiteSpace(format) ? "G" : format, culture);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        FlexibleDoubleParser.TryParse(value as string, out var number) ? number : DependencyProperty.UnsetValue;
}
