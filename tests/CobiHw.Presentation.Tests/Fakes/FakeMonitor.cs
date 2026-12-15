using CobiHw.Core;

namespace CobiHw.Presentation.Tests.Fakes;

/// <summary>Hardware that always reads the same, counting how often it was asked.</summary>
internal sealed class FakeMonitor : IHardwareMonitor
{
    private int _samples;

    /// <summary>CPU at 13%, RAM at a third, one GPU and one disk.</summary>
    public static HardwareSnapshot Reading { get; } = new(
        new CpuSnapshot("Test CPU", 13, 2.6),
        new MemorySnapshot(10, 30),
        new GpuSnapshot([new GpuActivity(new GpuId(0x10DE, 0x2507, 0), "Test GPU", 0, false, 9, 1, 2, null)]),
        new DiskSnapshot([new DiskActivity(0, "C:", 12, true)]),
        new NetworkSnapshot(1, 2, 3, 4, []));

    public int Samples => Volatile.Read(ref _samples);

    public Guid? ResetDevice { get; private set; }

    public int Resets { get; private set; }

    /// <summary>What <see cref="ExportNetworkSession"/> hands out, so a test can find it in the saved file.</summary>
    public NetworkSessionState Session { get; } = new() { ReceivedBytes = 1234, SentBytes = 567 };

    public HardwareSnapshot Sample()
    {
        Interlocked.Increment(ref _samples);
        return Reading;
    }

    public void ResetNetworkSession(Guid? device = null)
    {
        ResetDevice = device;
        Resets++;
    }

    public NetworkSessionState ExportNetworkSession() => Session;

    public void Dispose()
    {
    }
}
