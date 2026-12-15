namespace CobiHw.Core;

/// <summary>Bytes counted since they were last handed over, for the usage history.</summary>
/// <param name="ReceivedBytes">Received by the widget total: physical adapters only, as in the session total.</param>
/// <param name="SentBytes">Sent by the widget total.</param>
/// <param name="Devices">Every device that moved bytes, VPNs and tunnels included.</param>
public sealed record NetworkUsage(ulong ReceivedBytes, ulong SentBytes, IReadOnlyList<DeviceUsage> Devices)
{
    /// <summary>Nothing moved.</summary>
    public static NetworkUsage None { get; } = new(0, 0, []);

    /// <summary>True when there's nothing to record.</summary>
    public bool IsEmpty => ReceivedBytes == 0 && SentBytes == 0 && Devices.Count == 0;
}

/// <summary>Bytes one device moved since its usage was last handed over.</summary>
/// <param name="Id">Stable device id, the same as <see cref="DeviceTraffic.Id"/>.</param>
/// <param name="Name">Name at the latest sample.</param>
/// <param name="ReceivedBytes">Bytes received.</param>
/// <param name="SentBytes">Bytes sent.</param>
public sealed record DeviceUsage(Guid Id, string Name, ulong ReceivedBytes, ulong SentBytes);

/// <summary>The session to save together with the usage counted up to it.</summary>
/// <remarks>
/// Taken in one step, so the saved session's counters and the history agree: after a crash the next start counts
/// from where both left off, and no byte ends up in the history twice.
/// </remarks>
/// <param name="Session">Copy of the session state to save.</param>
/// <param name="Usage">Usage not handed over before, up to the counters in <paramref name="Session"/>.</param>
public sealed record NetworkCheckpoint(NetworkSessionState Session, NetworkUsage Usage);
