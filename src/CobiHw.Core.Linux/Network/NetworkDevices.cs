using System.Globalization;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using CobiHw.Core.Linux.Readers;
using CobiHw.Core.Network;

namespace CobiHw.Core.Linux.Network;

/// <summary>Addresses of one interface, as the kernel reports them.</summary>
/// <param name="IPv4">Addresses with prefix, e.g. "192.168.0.10/24".</param>
/// <param name="IPv6">Global addresses only, with prefix.</param>
/// <param name="Gateways">Default gateways.</param>
/// <param name="DnsServers">DNS servers.</param>
internal sealed record InterfaceAddresses(IReadOnlyList<string> IPv4, IReadOnlyList<string> IPv6, IReadOnlyList<string> Gateways, IReadOnlyList<string> DnsServers)
{
    public static InterfaceAddresses None { get; } = new([], [], [], []);
}

/// <summary>
/// Network devices for the settings and "Network devices" windows: what each interface is, from /sys/class/net, and its
/// addresses, which .NET reads from the kernel.
/// </summary>
/// <remarks>
/// Ids are <see cref="InterfaceId"/>, the same the hardware reading uses, so a device picked here matches the widget
/// and the usage history. Linux hides nothing the way Windows does, so "internal" means what a user doesn't think of as a
/// connection: loopback, bridges, containers' veth pairs and IP-in-IP tunnels. VPNs (tun, WireGuard) stay visible.
/// </remarks>
public sealed class NetworkDevices
{
    // ARPHRD_* values in /sys/class/net/*/type (linux/if_arp.h).
    private const long Ether = 1;
    private const long Ppp = 512;
    private const long Tunnel = 768;
    private const long Tunnel6 = 769;
    private const long Loopback = 772;
    private const long Sit = 776;
    private const long IpGre = 778;
    private const long None = 65534;

    private readonly SystemFiles _files;
    private readonly Func<IReadOnlyDictionary<string, InterfaceAddresses>> _addresses;

    /// <summary>Devices of this computer.</summary>
    public NetworkDevices()
        : this(SystemFiles.Live, LiveAddresses)
    {
    }

    internal NetworkDevices(SystemFiles files, Func<IReadOnlyDictionary<string, InterfaceAddresses>> addresses)
    {
        _files = files;
        _addresses = addresses;
    }

    /// <summary>Every interface, in the kernel's order (ifindex).</summary>
    public IReadOnlyList<NetworkDeviceInfo> List()
    {
        IReadOnlyDictionary<string, InterfaceAddresses> addresses = _addresses();
        string? pciDatabase = null;
        var devices = new List<(long Index, NetworkDeviceInfo Device)>();

        foreach (string name in _files.Entries("sys/class/net"))
        {
            string folder = $"sys/class/net/{name}";

            if (_files.Number($"{folder}/ifindex") is not long index)
            {
                // Gone between the listing and the read.
                continue;
            }

            bool isPhysical = _files.Exists($"{folder}/device");
            bool isTun = _files.Exists($"{folder}/tun_flags");
            long? type = _files.Number($"{folder}/type");
            NetworkDeviceKind kind = KindOf(type, Uevent($"{folder}/uevent", "DEVTYPE"), isPhysical,
                _files.Exists($"{folder}/wireless") || _files.Exists($"{folder}/phy80211"), isTun);
            bool isConnected = NetworkReader.IsUp(_files.Text($"{folder}/operstate"), _files.Number($"{folder}/carrier"));
            InterfaceAddresses found = addresses.GetValueOrDefault(name) ?? InterfaceAddresses.None;

            devices.Add((index, new NetworkDeviceInfo(
                InterfaceId.From(name),
                name,
                Describe(folder, isPhysical, ref pciDatabase),
                kind,
                IsInternal(kind, type, isTun),
                isConnected,
                // speed is in Mb/s, and -1 or unreadable while there's no link.
                isConnected && _files.Number($"{folder}/speed") is long megabits and > 0 ? megabits * 1_000_000 : null,
                MacAddress(_files.Text($"{folder}/address")),
                found.IPv4,
                found.IPv6,
                found.Gateways,
                found.DnsServers)));
        }

        return [.. devices.OrderBy(device => device.Index).Select(device => device.Device)];
    }

