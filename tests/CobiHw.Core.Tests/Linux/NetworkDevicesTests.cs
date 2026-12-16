using CobiHw.Core.Linux;
using CobiHw.Core.Linux.Network;
using CobiHw.Core.Network;
using CobiHw.Core.Tests.Support;

namespace CobiHw.Core.Tests.Linux;

/// <summary>Network devices for the settings and devices windows, from /sys/class/net.</summary>
public sealed class NetworkDevicesTests : IDisposable
{
    private const string PciIds = "8086  Intel Corporation\n\t2723  Wi-Fi 6 AX200\n10ec  Realtek Semiconductor Co., Ltd.\n\t8168  RTL8111/8168 PCI Express Gigabit Ethernet\n";

    private readonly FakeSystem _system = new();

    public void Dispose() => _system.Dispose();

    [Fact]
    public void Desktop_KindsAndDefaultChoices_InTheKernelsOrder()
    {
        Interface("lo", 1, type: 772, operstate: "unknown", address: "00:00:00:00:00:00");
        Interface("enp3s0", 2, type: 1, operstate: "up", address: "aa:bb:cc:00:11:22", speed: "1000", pci: ("0x10ec", "0x8168"));
        Interface("wlp2s0", 3, type: 1, operstate: "down", address: "aa:bb:cc:00:11:33", speed: "-1", pci: ("0x8086", "0x2723"), wireless: true);
        Interface("tailscale0", 4, type: 65534, operstate: "unknown", carrier: "1", tun: true);
        Interface("wg0", 5, type: 65534, operstate: "unknown", devType: "wireguard");
        Interface("docker0", 6, type: 1, operstate: "down", address: "02:42:ac:11:00:01", devType: "bridge");
        Interface("veth1a2b", 7, type: 1, operstate: "up", address: "aa:bb:cc:dd:ee:01");
        Interface("sit0", 8, type: 776, operstate: "down", address: "00:00:00:00");
        Interface("tap0", 9, type: 1, operstate: "unknown", carrier: "1", address: "aa:bb:cc:dd:ee:02", tun: true);

        IReadOnlyList<NetworkDeviceInfo> devices = List();

        Assert.Equal(["lo", "enp3s0", "wlp2s0", "tailscale0", "wg0", "docker0", "veth1a2b", "sit0", "tap0"], devices.Select(device => device.Name));
        Assert.Equal(
            [
                NetworkDeviceKind.Loopback, NetworkDeviceKind.Ethernet, NetworkDeviceKind.WiFi, NetworkDeviceKind.Virtual,
                NetworkDeviceKind.Virtual, NetworkDeviceKind.Virtual, NetworkDeviceKind.Virtual, NetworkDeviceKind.Tunnel,
                NetworkDeviceKind.Virtual,
            ],
            devices.Select(device => device.Kind));
        // VPNs stay visible, a tap one (OpenVPN in bridged mode) too; loopback, bridges, containers and IP-in-IP tunnels
        // are unchecked by default.
        Assert.Equal([true, false, false, false, false, true, true, true, false], devices.Select(device => device.IsInternal));
    }

    [Fact]
    public void Device_SameIdAsTheReading_WithTheAdapterNameAndLinkSpeed()
    {
        Interface("enp3s0", 2, type: 1, operstate: "up", address: "aa:bb:cc:00:11:22", speed: "1000", pci: ("0x10ec", "0x8168"));
        Interface("wlp2s0", 3, type: 1, operstate: "down", address: "aa:bb:cc:00:11:33", speed: "1000", pci: ("0x8086", "0x2723"), wireless: true);
        Interface("enx001", 4, type: 1, operstate: "up", address: "aa:bb:cc:00:11:44", speed: "100", driver: "r8152");

        IReadOnlyList<NetworkDeviceInfo> devices = List();
        NetworkDeviceInfo ethernet = devices[0];

        Assert.Equal(InterfaceId.From("enp3s0"), ethernet.Id);
        Assert.Equal("Realtek Semiconductor Co., Ltd. RTL8111/8168 PCI Express Gigabit Ethernet", ethernet.Description);
        Assert.True(ethernet.IsConnected);
        Assert.Equal(1_000_000_000, ethernet.LinkSpeedBitsPerSecond);
        Assert.Equal("AA:BB:CC:00:11:22", ethernet.MacAddress);
        // No link, no speed, even if the driver reports a number.
        Assert.False(devices[1].IsConnected);
        Assert.Null(devices[1].LinkSpeedBitsPerSecond);
        // A USB adapter without a PCI id is named after its driver.
        Assert.Equal("r8152", devices[2].Description);
    }

    [Fact]
    public void Addresses_FollowTheInterfaceName_AndAllZeroMacIsNone()
    {
        Interface("lo", 1, type: 772, operstate: "unknown", address: "00:00:00:00:00:00");
        Interface("enp3s0", 2, type: 1, operstate: "up", address: "aa:bb:cc:00:11:22");
        var addresses = new Dictionary<string, InterfaceAddresses>
        {
            ["enp3s0"] = new(["192.168.0.10/24"], ["2804:14c::10/64"], ["192.168.0.1"], ["192.168.0.1"]),
        };

        IReadOnlyList<NetworkDeviceInfo> devices = new NetworkDevices(_system.Files, () => addresses).List();

        Assert.Null(devices[0].MacAddress);
        Assert.Empty(devices[0].IPv4Addresses);
        Assert.Equal(["192.168.0.10/24"], devices[1].IPv4Addresses);
        Assert.Equal(["2804:14c::10/64"], devices[1].IPv6Addresses);
        Assert.Equal(["192.168.0.1"], devices[1].Gateways);
    }

    private IReadOnlyList<NetworkDeviceInfo> List() =>
        new NetworkDevices(_system.Files, () => new Dictionary<string, InterfaceAddresses>()).List();

    private void Interface(
        string name, int index, int type, string operstate, string? address = null, string? speed = null, string? carrier = null,
        (string Vendor, string Device)? pci = null, string? driver = null, bool wireless = false, bool tun = false, string? devType = null)
    {
        string folder = $"sys/class/net/{name}";
        _system.File($"{folder}/ifindex", $"{index}\n")
            .File($"{folder}/type", $"{type}\n")
            .File($"{folder}/operstate", $"{operstate}\n")
            .File($"{folder}/uevent", $"DEVTYPE={devType}\nINTERFACE={name}\nIFINDEX={index}\n".Replace("DEVTYPE=\n", string.Empty, StringComparison.Ordinal));

        if (address is not null)
        {
            _system.File($"{folder}/address", $"{address}\n");
        }

        if (speed is not null)
        {
            _system.File($"{folder}/speed", $"{speed}\n");
        }

        if (carrier is not null)
        {
            _system.File($"{folder}/carrier", $"{carrier}\n");
        }

        if (pci is (string vendor, string device))
        {
            _system.File($"{folder}/device/vendor", $"{vendor}\n").File($"{folder}/device/device", $"{device}\n").File("usr/share/hwdata/pci.ids", PciIds);
        }

        if (driver is not null)
        {
            _system.File($"{folder}/device/uevent", $"DRIVER={driver}\n");
        }

        if (wireless)
        {
            _system.Folder($"{folder}/wireless");
        }

        if (tun)
        {
            _system.File($"{folder}/tun_flags", "0x1001\n");
        }
    }
}
