using LanScreen.Server.Core.Network;

namespace LanScreen.Server.Core.Startup;

public sealed class BackgroundShareChangedEventArgs : EventArgs
{
    public BackgroundShareChangedEventArgs(
        bool restarted,
        IReadOnlyList<Exception> failures)
    {
        ArgumentNullException.ThrowIfNull(failures);
        Restarted = restarted;
        Failures = Array.AsReadOnly(failures.ToArray());
    }

    public bool Restarted { get; }

    public IReadOnlyList<Exception> Failures { get; }
}

public sealed class BackgroundShareCoordinator : IAsyncDisposable
{
    private const string SanitizedFailureMessage =
        "A background sharing operation failed.";

    private readonly INetworkChangeMonitor _monitor;
    private readonly Func<CancellationToken, Task> _disconnectViewer;
    private readonly Func<CancellationToken, Task> _stopBroadcaster;
    private readonly Func<CancellationToken, Task> _startBroadcaster;
    private readonly Func<bool> _isBroadcasterRunning;
    private readonly SemaphoreSlim _operationGate = new(1, 1);
    private readonly object _stateGate = new();
    private Task _addressChangeTask = Task.CompletedTask;
    private Task? _disposeTask;
    private bool _addressChangePending;
    private bool _autoShareEnabled;
    private bool _disposed;

    public BackgroundShareCoordinator(
        INetworkChangeMonitor monitor,
        Func<CancellationToken, Task> disconnectViewer,
        Func<CancellationToken, Task> stopBroadcaster,
        Func<CancellationToken, Task> startBroadcaster,
        Func<bool> isBroadcasterRunning)
    {
        _monitor = monitor ?? throw new ArgumentNullException(nameof(monitor));
        _disconnectViewer = disconnectViewer
            ?? throw new ArgumentNullException(nameof(disconnectViewer));
        _stopBroadcaster = stopBroadcaster
            ?? throw new ArgumentNullException(nameof(stopBroadcaster));
        _startBroadcaster = startBroadcaster
            ?? throw new ArgumentNullException(nameof(startBroadcaster));
        _isBroadcasterRunning = isBroadcasterRunning
            ?? throw new ArgumentNullException(nameof(isBroadcasterRunning));
        _monitor.AddressChanged += Monitor_AddressChanged;
    }

    public event EventHandler<BackgroundShareChangedEventArgs>? NetworkHandled;

    public bool AutoShareEnabled
    {
        get
        {
            lock (_stateGate)
            {
                return _autoShareEnabled;
            }
        }
    }

    public async Task EnableAndStartAsync(CancellationToken cancellationToken)
    {
        lock (_stateGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _autoShareEnabled = true;
        }

        await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_stateGate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
            }

            await _startBroadcaster(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _operationGate.Release();
        }
    }

    public async Task StopAndDisableAsync(CancellationToken cancellationToken)
    {
        lock (_stateGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _autoShareEnabled = false;
        }

        await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_stateGate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
            }

            await _stopBroadcaster(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _operationGate.Release();
        }
    }

    public Task HandleAddressChangedAsync(CancellationToken cancellationToken)
    {
        Task addressChangeTask;
        lock (_stateGate)
        {
            if (_disposed)
            {
                return Task.CompletedTask;
            }

            _addressChangePending = true;
            if (_addressChangeTask.IsCompleted)
            {
                _addressChangeTask = ProcessAddressChangesAsync();
            }

            addressChangeTask = _addressChangeTask;
        }

        return cancellationToken.CanBeCanceled
            ? addressChangeTask.WaitAsync(cancellationToken)
            : addressChangeTask;
    }

    public ValueTask DisposeAsync()
    {
        lock (_stateGate)
        {
            _disposeTask ??= DisposeCoreAsync();
            return new ValueTask(_disposeTask);
        }
    }

    private async Task ProcessAddressChangesAsync()
    {
        while (true)
        {
            lock (_stateGate)
            {
                if (_disposed || !_addressChangePending)
                {
                    _addressChangePending = false;
                    return;
                }

                _addressChangePending = false;
            }

            await HandleOneAddressChangeAsync().ConfigureAwait(false);
        }
    }

    private async Task HandleOneAddressChangeAsync()
    {
        await _operationGate.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (_stateGate)
            {
                if (_disposed)
                {
                    return;
                }
            }

            var failures = new List<Exception>();
            await CaptureSanitizedFailureAsync(failures, _disconnectViewer)
                .ConfigureAwait(false);
            await CaptureSanitizedFailureAsync(failures, _stopBroadcaster)
                .ConfigureAwait(false);

            bool shouldRestart;
            lock (_stateGate)
            {
                shouldRestart = _autoShareEnabled && !_disposed;
            }

            var restarted = shouldRestart
                && await CaptureSanitizedFailureAsync(failures, _startBroadcaster)
                    .ConfigureAwait(false)
                && _isBroadcasterRunning();

            lock (_stateGate)
            {
                if (_disposed)
                {
                    return;
                }
            }

            NetworkHandled?.Invoke(
                this,
                new BackgroundShareChangedEventArgs(restarted, failures));
        }
        finally
        {
            _operationGate.Release();
        }
    }

    private async Task DisposeCoreAsync()
    {
        Task activeAddressChange;
        lock (_stateGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _autoShareEnabled = false;
            _addressChangePending = false;
            _monitor.AddressChanged -= Monitor_AddressChanged;
            activeAddressChange = _addressChangeTask;
        }

        _monitor.Dispose();
        try
        {
            await activeAddressChange.ConfigureAwait(false);
        }
        finally
        {
            await _operationGate.WaitAsync().ConfigureAwait(false);
            _operationGate.Release();
            _operationGate.Dispose();
        }
    }

    private void Monitor_AddressChanged(object? sender, EventArgs e)
    {
        _ = ObserveMonitorCallbackAsync(
            HandleAddressChangedAsync(CancellationToken.None));
    }

    private static async Task ObserveMonitorCallbackAsync(Task callback)
    {
        try
        {
            await callback.ConfigureAwait(false);
        }
        catch
        {
            // Network notifications cannot propagate through the static system event.
        }
    }

    private static async Task<bool> CaptureSanitizedFailureAsync(
        ICollection<Exception> failures,
        Func<CancellationToken, Task> operation)
    {
        try
        {
            await operation(CancellationToken.None).ConfigureAwait(false);
            return true;
        }
        catch (Exception)
        {
            failures.Add(new InvalidOperationException(SanitizedFailureMessage));
            return false;
        }
    }
}
