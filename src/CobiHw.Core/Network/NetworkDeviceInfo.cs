namespace CobiHw.Core.Network;

/// <summary>Details of one network device for the settings and "Network devices" windows.</summary>
/// <param name="Id">Interface GUID on Windows; on Linux, an id derived from the interface name.</param>
/// <param name="Name">Alias shown in Windows settings; the interface name on Linux (wlp2s0).</param>
/// <param name="Description">Adapter name: the driver's description on Windows, pci.ids or the driver on Linux.</param>
/// <param name="Kind">Ethernet, Wi-Fi, VPN…</param>
/// <param name="IsInternal">Not a connection to the user (filters and loopback on Windows; loopback, bridges and containers on Linux); unchecked by default.</param>
/// <param name="IsConnected">Operational status is up.</param>
/// <param name="LinkSpeedBitsPerSecond">Negotiated link speed, or null when disconnected or unknown.</param>
/// <param name="MacAddress">As the system writes it ("AA-BB-CC-DD-EE-FF" on Windows, "AA:BB:CC:DD:EE:FF" on Linux), or null when there's none.</param>
/// <param name="IPv4Addresses">Addresses with prefix, e.g. "192.168.0.10/24".</param>
/// <param name="IPv6Addresses">Global addresses only (link-local left out).</param>
/// <param name="Gateways">Default gateways.</param>
/// <param name="DnsServers">DNS servers.</param>
public sealed record NetworkDeviceInfo(
    Guid Id,
    string Name,
    string Description,
    NetworkDeviceKind Kind,
    bool IsInternal,
    bool IsConnected,
    long? LinkSpeedBitsPerSecond,
    string? MacAddress,
    IReadOnlyList<string> IPv4Addresses,
    IReadOnlyList<string> IPv6Addresses,
    IReadOnlyList<string> Gateways,
    IReadOnlyList<string> DnsServers);
