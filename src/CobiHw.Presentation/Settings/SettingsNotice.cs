using CobiHw.Presentation.Localization;
using CobiHw.Presentation.Resources;

namespace CobiHw.Presentation.Settings;

/// <summary>Texts of the start-up notices about the settings file, the same in both apps.</summary>
public static class SettingsNotice
{
    // Where each saved section is changed, so the notice names it the way the user sees it. SettingsNoticeTests checks
    // that every saved property is here.
    private static readonly Dictionary<string, Func<string>> Labels = new(StringComparer.Ordinal)
    {
        [nameof(AppSettings.Language)] = () => Strings.Tab_General,
        [nameof(AppSettings.Theme)] = () => Strings.Tab_General,
        [nameof(AppSettings.Mode)] = () => Strings.Tab_General,
        [nameof(AppSettings.SnapToEdges)] = () => Strings.Tab_General,
        [nameof(AppSettings.PositionLocked)] = () => Strings.Tab_General,
        [nameof(AppSettings.ClickThrough)] = () => Strings.Tab_General,
        [nameof(AppSettings.InteractionKey)] = () => Strings.Tab_General,
        [nameof(AppSettings.Display)] = () => Strings.Tab_Display,
        [nameof(AppSettings.AddedToPerformanceLogUsers)] = () => Strings.Tab_Display,
        [nameof(AppSettings.Colors)] = () => Strings.Tab_Appearance,
        [nameof(AppSettings.Appearance)] = () => Strings.Tab_Appearance,
        [nameof(AppSettings.Network)] = () => Strings.Tab_Network,
        [nameof(AppSettings.WindowX)] = () => Strings.SettingsPart_Windows,
        [nameof(AppSettings.WindowY)] = () => Strings.SettingsPart_Windows,
        [nameof(AppSettings.WindowLeft)] = () => Strings.SettingsPart_Windows,
        [nameof(AppSettings.WindowTop)] = () => Strings.SettingsPart_Windows,
        [nameof(AppSettings.Layout)] = () => Strings.SettingsPart_Windows,
        [nameof(AppSettings.SettingsWidth)] = () => Strings.SettingsPart_Windows,
        [nameof(AppSettings.SettingsHeight)] = () => Strings.SettingsPart_Windows,
        [nameof(AppSettings.LastSpeedTest)] = () => Strings.SettingsPart_SpeedTest,
        [nameof(AppSettings.NetworkSession)] = () => Strings.SettingsPart_NetworkSession,
        [JsonRepair.WholeObject] = () => Strings.SettingsPart_Everything,
    };

    /// <summary>The notice for a profile repaired on load, naming what went back to the defaults.</summary>
    /// <param name="sections">Damaged sections, by their names in the file (<see cref="SettingsStore.RepairedSections"/>).</param>
    public static string Repaired(IReadOnlyList<string> sections) =>
        Localizer.Format(Strings.Format_SettingsRepaired, Parts(sections));

    /// <summary>
    /// The damaged sections as the user sees them, with their names in the file in parentheses for whoever opens it:
    /// "Rede (Network), Aparência (Colors, Appearance)". Sections changed in the same place are named together.
    /// </summary>
    internal static string Parts(IReadOnlyList<string> sections) =>
        string.Join(", ", sections
            .GroupBy(section => Labels.TryGetValue(section, out Func<string>? label) ? label() : null)
            .Select(group => group.Key is null
                ? string.Join(", ", group)
                : $"{group.Key} ({string.Join(", ", group.Select(FileName))})"));

    /// <summary>True when the notice has a name for the section.</summary>
    internal static bool Names(string section) => Labels.ContainsKey(section);

    // The whole profile is the "Settings" property of the profile in the file.
    private static string FileName(string section) => section == JsonRepair.WholeObject ? "Settings" : section;
}
