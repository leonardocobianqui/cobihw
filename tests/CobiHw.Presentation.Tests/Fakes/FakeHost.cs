using CobiHw.Presentation;
using CobiHw.Presentation.Settings;

namespace CobiHw.Presentation.Tests.Fakes;

/// <summary>Stands in for an app: keeps what the controller applied, so tests can check it.</summary>
internal sealed class FakeHost : IWidgetHost
{
    public PlatformFeatures Features { get; set; } = PlatformFeatures.Windows;

    public WidgetPosition? Position { get; set; }

    public string? CurrentMonitor { get; set; }

    public bool StartsWithSystem { get; set; }

    public WidgetMode? Mode { get; private set; }

    public int ModeCalls { get; private set; }

    public (bool Enabled, InteractionKey Key)? ClickThrough { get; private set; }

    public bool? PositionLocked { get; private set; }

    public bool? SnapToEdges { get; private set; }

    public int? Scale { get; private set; }

    public string? MovedTo { get; private set; }

    public AppTheme? Theme { get; private set; }

    public int TrayRefreshes { get; private set; }

    public string? TrayTooltip { get; private set; }

    public void ApplyMode(WidgetMode mode)
    {
        Mode = mode;
        ModeCalls++;
    }

    public void ApplyClickThrough(bool enabled, InteractionKey key) => ClickThrough = (enabled, key);

    public void ApplyPositionLock(bool locked) => PositionLocked = locked;

    public void ApplySnapToEdges(bool enabled) => SnapToEdges = enabled;

    public void ApplyScale(int percent) => Scale = percent;

    public void MoveToMonitor(string monitor) => MovedTo = monitor;

    public void ApplyTheme(AppTheme theme) => Theme = theme;

    public void RefreshTray(AppSettings settings) => TrayRefreshes++;

    public void SetTrayTooltip(string text) => TrayTooltip = text;
}
