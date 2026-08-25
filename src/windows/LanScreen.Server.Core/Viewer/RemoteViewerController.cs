using LanScreen.Protocol;

namespace LanScreen.Server.Core.Viewer;

public sealed class RemoteViewerController : IRemoteViewerController, IScreenStreamSink
{
    private const string DecoderFailureStatus = "视频解码失败";
    private const string ConnectionFailureStatus =
        "无法连接上游电脑，请检查双方 IP、热点设备隔离和 Windows 专用网络防火墙";

    private readonly IRemotePairingClient _pairingClient;
    private readonly IScreenWebSocketClient _streamClient;
    private readonly IVideoDecoderFactory _decoderFactory;
    private readonly object _gate = new();
    private Session? _session;
    private CancellationTokenSource? _pairingCancellation;
    private Task? _disconnectTask;
    private RemoteViewerState _state = RemoteViewerState.Disconnected;
    private string _statusText = string.Empty;
    private bool _disposeRequested;

    public RemoteViewerController(
        IRemotePairingClient pairingClient,
        IScreenWebSocketClient streamClient,
        IVideoDecoderFactory decoderFactory)
    {
        _pairingClient = pairingClient ?? throw new ArgumentNullException(nameof(pairingClient));
        _streamClient = streamClient ?? throw new ArgumentNullException(nameof(streamClient));
        _decoderFactory = decoderFactory ?? throw new ArgumentNullException(nameof(decoderFactory));
    }

    public event EventHandler? StateChanged;

    public RemoteViewerState State
    {
        get
        {
            lock (_gate)
            {
                return _state;
            }
        }
    }

    public string StatusText
    {
        get
        {
            lock (_gate)
            {
                return _statusText;
            }
        }
    }

    public bool IsBusy => State is RemoteViewerState.Pairing
        or RemoteViewerState.Connecting
        or RemoteViewerState.Stopping;

    public bool IsConnected => State == RemoteViewerState.Streaming;

    public async Task<bool> ConnectAsync(
        RemoteConnectionSettings settings,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        cancellationToken.ThrowIfCancellationRequested();

        CancellationTokenSource pairingCancellation;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposeRequested, this);
            if (_state is RemoteViewerState.Pairing
                or RemoteViewerState.Connecting
                or RemoteViewerState.Streaming
                or RemoteViewerState.Stopping
                || _pairingCancellation is not null
                || _session is not null)
            {
                return false;
            }

            pairingCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _pairingCancellation = pairingCancellation;
            _state = RemoteViewerState.Pairing;
        }

        RaiseStateChanged();
        RemotePairingResult pairing;
        try
        {
            pairing = await _pairingClient.PairAsync(settings, pairingCancellation.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (pairingCancellation.IsCancellationRequested)
        {
            FinishCancelledPairing(pairingCancellation);
            return false;
        }

        if (pairingCancellation.IsCancellationRequested)
        {
            FinishCancelledPairing(pairingCancellation);
            return false;
        }

        var effectiveStatus = pairing.Status == RemotePairingStatus.Success
            && string.IsNullOrWhiteSpace(pairing.Token)
                ? RemotePairingStatus.InvalidResponse
                : pairing.Status;
        if (effectiveStatus != RemotePairingStatus.Success)
        {
            lock (_gate)
            {
                if (ReferenceEquals(_pairingCancellation, pairingCancellation))
                {
                    _pairingCancellation = null;
                }
            }

            pairingCancellation.Dispose();
            SetState(RemoteViewerState.Failed, PairingStatusText(effectiveStatus));
            return false;
        }

        var frames = new LatestFrameQueue();
        IVideoDecoder decoder;
        try
        {
            decoder = _decoderFactory.Create();
        }
        catch
        {
            lock (_gate)
            {
                if (ReferenceEquals(_pairingCancellation, pairingCancellation))
                {
                    _pairingCancellation = null;
                }
            }

            await frames.DisposeAsync().ConfigureAwait(false);
            pairingCancellation.Dispose();
            throw;
        }

        var session = new Session(pairingCancellation, frames, decoder);
        var published = false;
        lock (_gate)
        {
            if (ReferenceEquals(_pairingCancellation, pairingCancellation)
                && !pairingCancellation.IsCancellationRequested)
            {
                _pairingCancellation = null;
                _session = session;
                _disconnectTask = null;
                _state = RemoteViewerState.Connecting;
                published = true;
            }
            else if (ReferenceEquals(_pairingCancellation, pairingCancellation))
            {
                _pairingCancellation = null;
            }
        }

        if (!published)
        {
            await decoder.DisposeAsync().ConfigureAwait(false);
            await frames.DisposeAsync().ConfigureAwait(false);
            pairingCancellation.Dispose();
            return false;
        }

        RaiseStateChanged();
        Task streamRun;
        try
        {
            streamRun = _streamClient.RunAsync(
                settings.StreamUri,
                pairing.Token!,
                this,
                pairingCancellation.Token);
        }
        catch (Exception exception)
        {
            session.StreamTask = Task.FromException(exception);
            session.MetadataReady.TrySetResult(false);
            FailStream(session, exception);
            return false;
        }

        session.StreamTask = ObserveStreamAsync(session, streamRun);
        return await session.MetadataReady.Task.ConfigureAwait(false);
    }

    public ValueTask<DecodedFrame> ReadFrameAsync(CancellationToken cancellationToken)
    {
        LatestFrameQueue queue;
        lock (_gate)
        {
            queue = _session?.Frames
                ?? throw new InvalidOperationException("The remote viewer is not connected.");
        }

        return queue.ReadAsync(cancellationToken);
    }

    public async ValueTask OnMetadataAsync(
        StreamMetadata metadata,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        Session session;
        lock (_gate)
        {
            session = _session
                ?? throw new InvalidOperationException("There is no active viewer session.");
            if (_state != RemoteViewerState.Connecting || session.MetadataStarted)
            {
                throw new RemoteStreamException(
                    RemoteStreamFailure.InvalidMetadata,
                    "Stream metadata can only be accepted once while connecting.");
            }

            session.MetadataStarted = true;
        }

        if (metadata.ProtocolVersion != VideoPacketCodec.CurrentVersion)
        {
            var exception = new RemoteStreamException(
                RemoteStreamFailure.InvalidMetadata,
                $"Unsupported protocol version: {metadata.ProtocolVersion}.");
            FailSession(session, "上游协议版本不兼容");
            throw exception;
        }

        try
        {
            await session.Decoder.StartAsync(metadata, session.Frames, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            FailDecoder(session);
            throw;
        }

        session.DecoderCompletionTask = ObserveDecoderCompletionAsync(session);
        var becameStreaming = false;
        lock (_gate)
        {
            if (ReferenceEquals(_session, session)
                && _state == RemoteViewerState.Connecting
                && !session.Cancellation.IsCancellationRequested)
            {
                session.Width = metadata.Width;
                session.Height = metadata.Height;
                _state = RemoteViewerState.Streaming;
                _statusText = string.Empty;
                becameStreaming = true;
            }
        }

        if (!becameStreaming)
        {
            session.MetadataReady.TrySetResult(false);
            return;
        }

        session.MetadataReady.TrySetResult(true);
        RaiseStateChanged();
    }

    public async ValueTask OnPacketAsync(
        VideoPacket packet,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(packet);
        Session session;
        lock (_gate)
        {
            session = _session
                ?? throw new InvalidOperationException("There is no active viewer session.");
            if (_state != RemoteViewerState.Streaming)
            {
                throw new InvalidOperationException("The remote viewer is not streaming.");
            }
        }

        if (packet.Width != session.Width || packet.Height != session.Height)
        {
            var exception = new RemoteStreamException(
                RemoteStreamFailure.InvalidPacket,
                "Video packet dimensions changed during the stream.");
            FailSession(session, ConnectionFailureStatus);
            throw exception;
        }

        try
        {
            await session.Decoder.WriteAsync(packet.Payload, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            FailDecoder(session);
            throw;
        }
    }

    public Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        Session? session;
        Task cleanupTask;
        TaskCompletionSource? cleanupCompletion = null;
        lock (_gate)
        {
            if (_disconnectTask is { IsCompleted: false })
            {
                cleanupTask = _disconnectTask;
                return cancellationToken.CanBeCanceled
                    ? cleanupTask.WaitAsync(cancellationToken)
                    : cleanupTask;
            }

            session = _session;
            if (session is null)
            {
                _pairingCancellation?.Cancel();
                _state = RemoteViewerState.Disconnected;
                return Task.CompletedTask;
            }

            _state = RemoteViewerState.Stopping;
            cleanupCompletion = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
            cleanupTask = cleanupCompletion.Task;
            _disconnectTask = cleanupTask;
        }

        RaiseStateChanged();
        _ = DisconnectCoreAndSignalAsync(session, cleanupCompletion);
        return cancellationToken.CanBeCanceled
            ? cleanupTask.WaitAsync(cancellationToken)
            : cleanupTask;
    }

    private async Task DisconnectCoreAndSignalAsync(
        Session session,
        TaskCompletionSource completion)
    {
        try
        {
            session.Cancellation.Cancel();
            session.MetadataReady.TrySetResult(false);
            await IgnoreCancellationAsync(session.StreamTask).ConfigureAwait(false);
            await session.Decoder.StopAsync(CancellationToken.None).ConfigureAwait(false);
            await IgnoreFailureAsync(session.DecoderCompletionTask).ConfigureAwait(false);
            await session.Decoder.DisposeAsync().ConfigureAwait(false);
            await session.Frames.DisposeAsync().ConfigureAwait(false);
            session.Cancellation.Dispose();

            lock (_gate)
            {
                if (ReferenceEquals(_session, session))
                {
                    _session = null;
                    _state = RemoteViewerState.Disconnected;
                    _statusText = string.Empty;
                }
            }

            RaiseStateChanged();
            completion.TrySetResult();
        }
        catch (Exception exception)
        {
            completion.TrySetException(exception);
        }
    }

    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_disposeRequested)
            {
                return;
            }

            _disposeRequested = true;
        }

        await DisconnectAsync().ConfigureAwait(false);
    }

    private async Task ObserveStreamAsync(Session session, Task streamRun)
    {
        Exception? failure = null;
        try
        {
            await streamRun.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (session.Cancellation.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            failure = exception;
        }

        if (session.Cancellation.IsCancellationRequested)
        {
            return;
        }

        session.MetadataReady.TrySetResult(false);
        bool wasStreaming;
        lock (_gate)
        {
            if (!ReferenceEquals(_session, session) || _state == RemoteViewerState.Failed)
            {
                return;
            }

            wasStreaming = _state == RemoteViewerState.Streaming;
        }

        if (wasStreaming)
        {
            FailSession(session, "连接已断开");
        }
        else
        {
            FailStream(session, failure);
        }
    }

    private async Task ObserveDecoderCompletionAsync(Session session)
    {
        try
        {
            await session.Decoder.Completion.ConfigureAwait(false);
        }
        catch when (session.Cancellation.IsCancellationRequested)
        {
            return;
        }
        catch
        {
            FailDecoder(session);
            return;
        }

        if (!session.Cancellation.IsCancellationRequested)
        {
            FailDecoder(session);
        }
    }

    private void FailDecoder(Session session)
    {
        FailSession(session, DecoderFailureStatus);
    }

    private void FailStream(Session session, Exception? exception)
    {
        var status = exception is RemoteStreamException
            {
                Failure: RemoteStreamFailure.ViewerBusy,
            }
                ? "上游电脑已有其他设备正在观看"
                : ConnectionFailureStatus;
        FailSession(session, status);
    }

    private void FailSession(Session session, string statusText)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_session, session)
                || _state is RemoteViewerState.Stopping or RemoteViewerState.Disconnected)
            {
                return;
            }

            _state = RemoteViewerState.Failed;
            _statusText = statusText;
        }

        session.MetadataReady.TrySetResult(false);
        session.Cancellation.Cancel();
        RaiseStateChanged();
    }

    private void SetState(RemoteViewerState state, string statusText)
    {
        lock (_gate)
        {
            _state = state;
            _statusText = statusText;
        }

        RaiseStateChanged();
    }

    private void RaiseStateChanged() => StateChanged?.Invoke(this, EventArgs.Empty);

    private void FinishCancelledPairing(CancellationTokenSource cancellation)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_pairingCancellation, cancellation))
            {
                _pairingCancellation = null;
                _state = RemoteViewerState.Disconnected;
                _statusText = string.Empty;
            }
        }

        cancellation.Dispose();
        RaiseStateChanged();
    }

    private static string PairingStatusText(RemotePairingStatus status) => status switch
    {
        RemotePairingStatus.InvalidCode => "配对码错误",
        RemotePairingStatus.RateLimited => "尝试过多，请稍后重试",
        RemotePairingStatus.ConnectionFailed =>
            ConnectionFailureStatus,
        RemotePairingStatus.InvalidResponse => "上游返回了无效配对响应",
        _ => string.Empty,
    };

    private static async Task IgnoreCancellationAsync(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static async Task IgnoreFailureAsync(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch
        {
        }
    }

    private sealed class Session
    {
        public Session(
            CancellationTokenSource cancellation,
            LatestFrameQueue frames,
            IVideoDecoder decoder)
        {
            Cancellation = cancellation;
            Frames = frames;
            Decoder = decoder;
        }

        public CancellationTokenSource Cancellation { get; }

        public LatestFrameQueue Frames { get; }

        public IVideoDecoder Decoder { get; }

        public TaskCompletionSource<bool> MetadataReady { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task StreamTask { get; set; } = Task.CompletedTask;

        public Task DecoderCompletionTask { get; set; } = Task.CompletedTask;

        public int Width { get; set; }

        public int Height { get; set; }

        public bool MetadataStarted { get; set; }
    }
}
