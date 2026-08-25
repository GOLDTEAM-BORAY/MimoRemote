using LanScreen.Server.Core.Network;
using LanScreen.Server.Core.Startup;

namespace LanScreen.Server.Core.Tests.Startup;

public sealed class BackgroundShareCoordinatorTests
{
    [Fact]
    public async Task HandleAddressChangedRestartsBroadcasterAfterStoppingBothRoles()
    {
        var order = new List<string>();
        using var monitor = new FakeNetworkChangeMonitor();
        await using var coordinator = new BackgroundShareCoordinator(
            monitor,
            _ =>
            {
                order.Add("viewer");
                return Task.CompletedTask;
            },
            _ =>
            {
                order.Add("stop");
                return Task.CompletedTask;
            },
            _ =>
            {
                order.Add("start");
                return Task.CompletedTask;
            },
            () => true);
        BackgroundShareChangedEventArgs? result = null;
        coordinator.NetworkHandled += (_, args) => result = args;
        await coordinator.EnableAndStartAsync(CancellationToken.None);
        order.Clear();

        await coordinator.HandleAddressChangedAsync(CancellationToken.None);

        Assert.Equal(["viewer", "stop", "start"], order);
        Assert.True(result!.Restarted);
        Assert.Empty(result.Failures);
    }

    [Fact]
    public async Task ManualStopDisablesRestartOnLaterNetworkChange()
    {
        var starts = 0;
        using var monitor = new FakeNetworkChangeMonitor();
        await using var coordinator = new BackgroundShareCoordinator(
            monitor,
            _ => Task.CompletedTask,
            _ => Task.CompletedTask,
            _ =>
            {
                starts++;
                return Task.CompletedTask;
            },
            () => true);
        await coordinator.EnableAndStartAsync(CancellationToken.None);
        await coordinator.StopAndDisableAsync(CancellationToken.None);

        await coordinator.HandleAddressChangedAsync(CancellationToken.None);

        Assert.Equal(1, starts);
        Assert.False(coordinator.AutoShareEnabled);
    }

    [Fact]
    public async Task FailedInitialStartRemainsEnabledForLaterNetworkRecovery()
    {
        var starts = 0;
        using var monitor = new FakeNetworkChangeMonitor();
        await using var coordinator = new BackgroundShareCoordinator(
            monitor,
            _ => Task.CompletedTask,
            _ => Task.CompletedTask,
            _ =>
            {
                starts++;
                return starts == 1
                    ? Task.FromException(new IOException("missing hotspot"))
                    : Task.CompletedTask;
            },
            () => true);

        await Assert.ThrowsAsync<IOException>(() =>
            coordinator.EnableAndStartAsync(CancellationToken.None));
        await coordinator.HandleAddressChangedAsync(CancellationToken.None);

        Assert.True(coordinator.AutoShareEnabled);
        Assert.Equal(2, starts);
    }

    [Fact]
    public async Task CompletedStartDoesNotReportRestartWhenBroadcasterIsNotRunning()
    {
        using var monitor = new FakeNetworkChangeMonitor();
        await using var coordinator = new BackgroundShareCoordinator(
            monitor,
            _ => Task.CompletedTask,
            _ => Task.CompletedTask,
            _ => Task.CompletedTask,
            () => false);
        BackgroundShareChangedEventArgs? result = null;
        coordinator.NetworkHandled += (_, args) => result = args;
        await coordinator.EnableAndStartAsync(CancellationToken.None);

        await coordinator.HandleAddressChangedAsync(CancellationToken.None);

        Assert.False(result!.Restarted);
        Assert.True(coordinator.AutoShareEnabled);
    }

    [Fact]
    public async Task AddressChangeContinuesAfterFailuresAndPublishesOnlySanitizedFailures()
    {
        var order = new List<string>();
        using var monitor = new FakeNetworkChangeMonitor();
        await using var coordinator = new BackgroundShareCoordinator(
            monitor,
            _ =>
            {
                order.Add("viewer");
                throw new IOException("pair code 123456");
            },
            _ =>
            {
                order.Add("stop");
                throw new InvalidOperationException("bearer secret");
            },
            _ =>
            {
                order.Add("start");
                return Task.CompletedTask;
            },
            () => true);
        await coordinator.EnableAndStartAsync(CancellationToken.None);
        order.Clear();
        BackgroundShareChangedEventArgs? result = null;
        coordinator.NetworkHandled += (_, args) => result = args;

        await coordinator.HandleAddressChangedAsync(CancellationToken.None);

        Assert.Equal(["viewer", "stop", "start"], order);
        Assert.True(result!.Restarted);
        Assert.Equal(2, result.Failures.Count);
        Assert.All(result.Failures, failure =>
        {
            Assert.DoesNotContain("123456", failure.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("secret", failure.ToString(), StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public async Task OverlappingMonitorNotificationsCoalesceToOneFollowUpPass()
    {
        var disconnects = 0;
        var firstDisconnectEntered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirstDisconnect = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var handledTwice = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        using var monitor = new FakeNetworkChangeMonitor();
        await using var coordinator = new BackgroundShareCoordinator(
            monitor,
            async _ =>
            {
                disconnects++;
                if (disconnects == 1)
                {
                    firstDisconnectEntered.TrySetResult();
                    await releaseFirstDisconnect.Task;
                }
            },
            _ => Task.CompletedTask,
            _ => Task.CompletedTask,
            () => true);
        coordinator.NetworkHandled += (_, _) =>
        {
            if (disconnects == 2)
            {
                handledTwice.TrySetResult();
            }
        };
        await coordinator.EnableAndStartAsync(CancellationToken.None);

        monitor.RaiseAddressChanged();
        await firstDisconnectEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        monitor.RaiseAddressChanged();
        monitor.RaiseAddressChanged();
        releaseFirstDisconnect.TrySetResult();
        await handledTwice.Task.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Equal(2, disconnects);
    }

    [Fact]
    public async Task DisposeUnsubscribesWaitsForCallbackAndPreventsItsRestart()
    {
        var disconnectEntered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseDisconnect = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var starts = 0;
        using var monitor = new FakeNetworkChangeMonitor();
        var coordinator = new BackgroundShareCoordinator(
            monitor,
            async _ =>
            {
                disconnectEntered.TrySetResult();
                await releaseDisconnect.Task;
            },
            _ => Task.CompletedTask,
            _ =>
            {
                starts++;
                return Task.CompletedTask;
            },
            () => true);
        await coordinator.EnableAndStartAsync(CancellationToken.None);
        monitor.RaiseAddressChanged();
        await disconnectEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));

        var dispose = coordinator.DisposeAsync().AsTask();
        Assert.False(dispose.IsCompleted);
        Assert.True(monitor.IsDisposed);
        Assert.Equal(0, monitor.SubscriberCount);
        releaseDisconnect.TrySetResult();
        await dispose;
        monitor.RaiseAddressChanged();

        Assert.Equal(1, starts);
        Assert.False(coordinator.AutoShareEnabled);
    }

    private sealed class FakeNetworkChangeMonitor : INetworkChangeMonitor
    {
        private EventHandler? _addressChanged;

        public event EventHandler? AddressChanged
        {
            add => _addressChanged += value;
            remove => _addressChanged -= value;
        }

        public bool IsDisposed { get; private set; }

        public int SubscriberCount => _addressChanged?.GetInvocationList().Length ?? 0;

        public void RaiseAddressChanged() => _addressChanged?.Invoke(this, EventArgs.Empty);

        public void Dispose()
        {
            IsDisposed = true;
            _addressChanged = null;
        }
    }
}
