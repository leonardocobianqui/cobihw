using CobiHw.Core.Linux;
using CobiHw.Core.Tests.Support;

namespace CobiHw.Core.Tests.Linux;

/// <summary>Everything read together, as the widget gets it.</summary>
public sealed class HardwareMonitorTests
{
    [Fact]
    public void Notebook_EveryReadingIsThere()
    {
        using FakeSystem system = Notebook.Build();
        using var monitor = new HardwareMonitor(system.Files, null);

        HardwareSnapshot snapshot = monitor.Sample();

        Assert.Equal("AMD Ryzen 5 7520U with Radeon Graphics", snapshot.Cpu.Name);
        Assert.Equal(64.1, snapshot.Memory!.UsagePercent, 1);
        Assert.Equal("/", snapshot.Disk.System!.Volumes);
        Assert.NotNull(snapshot.Network.DownloadBytesPerSecond);
        Assert.Equal(100, snapshot.Battery!.Percent);
        Assert.Equal("AMD Mendocino", snapshot.Gpu.Preferred!.Name);
    }

    [Fact]
    public void NetworkSession_ResetAndExport()
    {
        using FakeSystem system = Notebook.Build();
        using var monitor = new HardwareMonitor(system.Files, null);
        Guid wifi = InterfaceId.From("wlp2s0");

        monitor.ResetNetworkSession(wifi);
        monitor.ResetNetworkSession();
        NetworkSessionState session = monitor.CheckpointNetwork().Session;

        Assert.Equal(0UL, session.ReceivedBytes);
        Assert.Equal(0UL, session.Devices[wifi].ReceivedBytes);
    }

    [Fact]
    public void NetworkUsage_TheFirstSampleOfABootIsHandedOver_AndAResetDoesNotErase()
    {
        using FakeSystem system = Notebook.Build();
        using var monitor = new HardwareMonitor(system.Files, null);
        Guid wifi = InterfaceId.From("wlp2s0");

        monitor.ResetNetworkSession();
        NetworkCheckpoint checkpoint = monitor.CheckpointNetwork();

        // Fresh boot: the first sample counts everything since the interface came up.
        Assert.Equal(2325411943UL, checkpoint.Usage.ReceivedBytes);
        Assert.Equal(2325411943UL, checkpoint.Usage.Devices.Single(device => device.Id == wifi).ReceivedBytes);
        Assert.Equal(0UL, checkpoint.Session.ReceivedBytes);
        Assert.True(monitor.TakeNetworkUsage().IsEmpty);
    }
}
