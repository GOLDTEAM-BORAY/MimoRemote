namespace LanScreen.Server.Core.Ui;

public sealed class ApplicationResourceLifetime : IAsyncDisposable
{
    private readonly IAsyncDisposable _backgroundShareCoordinator;
    private readonly IAsyncDisposable _remoteViewer;
    private readonly IAsyncDisposable _screenCaster;
    private readonly TaskCompletionSource _disposeCompletion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _disposeStarted;

    public ApplicationResourceLifetime(
        IAsyncDisposable backgroundShareCoordinator,
        IAsyncDisposable remoteViewer,
        IAsyncDisposable screenCaster)
    {
        _backgroundShareCoordinator = backgroundShareCoordinator
            ?? throw new ArgumentNullException(nameof(backgroundShareCoordinator));
        _remoteViewer = remoteViewer
            ?? throw new ArgumentNullException(nameof(remoteViewer));
        _screenCaster = screenCaster
            ?? throw new ArgumentNullException(nameof(screenCaster));
    }

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposeStarted, 1) == 0)
        {
            _ = DisposeCoreAsync();
        }

        return new ValueTask(_disposeCompletion.Task);
    }

    private async Task DisposeCoreAsync()
    {
        var failures = new List<Exception>();
        await CaptureFailureAsync(failures, _backgroundShareCoordinator)
            .ConfigureAwait(false);
        await CaptureFailureAsync(failures, _remoteViewer).ConfigureAwait(false);
        await CaptureFailureAsync(failures, _screenCaster).ConfigureAwait(false);

        if (failures.Count == 0)
        {
            _disposeCompletion.TrySetResult();
            return;
        }

        _disposeCompletion.TrySetException(new AggregateException(failures));
    }

    private static async Task CaptureFailureAsync(
        ICollection<Exception> failures,
        IAsyncDisposable resource)
    {
        try
        {
            await resource.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            failures.Add(exception);
        }
    }
}
