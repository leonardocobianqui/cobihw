namespace CobiHw.Presentation;

/// <summary>Top-left corner of the widget in physical pixels, the unit both Windows and X11 place windows in.</summary>
/// <param name="X">Left edge.</param>
/// <param name="Y">Top edge.</param>
public readonly record struct WidgetPosition(int X, int Y);
