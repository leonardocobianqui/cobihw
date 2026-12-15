using CobiHw.Core;

namespace CobiHw.Presentation.Tests.Fakes;

/// <summary>Hardware that always reads the same, counting how often it was asked.</summary>
internal sealed class FakeMonitor : IHardwareMonitor
{
    private readonly Lock _lock = new();
    private int _samples;
    private NetworkUsage _usage = NetworkUsage.None;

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

    /// <summary>What <see cref="CheckpointNetwork"/> hands out, so a test can find it in the saved file.</summary>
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

    /// <summary>Usage the next <see cref="TakeNetworkUsage"/> or <see cref="CheckpointNetwork"/> hands over, as if the network moved it.</summary>
    public void Move(NetworkUsage usage)
    {
        lock (_lock)
        {
            _usage = usage;
        }
    }

    public NetworkUsage TakeNetworkUsage()
    {
        lock (_lock)
        {
            NetworkUsage usage = _usage;
            _usage = NetworkUsage.None;
            return usage;
        }
    }

    public NetworkCheckpoint CheckpointNetwork() => new(Session, TakeNetworkUsage());

    public void Dispose()
    {
    }
}
