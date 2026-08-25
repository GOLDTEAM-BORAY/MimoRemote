using LanScreen.Server.Core.Ui;

namespace LanScreen.Server.Core.Tests.Ui;

public sealed class ApplicationResourceLifetimeTests
{
    [Fact]
    public async Task DisposeAsyncStopsMonitorViewerAndBroadcasterAndIsIdempotent()
    {
        var order = new List<string>();
        var network = new RecordingAsyncDisposable("background", order);
        var viewer = new RecordingAsyncDisposable("viewer", order);
        var broadcaster = new RecordingAsyncDisposable("broadcaster", order);
        var lifetime = new ApplicationResourceLifetime(network, viewer, broadcaster);

        await lifetime.DisposeAsync();
        await lifetime.DisposeAsync();

        Assert.Equal(["background", "viewer", "broadcaster"], order);
    }

    [Fact]
    public async Task DisposeAsyncContinuesAfterFailureAndAggregatesAtEnd()
    {
        var order = new List<string>();
        var lifetime = new ApplicationResourceLifetime(
            new ThrowingAsyncDisposable(
                "background",
                order,
                new IOException("background")),
            new RecordingAsyncDisposable("viewer", order),
            new RecordingAsyncDisposable("broadcaster", order));

        var exception = await Assert.ThrowsAsync<AggregateException>(
            () => lifetime.DisposeAsync().AsTask());

        Assert.Equal(["background", "viewer", "broadcaster"], order);
        Assert.Single(exception.InnerExceptions);
    }

    [Fact]
    public async Task ConcurrentDisposeCallsAwaitOneOrderedCleanup()
    {
        var order = new List<string>();
        var releaseBackground = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var lifetime = new ApplicationResourceLifetime(
            new BlockingAsyncDisposable("background", order, releaseBackground.Task),
            new RecordingAsyncDisposable("viewer", order),
            new RecordingAsyncDisposable("broadcaster", order));

        var first = lifetime.DisposeAsync().AsTask();
        var second = lifetime.DisposeAsync().AsTask();
        Assert.False(first.IsCompleted);
        Assert.False(second.IsCompleted);
        releaseBackground.TrySetResult();

        await Task.WhenAll(first, second);
        Assert.Equal(["background", "viewer", "broadcaster"], order);
    }

    private sealed class RecordingAsyncDisposable(
        string name,
        List<string> order) : IAsyncDisposable
    {
        private int _disposed;

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                order.Add(name);
            }

            return ValueTask.CompletedTask;
        }
    }

    private sealed class ThrowingAsyncDisposable(
        string name,
        List<string> order,
        Exception exception) : IAsyncDisposable
    {
        private int _disposed;

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return ValueTask.CompletedTask;
            }

            order.Add(name);
            return ValueTask.FromException(exception);
        }
    }

    private sealed class BlockingAsyncDisposable(
        string name,
        List<string> order,
        Task release) : IAsyncDisposable
    {
        private int _disposed;

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            order.Add(name);
            await release;
        }
    }
}
