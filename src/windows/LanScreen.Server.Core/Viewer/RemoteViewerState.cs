namespace LanScreen.Server.Core.Viewer;

public enum RemoteViewerState
{
    Disconnected,
    Pairing,
    Connecting,
    Streaming,
    Stopping,
    Failed,
}

public interface IRemoteViewerController : IAsyncDisposable
{
    event EventHandler? StateChanged;

    RemoteViewerState State { get; }

    string StatusText { get; }

    bool IsBusy { get; }

    bool IsConnected { get; }

    Task<bool> ConnectAsync(
        RemoteConnectionSettings settings,
        CancellationToken cancellationToken);

    ValueTask<DecodedFrame> ReadFrameAsync(CancellationToken cancellationToken);

    Task DisconnectAsync(CancellationToken cancellationToken = default);
}
