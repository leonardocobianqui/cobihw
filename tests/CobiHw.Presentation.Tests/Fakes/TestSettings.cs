using CobiHw.Core.Network;
using CobiHw.Presentation.Settings;

namespace CobiHw.Presentation.Tests.Fakes;

/// <summary>A settings file in a temporary folder, deleted with the test.</summary>
internal sealed class TestSettings : IDisposable
{
    private static readonly ProfileIdentity Identity = new("TEST-PC", "uid:1000", "tester");

    public TestSettings()
    {
        Folder = Path.Combine(Path.GetTempPath(), "cobihw-tests", Guid.NewGuid().ToString("N"));
        Store = SettingsStore.InFolder(Folder, Identity);
    }

    public string Folder { get; }

    public SettingsStore Store { get; }

    /// <summary>What a fresh store reads from the file now, as the next start of the app would.</summary>
    public AppSettings Saved() => SettingsStore.InFolder(Folder, Identity).Load();

    /// <summary>A speed test that never runs: nothing in these tests starts it.</summary>
    public static SpeedTestViewModel SpeedTest() => new(new CloudflareSpeedTest(new HttpClient()), null);

    public void Dispose()
    {
        if (Directory.Exists(Folder))
        {
            Directory.Delete(Folder, recursive: true);
        }
    }
}
