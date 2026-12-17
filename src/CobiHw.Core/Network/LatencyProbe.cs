using System.Net.NetworkInformation;

namespace CobiHw.Core.Network;

/// <summary>
/// Measures ping (ICMP echo) round-trip time.
/// </summary>
public static class LatencyProbe
{
    /// <summary>Sends one ping.</summary>
    /// <param name="host">IP address or host name.</param>
    /// <param name="timeout">How long to wait for the reply.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>Round-trip time in milliseconds, or <see langword="null"/> on timeout, failure or an invalid host.</returns>
    public static async Task<long?> PingAsync(string host, TimeSpan timeout, CancellationToken cancellationToken)
    {
        // Same rule as the settings window. A host that never passed it (an edited file) gets no answer instead of an
        // exception from Ping.
        if (Uri.CheckHostName(host) == UriHostNameType.Unknown)
        {
            return null;
        }

        using var ping = new Ping();

        try
        {
            PingReply reply = await ping.SendPingAsync(host, timeout, cancellationToken: cancellationToken).ConfigureAwait(false);
            return reply.Status == IPStatus.Success ? reply.RoundtripTime : null;
        }
        catch (PingException)
        {
            return null;
        }
    }
}