    /// <summary>What an interface is, from its hardware type, its uevent DEVTYPE and a few attributes.</summary>
    /// <param name="type">ARPHRD_* value of /sys/class/net/*/type.</param>
    /// <param name="devType">DEVTYPE from uevent ("wlan", "bridge", "wireguard"…), if any.</param>
    /// <param name="isPhysical">Has a "device" link to hardware.</param>
    /// <param name="isWireless">Has "wireless" or "phy80211".</param>
    /// <param name="isTun">Has "tun_flags": a tun/tap device, as OpenVPN and Tailscale use.</param>
    internal static NetworkDeviceKind KindOf(long? type, string? devType, bool isPhysical, bool isWireless, bool isTun) =>
        (type, devType) switch
        {
            (Loopback, _) => NetworkDeviceKind.Loopback,
            (_, "wlan") => NetworkDeviceKind.WiFi,
            _ when isWireless => NetworkDeviceKind.WiFi,
            (_, "wwan") => NetworkDeviceKind.Cellular,
            (_, "bluetooth") => NetworkDeviceKind.Bluetooth,
            (_, "wireguard") => NetworkDeviceKind.Virtual,
            _ when isTun => NetworkDeviceKind.Virtual,
            (Tunnel or Tunnel6 or Sit or IpGre, _) => NetworkDeviceKind.Tunnel,
            (Ppp, _) => NetworkDeviceKind.Cellular,
            (None, _) => NetworkDeviceKind.Virtual,
            (Ether, _) when isPhysical => NetworkDeviceKind.Ethernet,
            // Ethernet without hardware: a bridge, a veth pair, Docker's or libvirt's networks, a dummy.
            (Ether, _) => NetworkDeviceKind.Virtual,
            _ => NetworkDeviceKind.Other,
        };

    /// <summary>
    /// Loopback, IP-in-IP tunnels and virtual Ethernet (bridges, containers) are unchecked by default. VPNs stay visible:
    /// WireGuard and tun devices have no Ethernet header (type "none"), and a tap device, which does, is a tun/tap one.
    /// </summary>
    internal static bool IsInternal(NetworkDeviceKind kind, long? type, bool isTun) =>
        kind is NetworkDeviceKind.Loopback or NetworkDeviceKind.Tunnel || (kind == NetworkDeviceKind.Virtual && type == Ether && !isTun);

    /// <summary>"AA:BB:CC:DD:EE:FF", as Linux tools write it; null for interfaces without one (all zeros).</summary>
    internal static string? MacAddress(string? text)
    {
        string address = text?.Trim().ToUpperInvariant() ?? string.Empty;
        return address.Length == 0 || address.All(character => character is '0' or ':') ? null : address;
    }

    // One KEY=value line of a uevent file, e.g. DEVTYPE of the interface or DRIVER of its device.
    private string? Uevent(string path, string key) =>
        _files.Text(path)?
            .Split('\n')
            .Select(line => line.Trim())
            .FirstOrDefault(line => line.StartsWith(key + "=", StringComparison.Ordinal))?[(key.Length + 1)..];

    // The adapter's name from pci.ids, as lspci shows it; otherwise the driver's name ("r8152" for a USB adapter).
    private string Describe(string folder, bool isPhysical, ref string? pciDatabase)
    {
        if (!isPhysical)
        {
            return string.Empty;
        }

        if (Hex(_files.Text($"{folder}/device/vendor")) is uint vendor && Hex(_files.Text($"{folder}/device/device")) is uint device)
        {
            pciDatabase ??= PciNames.Database(_files) ?? string.Empty;

            if (PciNames.Parse(pciDatabase, [(vendor, device)]).GetValueOrDefault((vendor, device)) is string pciName)
            {
                return pciName;
            }
        }

        return Uevent($"{folder}/device/uevent", "DRIVER") ?? string.Empty;
    }

    private static uint? Hex(string? text) =>
        text?.Trim() is { } value && value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
        uint.TryParse(value[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint number)
            ? number
            : null;

    // Addresses come from .NET, which reads them from the kernel (netlink), plus resolv.conf for DNS.
    private static IReadOnlyDictionary<string, InterfaceAddresses> LiveAddresses()
    {
        var result = new Dictionary<string, InterfaceAddresses>();

        try
        {
            foreach (NetworkInterface adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                IPInterfaceProperties properties = adapter.GetIPProperties();
                result[adapter.Name] = new InterfaceAddresses(
                    [.. properties.UnicastAddresses
                        .Where(address => address.Address.AddressFamily == AddressFamily.InterNetwork)
                        .Select(address => $"{address.Address}/{address.PrefixLength}")],
                    [.. properties.UnicastAddresses
                        .Where(address => address.Address.AddressFamily == AddressFamily.InterNetworkV6 &&
                            !address.Address.IsIPv6LinkLocal && !System.Net.IPAddress.IsLoopback(address.Address))
                        .Select(address => $"{address.Address}/{address.PrefixLength}")],
                    [.. properties.GatewayAddresses.Select(gateway => gateway.Address.ToString())],
                    // resolv.conf is system-wide, so .NET repeats it on every interface, loopback included; it's used
                    // through the default route, so it's shown on the interfaces that have a gateway.
                    properties.GatewayAddresses.Count > 0 ? [.. properties.DnsAddresses.Select(server => server.ToString())] : []);
            }
        }
        catch (NetworkInformationException)
        {
            // No addresses rather than no list: the devices themselves come from /sys.
        }

        return result;
    }
}
