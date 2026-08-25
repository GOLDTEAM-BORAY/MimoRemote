using LanScreen.Server.Core.Video;

namespace LanScreen.Server.Core.Tests.Video;

public sealed class RecoverableAccessUnitQueueTests
{
    [Fact]
    public void OverflowDropsUntilCodecConfiguredKeyFrame()
    {
        var queue = new RecoverableAccessUnitQueue(capacity: 2);
        var initialKeyFrame = Unit(1, isKeyFrame: true, containsCodecConfig: true);
        var predictedFrame = Unit(2);
        var overflowingFrame = Unit(3);
        var staleKeyFrame = Unit(4, isKeyFrame: true);
        var recoveryFrame = Unit(5, isKeyFrame: true, containsCodecConfig: true);

        Assert.True(queue.TryWrite(initialKeyFrame));
        Assert.True(queue.TryWrite(predictedFrame));
        Assert.False(queue.TryWrite(overflowingFrame));
        Assert.False(queue.TryWrite(staleKeyFrame));
        Assert.True(queue.TryWrite(recoveryFrame));

        Assert.True(queue.TryRead(out var recovered));
        Assert.Same(recoveryFrame, recovered);
        Assert.False(queue.TryRead(out _));
    }

    [Fact]
    public async Task SlowConsumerReceivesOnlyRecoveryFrameAfterConcurrentOverflow()
    {
        var queue = new RecoverableAccessUnitQueue(capacity: 2);
        var initialKeyFrame = Unit(1, isKeyFrame: true, containsCodecConfig: true);
        var recoveryFrame = Unit(5, isKeyFrame: true, containsCodecConfig: true);
        var firstFrameRead = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseConsumer = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var received = new List<H264AccessUnit>();
        var consumer = Task.Run(async () =>
        {
            await foreach (var accessUnit in queue.ReadAllAsync())
            {
                received.Add(accessUnit);
                if (received.Count == 1)
                {
                    firstFrameRead.TrySetResult();
                    await releaseConsumer.Task;
                }
            }
        });

        Assert.True(queue.TryWrite(initialKeyFrame));
        await firstFrameRead.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(queue.TryWrite(Unit(2)));
        Assert.True(queue.TryWrite(Unit(3)));
        Assert.False(queue.TryWrite(Unit(4)));
        Assert.True(queue.TryWrite(recoveryFrame));
        queue.Complete();
        releaseConsumer.TrySetResult();
        await consumer.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Equal([initialKeyFrame, recoveryFrame], received);
    }

    private static H264AccessUnit Unit(
        byte id,
        bool isKeyFrame = false,
        bool containsCodecConfig = false)
    {
        return new H264AccessUnit(
            new byte[] { id },
            isKeyFrame,
            containsCodecConfig,
            []);
    }
}
