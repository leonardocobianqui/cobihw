using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace CobiHw.App.Converters;

/// <summary>
/// Turns a share from 0 to 1 into a star column width, so a bar fills that share of its track: the bar's column gets the
/// share, and the column after it (ConverterParameter "Rest") gets what's left.
/// </summary>
/// <remarks>Sizing the bar by its column keeps its rounded ends round; scaling it would squash them.</remarks>
public sealed class ShareToStarConverter : IValueConverter
{
    /// <summary>The converter XAML refers to with x:Static.</summary>
    public static ShareToStarConverter Instance { get; } = new();

    /// <summary>Star width of the bar, or of the rest of the track when the parameter is "Rest".</summary>
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        double share = value is double number && !double.IsNaN(number) ? Math.Clamp(number, 0, 1) : 0;
        return new GridLength(parameter as string == "Rest" ? 1 - share : share, GridUnitType.Star);
    }

    /// <summary>Not used: the bars only display.</summary>
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
