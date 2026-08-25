using System.Buffers;
using LanScreen.Server.Core.Viewer;

namespace LanScreen.Server.Core.Tests.Viewer;

public sealed class LatestFrameQueueTests
{
    [Fact]
    public async Task TryWriteDropsAndDisposesOlderFrame()
    {
        await using var queue = new LatestFrameQueue();
        var firstOwner = new TrackingMemoryOwner(16);
        var secondOwner = new TrackingMemoryOwner(16);

        Assert.True(queue.TryWrite(new DecodedFrame(firstOwner, 2, 2)));
        Assert.True(queue.TryWrite(new DecodedFrame(secondOwner, 2, 2)));
        using var latest = await queue.ReadAsync(CancellationToken.None);

        Assert.True(firstOwner.IsDisposed);
        Assert.False(secondOwner.IsDisposed);
        Assert.Equal(secondOwner.Memory.ToArray(), latest.Pixels.ToArray());
    }

    [Fact]
    public async Task CompleteAsyncDrainsFrameAndRejectsLaterWrites()
    {
        var queue = new LatestFrameQueue();
        var queuedOwner = new TrackingMemoryOwner(16);
        var rejectedOwner = new TrackingMemoryOwner(16);

        Assert.True(queue.TryWrite(new DecodedFrame(queuedOwner, 2, 2)));
        await queue.CompleteAsync();

        Assert.True(queuedOwner.IsDisposed);
        Assert.False(queue.TryWrite(new DecodedFrame(rejectedOwner, 2, 2)));
        Assert.True(rejectedOwner.IsDisposed);

        await queue.DisposeAsync();
    }

    [Fact]
    public async Task ReadAsyncObservesCancellationWhileEmpty()
    {
        await using var queue = new LatestFrameQueue();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => queue.ReadAsync(cancellation.Token).AsTask());
    }

    private sealed class TrackingMemoryOwner : IMemoryOwner<byte>
    {
        private readonly byte[] _bytes;
        private int _disposeCount;

        public TrackingMemoryOwner(int length)
        {
            _bytes = Enumerable.Range(0, length).Select(value => (byte)value).ToArray();
        }

        public bool IsDisposed => _disposeCount != 0;

        public Memory<byte> Memory => _bytes;

        public void Dispose()
        {
            Assert.Equal(0, _disposeCount);
            _disposeCount++;
        }
    }
}
