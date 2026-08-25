using LanScreen.Server.Core.Hosting;
using LanScreen.Server.Core.Video;

namespace LanScreen.Server.Core.Tests.Hosting;

public sealed class StreamBroadcasterTests
{
    [Fact]
    public void ViewerLeaseAllowsOnlyOneActiveViewer()
    {
        var broadcaster = new StreamBroadcaster(new EmptyEncoder(), StreamSettings.Default, TimeProvider.System);

        Assert.True(broadcaster.TryAcquireViewer(out var firstLease));
        Assert.False(broadcaster.TryAcquireViewer(out var rejectedLease));
        Assert.Null(rejectedLease);

        firstLease!.Dispose();
        Assert.True(broadcaster.TryAcquireViewer(out var nextLease));
        nextLease!.Dispose();
    }

    private sealed class EmptyEncoder : IVideoEncoder
    {
        public async IAsyncEnumerable<H264AccessUnit> EncodeAsync(
            StreamSettings settings,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.CompletedTask;
            yield break;
        }
    }
}
