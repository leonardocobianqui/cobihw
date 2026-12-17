using CobiHw.Presentation.Resources;
using CobiHw.Presentation.Settings;

namespace CobiHw.Presentation.Tests.Settings;

/// <summary>How the start-up notice names the damaged parts of the settings file.</summary>
public sealed class SettingsNoticeTests
{
    // A new saved property without a name here would show up in the notice only by its name in the file.
    [Fact]
    public void EverySavedProperty_HasANameInTheNotice()
    {
        IEnumerable<string> saved = ProfileFile.JsonOptions.GetTypeInfo(typeof(AppSettings)).Properties.Select(property => property.Name);

        Assert.All(saved, name => Assert.True(SettingsNotice.Names(name), name));
    }

    [Fact]
    public void Parts_NameTheTab_WithTheNamesInTheFile_AndGroupWhatIsChangedInTheSamePlace() =>
        Assert.Equal(
            $"{Strings.Tab_Network} (Network), {Strings.Tab_Appearance} (Colors, Appearance)",
            SettingsNotice.Parts(["Network", "Colors", "Appearance"]));

    [Fact]
    public void Parts_TheWholeProfile_IsNamedAsSuch() =>
        Assert.Equal($"{Strings.SettingsPart_Everything} (Settings)", SettingsNotice.Parts([JsonRepair.WholeObject]));

    [Fact]
    public void Parts_ASectionWithoutAName_KeepsItsNameInTheFile() =>
        Assert.Equal($"{Strings.Tab_Display} (Display), FutureSection", SettingsNotice.Parts(["Display", "FutureSection"]));

    [Fact]
    public void Repaired_PutsThePartsInTheText() =>
        Assert.Contains($"{Strings.SettingsPart_SpeedTest} (LastSpeedTest)", SettingsNotice.Repaired(["LastSpeedTest"]));
}
