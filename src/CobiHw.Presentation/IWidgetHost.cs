using CobiHw.Presentation.Settings;

namespace CobiHw.Presentation;

/// <summary>
/// The platform side of the widget app: its window, tray icon, theme and startup entry. Each app implements it once;
/// <see cref="WidgetController"/> calls it whenever a setting has to reach the screen.
/// </summary>
/// <remarks>
/// Members may be called before the widget window exists (the controller builds its view model first), so an
/// implementation treats a missing window as "nothing to apply yet".
/// </remarks>
public interface IWidgetHost
{
    /// <summary>What this platform offers; the settings window shows only these.</summary>
    PlatformFeatures Features { get; }

    /// <summary>Where the widget is now; null while there's no window to ask.</summary>
    WidgetPosition? Position { get; }

    /// <summary>Monitor the widget is on, as the settings window lists it; null where the app can't choose monitors.</summary>
    string? CurrentMonitor { get; }

    /// <summary>
    /// Whether the app starts with the user session. Read from the system rather than from the settings file, so it
    /// stays right when the user removes the entry by hand.
    /// </summary>
    bool StartsWithSystem { get; set; }

    /// <summary>Keeps the widget above or under other windows.</summary>
    /// <param name="mode">Mode to apply.</param>
    void ApplyMode(WidgetMode mode);

    /// <summary>Lets clicks pass through the widget or not.</summary>
    /// <param name="enabled">Clicks pass through.</param>
    /// <param name="key">Key that makes the widget clickable while held, where the platform can watch for it.</param>
    void ApplyClickThrough(bool enabled, InteractionKey key);

    /// <summary>Blocks moving and resizing.</summary>
    /// <param name="locked">The widget stays where it is.</param>
    void ApplyPositionLock(bool locked);

    /// <summary>Snaps the widget to the screen edges after a move.</summary>
    /// <param name="enabled">Snapping is on.</param>
    void ApplySnapToEdges(bool enabled);

    /// <summary>Zoom the next resize starts from; the view model already shows it.</summary>
    /// <param name="percent">Zoom in percent, already clamped.</param>
    void ApplyScale(int percent);

    /// <summary>Moves the widget to another monitor.</summary>
    /// <param name="monitor">Monitor as <see cref="CurrentMonitor"/> names it.</param>
    void MoveToMonitor(string monitor);

    /// <summary>Applies the light or dark theme to the app's windows and tray menu (the widget has its own colors).</summary>
    /// <param name="theme">Theme to apply.</param>
    void ApplyTheme(AppTheme theme);

    /// <summary>Sets the tray menu's check marks from the settings as applied.</summary>
    /// <param name="settings">Current settings.</param>
    void RefreshTray(AppSettings settings);

    /// <summary>Sets the tray icon's tooltip.</summary>
    /// <param name="text">Tooltip text.</param>
    void SetTrayTooltip(string text);
}
