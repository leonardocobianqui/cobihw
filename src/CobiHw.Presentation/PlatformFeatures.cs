namespace CobiHw.Presentation;

/// <summary>System the app runs on, for the texts that name it ("Windows disk", "System disk").</summary>
public enum HostSystem
{
    Windows,
    Linux,
}

/// <summary>
/// What the running app offers beyond the shared features. The settings window shows only these, and never changes a
/// saved setting the platform can't act on, so a profile shared with another system keeps its values.
/// </summary>
/// <param name="System">System the app runs on.</param>
public sealed record PlatformFeatures(HostSystem System)
{
    /// <summary>Everything, as on Windows.</summary>
    public static PlatformFeatures Windows { get; } = new(HostSystem.Windows)
    {
        Fps = true,
        MonitorChoice = true,
        InteractionKey = true,
        StartWithSystem = true,
        SpeedTest = true,
        RemoveFromSystem = true,
        AppearanceEditor = true,
    };

    /// <summary>FPS reading.</summary>
    public bool Fps { get; init; }

    /// <summary>Choosing the monitor the widget sits on.</summary>
    public bool MonitorChoice { get; init; }

    /// <summary>A key that makes a click-through widget clickable while held.</summary>
    public bool InteractionKey { get; init; }

    /// <summary>Starting with the user session.</summary>
    public bool StartWithSystem { get; init; }

    /// <summary>A speed test window to open from the settings.</summary>
    public bool SpeedTest { get; init; }

    /// <summary>"Remove from the system": entries the app created outside its folder.</summary>
    public bool RemoveFromSystem { get; init; }

    /// <summary>The appearance editor window.</summary>
    public bool AppearanceEditor { get; init; }
}
