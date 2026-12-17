using CobiHw.Core.Network;

namespace CobiHw.Core.Tests.Core;

public sealed class LatencyProbeTests
{
    // Reproduced crash: an empty host saved with ping on aborted every start with ArgumentNullException.
    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("not a host!")]
    public async Task PingAsync_InvalidHost_GivesNoAnswer(string host) =>
        Assert.Null(await LatencyProbe.PingAsync(host, TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken));
}
