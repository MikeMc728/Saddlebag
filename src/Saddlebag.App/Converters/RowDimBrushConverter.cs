using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace Saddlebag.Converters;

/// <summary>
/// The dim text colour for the less important parts of a message row (preview, time, icons), but on a selected row the
/// selected text colour, slightly faded: the dim colour can be unreadable on the selection colour (blue on blue).
/// Bind to the row's IsSelected.
/// </summary>
public sealed class RowDimBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is true && Application.Current.TryFindResource("SelectedTextBrush") is SolidColorBrush selected)
        {
            var b = new SolidColorBrush(selected.Color) { Opacity = 0.8 };
            b.Freeze();
            return b;
        }
        return Application.Current.TryFindResource("DimTextBrush") ?? Brushes.Gray;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
