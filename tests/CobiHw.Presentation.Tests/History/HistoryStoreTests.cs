using System.Text.Json.Nodes;
using CobiHw.Core;
using CobiHw.Presentation.History;
using CobiHw.Presentation.Settings;
using CobiHw.Presentation.Tests.Fakes;

namespace CobiHw.Presentation.Tests.History;

public sealed class HistoryStoreTests : IDisposable
{
    private static readonly Guid Wifi = Guid.Parse("00000000-0000-0000-0000-000000000001");
    private static readonly DateOnly Today = new(2026, 12, 15);

    private readonly TestSettings _files = new();

    public void Dispose() => _files.Dispose();

    private string FilePath => Path.Combine(_files.Folder, "cobihw.history.json");

    [Fact]
    public void SaveAndLoad_KeepTheDaysTheDevicesAndTheirNames()
    {
        HistoryStore store = Store();
        NetworkHistory history = store.Load();
        history.Record(Today, Usage(1_000, 100));

        Assert.True(store.Save(history));
        NetworkHistory loaded = Store().Load();

        Assert.Equal(new UsageBytes(1_000, 100), loaded.On(Today, null));
        Assert.Equal(new UsageBytes(1_000, 100), loaded.On(Today, Wifi));
        Assert.Equal("Wi-Fi", loaded.DeviceNames[Wifi]);
    }

    // Reproduced crash: a null day aborted every start with NullReferenceException.
    [Fact]
    public void DamagedDaysAndNames_AreDropped_TheRestIsKept_AndTheFileIsCopiedFirst()
    {
        File.WriteAllText(FilePath, """
            { "Format": 1, "Profiles": [ { "Computer": "TEST-PC", "UserId": "uid:1000", "UserName": "tester", "History": {
              "Devices": { "00000000-0000-0000-0000-000000000001": "Wi-Fi", "not-a-guid": "x", "00000000-0000-0000-0000-000000000002": null },
              "Days": [
                null,
                { "Date": "2026-12-14", "Sent": 3 },
                { "Date": "2026-12-15", "Received": 10, "Sent": 1, "Devices": { "00000000-0000-0000-0000-000000000001": null } } ] } } ] }
            """);
        string original = File.ReadAllText(FilePath);

        NetworkHistory history = Store().Load();

        Assert.Equal(new UsageBytes(10, 1), history.On(Today, null));
        Assert.Equal(default, history.On(Today.AddDays(-1), null));
        Assert.Equal("Wi-Fi", Assert.Single(history.DeviceNames).Value);
        Assert.Equal(original, File.ReadAllText(FilePath + ".invalid"));
    }

    [Fact]
    public void Save_KeepsTheOtherComputersProfiles()
    {
        HistoryStore other = HistoryStore.BesideSettings(SettingsStore.InFolder(_files.Folder, new ProfileIdentity("DESKTOP", "uid:2", "other")));
        NetworkHistory otherHistory = other.Load();
        otherHistory.Record(Today, Usage(7, 0));
        other.Save(otherHistory);

        HistoryStore store = Store();
        NetworkHistory history = store.Load();
        history.Record(Today, Usage(1, 0));
        store.Save(history);

        Assert.Equal(1UL, Store().Load().On(Today, null).Received);
        Assert.Equal(7UL, HistoryStore.BesideSettings(SettingsStore.InFolder(_files.Folder, new ProfileIdentity("DESKTOP", "uid:2", "other"))).Load().On(Today, null).Received);
    }

    [Fact]
    public void AFileBusyAtStart_IsReadOnTheNextSave_AndAddedToWhatWasRecorded()
    {
        HistoryStore first = Store();
        NetworkHistory saved = first.Load();
        saved.Record(Today, Usage(500, 0));
        first.Save(saved);

        HistoryStore store = Store();
        NetworkHistory history;

        using (new FileStream(FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            history = store.Load();
            history.Record(Today, Usage(20, 0));
            Assert.False(store.Save(history));
        }

        Assert.True(store.Save(history));
        Assert.Equal(520UL, history.On(Today, null).Received);
        Assert.Equal(520UL, Store().Load().On(Today, null).Received);
    }

    [Fact]
    public void ACorruptFile_IsSetAside_AndTheHistoryStartsEmpty()
    {
        Directory.CreateDirectory(_files.Folder);
        File.WriteAllText(FilePath, "{ not json");

        Assert.True(Store().Load().IsEmpty);
        Assert.Equal("{ not json", File.ReadAllText(FilePath + ".invalid"));
    }

    [Fact]
    public void AnUnreadableProfile_IsCopiedAside_BeforeItIsOverwritten()
    {
        HistoryStore first = Store();
        NetworkHistory saved = first.Load();
        saved.Record(Today, Usage(1, 0));
        first.Save(saved);
        JsonObject document = JsonNode.Parse(File.ReadAllText(FilePath))!.AsObject();
        document["Profiles"]![0]!["History"]!["Days"]![0]!["Date"] = "not a date";
        File.WriteAllText(FilePath, document.ToJsonString());
        string unreadable = File.ReadAllText(FilePath);

        Assert.True(Store().Load().IsEmpty);
        Assert.Equal(unreadable, File.ReadAllText(FilePath + ".invalid"));
    }

    [Fact]
    public void Clear_DiscardsTheSavedHistory_EvenIfTheFileWasBusyAtStart()
    {
        HistoryStore first = Store();
        NetworkHistory saved = first.Load();
        saved.Record(Today, Usage(500, 0));
        first.Save(saved);

        HistoryStore store = Store();
        NetworkHistory history;

        using (new FileStream(FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            history = store.Load();
            history.Record(Today, Usage(20, 0));
        }

        Assert.True(store.Clear(history));
        Assert.True(history.IsEmpty);
        Assert.True(Store().Load().IsEmpty);
    }

    private HistoryStore Store() => HistoryStore.BesideSettings(_files.Store);

    private static NetworkUsage Usage(ulong received, ulong sent) =>
        new(received, sent, [new DeviceUsage(Wifi, "Wi-Fi", received, sent)]);
}
