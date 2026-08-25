using System.Buffers;
using LanScreen.Server;
using LanScreen.Server.Core.Viewer;

namespace LanScreen.Server.Core.Tests.Ui;

public sealed class RemoteViewerViewModelTests
{
    [Fact]
    public void ValidFieldsEnableConnectAndRaiseCanConnectChange()
    {
        var viewModel = new RemoteViewerViewModel(new FakeRemoteViewerController());
        var changes = new List<string?>();
        viewModel.PropertyChanged += (_, args) => changes.Add(args.PropertyName);

        viewModel.Host = "192.168.43.20";
        viewModel.Port = "51900";
        viewModel.PairCode = "123456";

        Assert.True(viewModel.CanConnect);
        Assert.Contains(nameof(RemoteViewerViewModel.CanConnect), changes);
    }

    [Fact]
    public async Task InvalidFormShowsValidationWithoutCallingController()
    {
        var controller = new FakeRemoteViewerController();
        var viewModel = new RemoteViewerViewModel(controller)
        {
            Host = "not-an-ip",
            Port = "51900",
            PairCode = "123456",
        };

        var connected = await viewModel.ConnectAsync();

        Assert.False(connected);
        Assert.Contains("IPv4", viewModel.StatusText);
        Assert.Equal(0, controller.ConnectCount);
    }

    [Fact]
    public async Task SuccessfulConnectPassesValidatedSettingsAndUpdatesActions()
    {
        var controller = new FakeRemoteViewerController();
        var viewModel = new RemoteViewerViewModel(controller)
        {
            Host = "192.168.43.20",
            Port = "51900",
            PairCode = "123456",
        };

        var connected = await viewModel.ConnectAsync();

        Assert.True(connected);
        Assert.Equal("192.168.43.20", controller.LastSettings!.Address.ToString());
        Assert.Equal(51900, controller.LastSettings.Port);
        Assert.Equal("123456", controller.LastSettings.PairCode);
        Assert.Equal(1, controller.ConnectCount);
        Assert.False(viewModel.CanConnect);
        Assert.True(viewModel.CanDisconnect);
        Assert.Equal("正在观看", viewModel.StatusText);
    }

    [Fact]
    public async Task DisconnectReturnsActionsToDisconnectedState()
    {
        var controller = new FakeRemoteViewerController();
        var viewModel = new RemoteViewerViewModel(controller)
        {
            Host = "192.168.43.20",
            Port = "51900",
            PairCode = "123456",
        };
        await viewModel.ConnectAsync();

        await viewModel.DisconnectAsync();

        Assert.Equal(1, controller.DisconnectCount);
        Assert.True(viewModel.CanConnect);
        Assert.False(viewModel.CanDisconnect);
        Assert.Equal("未连接", viewModel.StatusText);
    }

    private sealed class FakeRemoteViewerController : IRemoteViewerController
    {
        public event EventHandler? StateChanged;

        public RemoteViewerState State { get; private set; } = RemoteViewerState.Disconnected;

        public string StatusText { get; private set; } = string.Empty;

        public bool IsBusy => State is RemoteViewerState.Pairing
            or RemoteViewerState.Connecting
            or RemoteViewerState.Stopping;

        public bool IsConnected => State == RemoteViewerState.Streaming;

        public int ConnectCount { get; private set; }

        public int DisconnectCount { get; private set; }

        public RemoteConnectionSettings? LastSettings { get; private set; }

        public Task<bool> ConnectAsync(
            RemoteConnectionSettings settings,
            CancellationToken cancellationToken)
        {
            ConnectCount++;
            LastSettings = settings;
            State = RemoteViewerState.Streaming;
            StateChanged?.Invoke(this, EventArgs.Empty);
            return Task.FromResult(true);
        }

        public ValueTask<DecodedFrame> ReadFrameAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult(new DecodedFrame(MemoryPool<byte>.Shared.Rent(4), 1, 1));

        public Task DisconnectAsync(CancellationToken cancellationToken = default)
        {
            DisconnectCount++;
            State = RemoteViewerState.Disconnected;
            StateChanged?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
