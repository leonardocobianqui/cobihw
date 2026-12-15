using System.Diagnostics;

namespace CobiHw.Core.Tests.Core;

/// <summary>The usage handed to the history: every byte the session counts, once.</summary>
public sealed class NetworkTrafficTests
{
    private const long Start = 1_000;

    private static readonly Guid Wifi = Guid.Parse("00000000-0000-0000-0000-000000000001");
    private static readonly Guid Vpn = Guid.Parse("00000000-0000-0000-0000-000000000002");

    private static long Seconds(int seconds) => Start + seconds * Stopwatch.Frequency;

    private static InterfaceSample WifiAt(ulong received, ulong sent) => new(1, Wifi, "Wi-Fi", true, true, received, sent);

    private static InterfaceSample VpnAt(ulong received, ulong sent) => new(2, Vpn, "VPN", true, false, received, sent);

    [Fact]
    public void Usage_TotalHasOnlyPhysicalAdapters_DevicesHaveEveryone()
    {
        var traffic = new NetworkTraffic(new NetworkSessionState());
        traffic.Process([WifiAt(1_000, 100), VpnAt(500, 50)], Start);
        traffic.TakeUsage();

        traffic.Process([WifiAt(3_000, 300), VpnAt(800, 90)], Seconds(1));
        NetworkUsage usage = traffic.TakeUsage();

        Assert.Equal(2_000UL, usage.ReceivedBytes);
        Assert.Equal(200UL, usage.SentBytes);
        Assert.Equal(new DeviceUsage(Wifi, "Wi-Fi", 2_000, 200), usage.Devices.Single(device => device.Id == Wifi));
        Assert.Equal(new DeviceUsage(Vpn, "VPN", 300, 40), usage.Devices.Single(device => device.Id == Vpn));
    }

    [Fact]
    public void Usage_AddsUpUntilTaken_ThenStartsOver()
    {
        var traffic = new NetworkTraffic(new NetworkSessionState());
        traffic.Process([WifiAt(0, 0)], Start);
        traffic.Process([WifiAt(100, 10)], Seconds(1));
        traffic.Process([WifiAt(250, 30)], Seconds(2));

        Assert.Equal(250UL, traffic.TakeUsage().ReceivedBytes);
        Assert.Same(NetworkUsage.None, traffic.TakeUsage());

        traffic.Process([WifiAt(260, 30)], Seconds(3));
        Assert.Equal(10UL, traffic.TakeUsage().ReceivedBytes);
    }

    [Fact]
    public void Usage_IncludesTheGapWhileTheAppWasClosed_WhenTheSessionResumes()
    {
        var saved = new NetworkSessionState();
        saved.LastCounters[1] = new InterfaceCounters(10_000, 1_000);
        var traffic = new NetworkTraffic(saved);

        traffic.Process([WifiAt(15_000, 1_500)], Start);

        Assert.Equal(new DeviceUsage(Wifi, "Wi-Fi", 5_000, 500), Assert.Single(traffic.TakeUsage().Devices));
    }

    [Fact]
    public void Usage_IsNotErasedByASessionReset()
    {
        var traffic = new NetworkTraffic(new NetworkSessionState());
        traffic.Process([WifiAt(0, 0)], Start);
        traffic.Process([WifiAt(700, 70)], Seconds(1));

        traffic.ResetSession(null);
        traffic.ResetSession(Wifi);

        Assert.Equal(700UL, traffic.TakeUsage().ReceivedBytes);
        Assert.Equal(0UL, traffic.ExportSession().ReceivedBytes);
    }

    [Fact]
    public void Usage_LeavesOutDevicesThatMovedNothing_AndKeepsTheLatestName()
    {
        var traffic = new NetworkTraffic(new NetworkSessionState());
        traffic.Process([WifiAt(0, 0), VpnAt(0, 0)], Start);
        traffic.Process([WifiAt(10, 0), VpnAt(0, 0)], Seconds(1));
        traffic.Process([new InterfaceSample(1, Wifi, "Wi-Fi 2", true, true, 20, 0), VpnAt(0, 0)], Seconds(2));

        DeviceUsage wifi = Assert.Single(traffic.TakeUsage().Devices);
        Assert.Equal("Wi-Fi 2", wifi.Name);
        Assert.Equal(20UL, wifi.ReceivedBytes);
    }
}
