using System.Globalization;
using Avalonia;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Media;
using CobiHw.Presentation;
using CobiHw.Presentation.Settings;

namespace CobiHw.App.Linux;

/// <summary>
/// Turns the view model's plain values into Avalonia types. The view models are shared with the Windows app, so they
/// hold colors as "#AARRGGBB" text and sizes as numbers.
/// </summary>
public static class Converters
{
    /// <summary>"#AARRGGBB" or "#RRGGBB" to a brush.</summary>
    public static FuncValueConverter<string?, IBrush?> ToBrush { get; } = new(hex => Color.TryParse(hex, out Color color) ? new SolidColorBrush(color) : null);

    /// <summary>"#AARRGGBB" or "#RRGGBB" to a color, for effects.</summary>
    public static FuncValueConverter<string?, Color> ToColor { get; } = new(hex => Color.TryParse(hex, out Color color) ? color : Colors.Transparent);

    /// <summary>A weight name from the settings ("Normal", "SemiBold"…) to a font weight.</summary>
    public static FuncValueConverter<string?, FontWeight> ToWeight { get; } = new(name => Enum.TryParse(name, out FontWeight weight) ? weight : FontWeight.Normal);

    /// <summary>The zoom (1 = 100%) to a transform for LayoutTransformControl.</summary>
    public static FuncValueConverter<double, ITransform> ToScale { get; } = new(scale => new ScaleTransform(scale, scale));

    /// <summary>A radius to the same radius on every corner.</summary>
    public static FuncValueConverter<double, CornerRadius> ToCorners { get; } = new(radius => new CornerRadius(radius));

    /// <summary>A thickness to the same thickness on every side.</summary>
    public static FuncValueConverter<double, Thickness> ToSides { get; } = new(width => new Thickness(width));

    /// <summary>The settings window's tab to the TabControl's index and back; the tabs are in the enum's order.</summary>
    public static IValueConverter ToTabIndex { get; } = new TabIndexConverter();

    /// <summary>A share from 0 to 1 to a percentage, for a <see cref="UsageBar"/>.</summary>
    public static FuncValueConverter<double, double> ToPercent { get; } = new(share => share * 100);

    /// <summary>"#RRGGBB" to a color and back, for the color picker; the widget's colors have no alpha.</summary>
    public static IValueConverter ToRgbColor { get; } = new RgbColorConverter();
}

/// <summary>Two-way between "#RRGGBB" and <see cref="Color"/>. Text that isn't a color leaves the picker as it is.</summary>
internal sealed class RgbColorConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        HexColor.TryParse(value as string, out byte red, out byte green, out byte blue) ? Color.FromRgb(red, green, blue) : BindingOperations.DoNothing;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is Color color ? HexColor.FromRgb(color.R, color.G, color.B) : BindingOperations.DoNothing;
}

/// <summary>Two-way between <see cref="SettingsTab"/> and a tab index.</summary>
internal sealed class TabIndexConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is SettingsTab tab ? (int)tab : BindingOperations.DoNothing;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is int index && Enum.IsDefined((SettingsTab)index) ? (SettingsTab)index : BindingOperations.DoNothing;
}
