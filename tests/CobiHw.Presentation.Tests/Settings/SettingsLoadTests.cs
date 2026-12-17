using System.Text.Json.Nodes;
using CobiHw.Presentation.History;
using CobiHw.Presentation.Settings;
using CobiHw.Presentation.Tests.Fakes;

namespace CobiHw.Presentation.Tests.Settings;

/// <summary>
/// Loading a damaged, hand-edited or newer settings file: the app always opens, keeps what it can read and never
/// overwrites what it couldn't.
/// </summary>
public sealed class SettingsLoadTests : IDisposable
{
    // Profile owner in the fixtures written by released versions.
    private static readonly ProfileIdentity FixtureOwner = new("TEST-PC", "S-1-5-21-1000-1000-1000-1001", "tester");

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "cobihw-tests", Guid.NewGuid().ToString("N"));

    public SettingsLoadTests() => Directory.CreateDirectory(_folder);

    private string FilePath => Path.Combine(_folder, "cobihw.settings.json");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    // One file per release that changed what's saved, written by FixtureWriter. settings-1.3.0.json was written by the
    // 1.3.0 code; 1.0.0 to 1.2.1 save the same fields.
    public static TheoryData<string> SettingsFixtures() => [.. Fixtures("settings-*.json")];

    public static TheoryData<string> HistoryFixtures() => [.. Fixtures("history-*.json")];

    [Theory]
    [MemberData(nameof(SettingsFixtures))]
    public void SettingsFromEveryRelease_LoadWithoutRepair(string fixture)
    {
        File.Copy(fixture, FilePath);
        SettingsStore store = Store();

        AppSettings settings = store.Load();

        Assert.False(store.RepairedOnLoad);
        Assert.False(store.IsReadOnly);
        Assert.False(File.Exists(FilePath + ".invalid"));
        Assert.NotNull(settings.Display.Gpu);
        Assert.NotNull(settings.Network.DefaultDevice);
        Assert.NotNull(settings.LastSpeedTest);
        Assert.NotNull(settings.NetworkSession);
        Assert.Single(settings.Network.Devices.Overrides);
    }

    [Theory]
    [MemberData(nameof(HistoryFixtures))]
    public void HistoryFromEveryRelease_LoadsWithoutRepair(string fixture)
    {
        File.Copy(fixture, Path.Combine(_folder, "cobihw.history.json"));

        NetworkHistory history = HistoryStore.BesideSettings(Store()).Load();

        Assert.False(File.Exists(Path.Combine(_folder, "cobihw.history.json.invalid")));
        Assert.Single(history.Days);
        Assert.Single(history.DeviceNames);
    }

    // Reproduced crash: "Devices": {} aborted every start with ArgumentNullException.
    [Fact]
    public void NetworkDevicesWithoutTheirList_ResetOnlyTheNetworkSection()
    {
        WriteOwn("""{ "Layout": "CompactVertical", "Network": { "PingEnabled": true, "Devices": {} } }""");
        SettingsStore store = Store();

        AppSettings settings = store.Load();

        Assert.Equal(ViewLayout.CompactVertical, settings.Layout);
        Assert.Equal(new NetworkSettings(), settings.Network);
        Assert.Equal(["Network"], store.RepairedSections);
    }

    [Fact]
    public void NullItemsInLists_AreDropped_AndTheSectionIsKept()
    {
        WriteOwn("""
            { "Network": { "PingEnabled": true, "Devices": { "Overrides": [ null, { "Id": "00000000-0000-0000-0000-000000000001", "Monitored": false } ] } } }
            """);
        SettingsStore store = Store();

        AppSettings settings = store.Load();

        Assert.True(settings.Network.PingEnabled);
        Assert.False(Assert.Single(settings.Network.Devices.Overrides).Monitored);
        Assert.Equal(["Network"], store.RepairedSections);
    }

    [Fact]
    public void NullValuesInADictionary_AreDropped()
    {
        WriteOwn("""{ "NetworkSession": { "ReceivedBytes": 5, "Devices": { "00000000-0000-0000-0000-000000000001": null } } }""");
        SettingsStore store = Store();

        AppSettings settings = store.Load();

        Assert.Equal(5UL, settings.NetworkSession?.ReceivedBytes);
        Assert.Empty(settings.NetworkSession!.Devices);
        Assert.Equal(["NetworkSession"], store.RepairedSections);
    }

    [Theory]
    [InlineData("""{ "Theme": "Dark", "Network": { "PingHost": null } }""", "Network")]
    [InlineData("""{ "Theme": "Dark", "Layout": 7 }""", "Layout")]
    [InlineData("""{ "Theme": "Dark", "Layout": "Sideways" }""", "Layout")]
    [InlineData("""{ "Theme": "Dark", "Colors": { "Cpu": { "Warning": 10 } } }""", "Colors")]
    [InlineData("""{ "Theme": "Dark", "Display": { "Order": { "Items": null } } }""", "Display")]
    [InlineData("""{ "Theme": "Dark", "Appearance": "big" }""", "Appearance")]
    public void ASectionTheStrictReadingRejects_GoesBackToItsDefault_AndTheRestIsKept(string content, string section)
    {
        WriteOwn(content);
        SettingsStore store = Store();

        AppSettings settings = store.Load();

        Assert.Equal(AppTheme.Dark, settings.Theme);
        Assert.Equal(new NetworkSettings().PingHost, settings.Network.PingHost);
        Assert.Equal(ViewLayout.Full, settings.Layout);
        Assert.Equal(new ColorSettings(), settings.Colors);
        Assert.Equal(MetricOrder.Default, settings.Display.Order);
        Assert.Equal([section], store.RepairedSections);
    }

    [Fact]
    public void SeveralDamagedSections_AreAllReported_InTheOrderFound()
    {
        WriteOwn("""{ "Theme": "Dark", "Colors": { "Cpu": null }, "Network": { "Devices": { "Overrides": [ null ] } }, "Layout": 7 }""");
        SettingsStore store = Store();

        store.Load();

        Assert.Equal(["Network", "Colors", "Layout"], store.RepairedSections);
        Assert.Equal(FilePath + ".invalid", store.InvalidCopyPath);
    }

    [Fact]
    public void ADamagedProfile_IsCopiedBeforeTheNextSaveReplacesIt()
    {
        WriteOwn("""{ "Theme": "Dark", "Network": { "Devices": {} } }""");
        string original = File.ReadAllText(FilePath);
        SettingsStore store = Store();
        AppSettings settings = store.Load();

        Assert.True(store.Save(settings));

        Assert.Equal(original, File.ReadAllText(FilePath + ".invalid"));
        SettingsStore reopened = Store();
        Assert.Equal(AppTheme.Dark, reopened.Load().Theme);
        Assert.False(reopened.RepairedOnLoad);
    }

    [Fact]
    public void ProfileContentThatIsntAnObject_GivesTheDefaults()
    {
        WriteOwn("[]");
        SettingsStore store = Store();

        Assert.Equal(ViewLayout.Full, store.Load().Layout);
        Assert.Equal([JsonRepair.WholeObject], store.RepairedSections);
    }

    [Fact]
    public void AValidProfile_IsNotReportedOrCopied()
    {
        WriteOwn("""{ "Theme": "Dark" }""");
        SettingsStore store = Store();

        Assert.Equal(AppTheme.Dark, store.Load().Theme);
        Assert.False(store.RepairedOnLoad);
        Assert.False(File.Exists(FilePath + ".invalid"));
    }

    [Fact]
    public void ADamagedProfileOfAnotherComputer_IsNotReported_AndANewComputerStartsFromWhatCanBeRead()
    {
        Write(new JsonObject
        {
            ["Format"] = 2,
            ["Profiles"] = new JsonArray(Profile(new ProfileIdentity("DESKTOP", "S-1-5-21-2", "other"), """{ "Theme": "Dark", "Network": { "Devices": {} } }""")),
        });
        SettingsStore store = Store();

        AppSettings settings = store.Load();

        Assert.Equal(AppTheme.Dark, settings.Theme);
        Assert.False(store.RepairedOnLoad);
        Assert.False(File.Exists(FilePath + ".invalid"));
    }

    [Fact]
    public void AFileFromANewerVersion_IsReadButNeverWritten()
    {
        Write(new JsonObject
        {
            ["Format"] = 3,
            ["Profiles"] = new JsonArray(Profile(FixtureOwner, """{ "Theme": "Dark", "FieldOfANewerVersion": { "Size": 3 } }""")),
        });
        string original = File.ReadAllText(FilePath);
        SettingsStore store = Store();

        AppSettings settings = store.Load();
        settings.Theme = AppTheme.Light;

        Assert.Equal(AppTheme.Dark, store.Load().Theme);
        Assert.Equal(SettingsAccess.NewerFormat, store.Access);
        Assert.True(store.IsReadOnly);
        Assert.False(store.RepairedOnLoad);
        Assert.False(store.Save(settings));
        Assert.Equal(original, File.ReadAllText(FilePath));
    }

    [Fact]
    public void BesideANewerSettingsFile_TheHistoryIsntWrittenEither()
    {
        Write(new JsonObject { ["Format"] = 3, ["Profiles"] = new JsonArray() });
        SettingsStore settings = Store();
        settings.Load();
        HistoryStore store = HistoryStore.BesideSettings(settings);
        NetworkHistory history = store.Load();
        history.NameDevice(Guid.NewGuid(), "Wi-Fi");

        Assert.False(store.Save(history));
        Assert.False(File.Exists(Path.Combine(_folder, "cobihw.history.json")));
    }

    [Theory]
    [InlineData("$.Network.Devices", "Network")]
    [InlineData("$.Layout", "Layout")]
    [InlineData("$.Days[0].Date", "Days")]
    [InlineData("$['Odd.Name'].Inner", "Odd.Name")]
    [InlineData("$", null)]
    [InlineData(null, null)]
    public void SectionOf_ReadsTheTopLevelPropertyOfTheErrorPath(string? path, string? section) =>
        Assert.Equal(section, JsonRepair.SectionOf(path));

    private static IEnumerable<string> Fixtures(string pattern) =>
        Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Fixtures"), pattern).Order(StringComparer.Ordinal);

    private SettingsStore Store() => SettingsStore.At(FilePath, FixtureOwner);

    private void WriteOwn(string content) =>
        Write(new JsonObject { ["Format"] = 2, ["Profiles"] = new JsonArray(Profile(FixtureOwner, content)) });

    private void Write(JsonObject document) => File.WriteAllText(FilePath, document.ToJsonString());

    private static JsonObject Profile(ProfileIdentity owner, string content) => new()
    {
        ["Computer"] = owner.Computer,
        ["UserId"] = owner.UserId,
        ["UserName"] = owner.UserName,
        ["LastUsed"] = "2026-12-01T12:00:00+00:00",
        ["Settings"] = JsonNode.Parse(content),
    };
}
