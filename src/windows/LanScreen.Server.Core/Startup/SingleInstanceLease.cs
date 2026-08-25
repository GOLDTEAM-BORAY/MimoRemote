namespace LanScreen.Server.Core.Startup;

public sealed class SingleInstanceLease : IDisposable
{
    private LeaseResources? _resources;

    private SingleInstanceLease(LeaseResources resources)
    {
        _resources = resources;
    }

    public static bool TryAcquire(string mutexName, out SingleInstanceLease? lease)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mutexName);

        lease = null;
        var mutex = new Mutex(initiallyOwned: false, mutexName);
        var releaseRequested = new ManualResetEventSlim(initialState: false);
        var acquisition = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var resourcesTransferred = false;
        var ownerThread = new Thread(() => OwnMutex(mutex, releaseRequested, acquisition))
        {
            IsBackground = true,
        };

        try
        {
            ownerThread.Start();
            var acquired = acquisition.Task.GetAwaiter().GetResult();

            if (!acquired)
            {
                ownerThread.Join();
                return false;
            }

            lease = new SingleInstanceLease(
                new LeaseResources(mutex, releaseRequested, ownerThread));
            resourcesTransferred = true;
            return true;
        }
        finally
        {
            if (!resourcesTransferred)
            {
                releaseRequested.Dispose();
                mutex.Dispose();
            }
        }
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref _resources, null)?.Dispose();
    }

    private static void OwnMutex(
        Mutex mutex,
        ManualResetEventSlim releaseRequested,
        TaskCompletionSource<bool> acquisition)
    {
        var acquired = false;

        try
        {
            try
            {
                acquired = mutex.WaitOne(0);
            }
            catch (AbandonedMutexException)
            {
                acquired = true;
            }

            acquisition.TrySetResult(acquired);
            if (acquired)
            {
                releaseRequested.Wait();
            }
        }
        catch (Exception exception)
        {
            acquisition.TrySetException(exception);
        }
        finally
        {
            if (acquired)
            {
                mutex.ReleaseMutex();
            }
        }
    }

    private sealed class LeaseResources : IDisposable
    {
        private readonly Mutex _mutex;
        private readonly ManualResetEventSlim _releaseRequested;
        private readonly Thread _ownerThread;

        public LeaseResources(
            Mutex mutex,
            ManualResetEventSlim releaseRequested,
            Thread ownerThread)
        {
            _mutex = mutex;
            _releaseRequested = releaseRequested;
            _ownerThread = ownerThread;
        }

        public void Dispose()
        {
            _releaseRequested.Set();
            _ownerThread.Join();
            _releaseRequested.Dispose();
            _mutex.Dispose();
        }
    }
}
