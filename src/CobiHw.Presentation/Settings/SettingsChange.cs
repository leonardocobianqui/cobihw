namespace CobiHw.Presentation.Settings;

/// <summary>Settings before and after "Apply" in the settings window, for what only the app can react to (FPS, device windows).</summary>
/// <param name="Before">Settings in effect until now.</param>
/// <param name="After">Settings just applied.</param>
public sealed record SettingsChange(SavedSettings Before, SavedSettings After);
