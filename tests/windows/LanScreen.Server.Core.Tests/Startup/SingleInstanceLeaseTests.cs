using LanScreen.Server.Core.Startup;

namespace LanScreen.Server.Core.Tests.Startup;

public sealed class SingleInstanceLeaseTests
{
    [Fact]
    public async Task TryAcquireRejectsSecondLeaseWithSameName()
    {
        var name = $"Local\\BorayMstsc-Test-{Guid.NewGuid():N}";
        Assert.True(SingleInstanceLease.TryAcquire(name, out var first));
        using (first)
        {
            var acquired = await Task.Run(() =>
            {
                var success = SingleInstanceLease.TryAcquire(name, out var second);
                second?.Dispose();
                return success;
            });
            Assert.False(acquired);
        }
    }

    [Fact]
    public void DisposeReleasesLeaseExactlyOnce()
    {
        var name = $"Local\\BorayMstsc-Test-{Guid.NewGuid():N}";
        Assert.True(SingleInstanceLease.TryAcquire(name, out var first));

        first!.Dispose();
        first.Dispose();

        Assert.True(SingleInstanceLease.TryAcquire(name, out var second));
        second!.Dispose();
    }

    [Fact]
    public void TryAcquireTakesOwnershipOfAbandonedMutex()
    {
        var name = $"Local\\BorayMstsc-Test-{Guid.NewGuid():N}";
        using var acquired = new ManualResetEventSlim(initialState: false);
        Mutex? abandonedMutex = null;
        var abandoningThread = new Thread(() =>
        {
            abandonedMutex = new Mutex(initiallyOwned: false, name);
            abandonedMutex.WaitOne();
            acquired.Set();
        });
        abandoningThread.Start();
        acquired.Wait();
        abandoningThread.Join();

        try
        {
            Assert.True(SingleInstanceLease.TryAcquire(name, out var lease));
            lease!.Dispose();
        }
        finally
        {
            abandonedMutex!.Dispose();
        }
    }
}
