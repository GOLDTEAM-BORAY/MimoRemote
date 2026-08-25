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
    private ConnectAttempt? _connectAttempt;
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

    public Task<bool> ConnectAsync(
        RemoteConnectionSettings settings,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        cancellationToken.ThrowIfCancellationRequested();

        ConnectAttempt attempt;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposeRequested, this);
            if (_state is RemoteViewerState.Pairing
                or RemoteViewerState.Connecting
                or RemoteViewerState.Streaming
                or RemoteViewerState.Stopping
                || _connectAttempt is not null
                || _session is not null)
            {
                return Task.FromResult(false);
            }

            attempt = new ConnectAttempt(
                CancellationTokenSource.CreateLinkedTokenSource(cancellationToken));
            attempt.RunTask = RunConnectAttemptAsync(attempt, settings);
            _connectAttempt = attempt;
            _disconnectTask = null;
            _state = RemoteViewerState.Pairing;
            _statusText = string.Empty;
        }

        attempt.Activation.TrySetResult();
        RaiseStateChanged();
        return attempt.Result.Task;
    }

    private async Task RunConnectAttemptAsync(
        ConnectAttempt attempt,
        RemoteConnectionSettings settings)
    {
        await attempt.Activation.Task.ConfigureAwait(false);
        var connected = false;
        var cancellationTransferred = false;
        try
        {
            RemotePairingResult pairing;
            try
            {
                pairing = await _pairingClient.PairAsync(settings, attempt.Cancellation.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (attempt.Cancellation.IsCancellationRequested)
            {
                return;
            }
            catch
            {
                SetAttemptFailure(attempt, ConnectionFailureStatus);
                return;
            }

            if (attempt.Cancellation.IsCancellationRequested)
            {
                return;
            }

            var effectiveStatus = pairing.Status == RemotePairingStatus.Success
                && string.IsNullOrWhiteSpace(pairing.Token)
                    ? RemotePairingStatus.InvalidResponse
                    : pairing.Status;
            if (effectiveStatus != RemotePairingStatus.Success)
            {
                SetAttemptFailure(attempt, PairingStatusText(effectiveStatus));
                return;
            }

            var frames = new LatestFrameQueue();
            IVideoDecoder decoder;
            try
            {
                decoder = _decoderFactory.Create();
            }
            catch
            {
                await frames.DisposeAsync().ConfigureAwait(false);
                SetAttemptFailure(attempt, DecoderFailureStatus);
                return;
            }

            var session = new Session(this, attempt.Cancellation, frames, decoder);
            if (attempt.Cancellation.IsCancellationRequested)
            {
                await CleanupUnpublishedSessionAsync(session).ConfigureAwait(false);
                return;
            }

            Task streamRun;
            try
            {
                streamRun = _streamClient.RunAsync(
                    settings.StreamUri,
                    pairing.Token!,
                    session.Sink,
                    attempt.Cancellation.Token);
            }
            catch
            {
                await CleanupUnpublishedSessionAsync(session).ConfigureAwait(false);
                SetAttemptFailure(attempt, ConnectionFailureStatus);
                return;
            }

            session.StreamTask = ObserveStreamAsync(
                session,
                streamRun,
                session.Activation.Task);
            var published = false;
            lock (_gate)
            {
                if (ReferenceEquals(_connectAttempt, attempt)
                    && !attempt.Cancellation.IsCancellationRequested
                    && _session is null)
                {
                    _session = session;
                    _state = RemoteViewerState.Connecting;
                    _statusText = string.Empty;
                    published = true;
                    cancellationTransferred = true;
                }
            }

            session.Activation.TrySetResult();
            if (!published)
            {
                await IgnoreFailureAsync(streamRun).ConfigureAwait(false);
                await CleanupUnpublishedSessionAsync(session).ConfigureAwait(false);
                return;
            }

            RaiseStateChanged();
            connected = await session.MetadataReady.Task.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (attempt.Cancellation.IsCancellationRequested)
        {
        }
        catch
        {
            SetAttemptFailure(attempt, ConnectionFailureStatus);
        }
        finally
        {
            FinishConnectAttempt(attempt, connected, cancellationTransferred);
        }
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

    public ValueTask OnMetadataAsync(
        StreamMetadata metadata,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        Session session;
        lock (_gate)
        {
            session = _session
                ?? throw new InvalidOperationException("There is no active viewer session.");
        }

        return OnMetadataAsync(session, metadata, cancellationToken);
    }

    private async ValueTask OnMetadataAsync(
        Session session,
        StreamMetadata metadata,
        CancellationToken cancellationToken)
    {
        await session.Activation.Task.ConfigureAwait(false);
        lock (_gate)
        {
            if (!ReferenceEquals(_session, session)
                || session.Cancellation.IsCancellationRequested)
            {
                return;
            }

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
                RemoteStreamFailure.ProtocolMismatch,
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

    public ValueTask OnPacketAsync(
        VideoPacket packet,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(packet);
        Session session;
        lock (_gate)
        {
            session = _session
                ?? throw new InvalidOperationException("There is no active viewer session.");
        }

        return OnPacketAsync(session, packet, cancellationToken);
    }

    private async ValueTask OnPacketAsync(
        Session session,
        VideoPacket packet,
        CancellationToken cancellationToken)
    {
        await session.Activation.Task.ConfigureAwait(false);
        lock (_gate)
        {
            if (!ReferenceEquals(_session, session)
                || session.Cancellation.IsCancellationRequested)
            {
                return;
            }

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
        ConnectAttempt? attempt;
        Session? session;
        Task cleanupTask;
        TaskCompletionSource activation;
        lock (_gate)
        {
            if (_disconnectTask is { IsCompleted: false })
            {
                cleanupTask = _disconnectTask;
                return cancellationToken.CanBeCanceled
                    ? cleanupTask.WaitAsync(cancellationToken)
                    : cleanupTask;
            }

            attempt = _connectAttempt;
            session = _session;
            if (attempt is null && session is null)
            {
                _state = RemoteViewerState.Disconnected;
                _statusText = string.Empty;
                return Task.CompletedTask;
            }

            _state = RemoteViewerState.Stopping;
            activation = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
            cleanupTask = DisconnectCoreAsync(attempt, session, activation.Task);
            _disconnectTask = cleanupTask;
        }

        TryCancel(attempt?.Cancellation);
        if (session is not null)
        {
            TryCancel(session.Cancellation);
            session.MetadataReady.TrySetResult(false);
        }

        activation.TrySetResult();
        RaiseStateChanged();
        return cancellationToken.CanBeCanceled
            ? cleanupTask.WaitAsync(cancellationToken)
            : cleanupTask;
    }

    private async Task DisconnectCoreAsync(
        ConnectAttempt? attempt,
        Session? session,
        Task activation)
    {
        await activation.ConfigureAwait(false);
        var failures = new List<Exception>();
        if (attempt is not null)
        {
            await CaptureFailureAsync(failures, () => attempt.RunTask).ConfigureAwait(false);
        }

        if (session is not null)
        {
            await CaptureFailureAsync(failures, () => session.StreamTask).ConfigureAwait(false);
            await CaptureFailureAsync(
                    failures,
                    () => session.Decoder.StopAsync(CancellationToken.None))
                .ConfigureAwait(false);
            await CaptureFailureAsync(
                    failures,
                    () => session.Decoder.DisposeAsync().AsTask())
                .ConfigureAwait(false);
            await CaptureFailureAsync(failures, () => session.DecoderCompletionTask)
                .ConfigureAwait(false);
            await CaptureFailureAsync(failures, () => session.Frames.DisposeAsync().AsTask())
                .ConfigureAwait(false);
            CaptureFailure(failures, session.Cancellation.Dispose);
        }

        lock (_gate)
        {
            if (ReferenceEquals(_connectAttempt, attempt))
            {
                _connectAttempt = null;
            }

            if (ReferenceEquals(_session, session))
            {
                _session = null;
            }

            _state = RemoteViewerState.Disconnected;
            _statusText = string.Empty;
        }

        RaiseStateChanged();
        if (failures.Count > 0)
        {
            throw new InvalidOperationException("One or more viewer resources failed to stop.");
        }
    }

    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            _disposeRequested = true;
        }

        await DisconnectAsync().ConfigureAwait(false);
    }

    private async Task ObserveStreamAsync(
        Session session,
        Task streamRun,
        Task activation)
    {
        await activation.ConfigureAwait(false);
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
        var status = exception is RemoteStreamException remoteException
            ? remoteException.Failure switch
            {
                RemoteStreamFailure.ViewerBusy => "上游电脑已有其他设备正在观看",
                RemoteStreamFailure.ProtocolMismatch => "上游协议版本不兼容",
                _ => ConnectionFailureStatus,
            }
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

    private void SetAttemptFailure(ConnectAttempt attempt, string statusText)
    {
        var changed = false;
        lock (_gate)
        {
            if (ReferenceEquals(_connectAttempt, attempt)
                && _state != RemoteViewerState.Stopping)
            {
                _state = RemoteViewerState.Failed;
                _statusText = statusText;
                changed = true;
            }
        }

        if (changed)
        {
            RaiseStateChanged();
        }
    }

    private void RaiseStateChanged() => StateChanged?.Invoke(this, EventArgs.Empty);

    private void FinishConnectAttempt(
        ConnectAttempt attempt,
        bool connected,
        bool cancellationTransferred)
    {
        var changed = false;
        lock (_gate)
        {
            if (ReferenceEquals(_connectAttempt, attempt))
            {
                _connectAttempt = null;
                if (!cancellationTransferred
                    && attempt.Cancellation.IsCancellationRequested
                    && _state != RemoteViewerState.Stopping)
                {
                    _state = RemoteViewerState.Disconnected;
                    _statusText = string.Empty;
                    changed = true;
                }
            }
        }

        if (!cancellationTransferred)
        {
            attempt.Cancellation.Dispose();
        }

        attempt.Result.TrySetResult(connected);
        if (changed)
        {
            RaiseStateChanged();
        }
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

    private static async Task CleanupUnpublishedSessionAsync(Session session)
    {
        TryCancel(session.Cancellation);
        session.MetadataReady.TrySetResult(false);
        session.Activation.TrySetResult();
        await IgnoreFailureAsync(session.Decoder.DisposeAsync().AsTask()).ConfigureAwait(false);
        await IgnoreFailureAsync(session.Frames.DisposeAsync().AsTask()).ConfigureAwait(false);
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

    private static async Task CaptureFailureAsync(
        ICollection<Exception> failures,
        Func<Task> action)
    {
        try
        {
            await action().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            failures.Add(exception);
        }
    }

    private static void CaptureFailure(
        ICollection<Exception> failures,
        Action action)
    {
        try
        {
            action();
        }
        catch (Exception exception)
        {
            failures.Add(exception);
        }
    }

    private static void TryCancel(CancellationTokenSource? cancellation)
    {
        if (cancellation is null)
        {
            return;
        }

        try
        {
            cancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private sealed class Session
    {
        public Session(
            RemoteViewerController owner,
            CancellationTokenSource cancellation,
            LatestFrameQueue frames,
            IVideoDecoder decoder)
        {
            Cancellation = cancellation;
            Frames = frames;
            Decoder = decoder;
            Sink = new SessionSink(owner, this);
        }

        public CancellationTokenSource Cancellation { get; }

        public LatestFrameQueue Frames { get; }

        public IVideoDecoder Decoder { get; }

        public IScreenStreamSink Sink { get; }

        public TaskCompletionSource Activation { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<bool> MetadataReady { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task StreamTask { get; set; } = Task.CompletedTask;

        public Task DecoderCompletionTask { get; set; } = Task.CompletedTask;

        public int Width { get; set; }

        public int Height { get; set; }

        public bool MetadataStarted { get; set; }
    }

    private sealed class ConnectAttempt
    {
        public ConnectAttempt(CancellationTokenSource cancellation)
        {
            Cancellation = cancellation;
        }

        public CancellationTokenSource Cancellation { get; }

        public TaskCompletionSource Activation { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<bool> Result { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task RunTask { get; set; } = Task.CompletedTask;
    }

    private sealed class SessionSink : IScreenStreamSink
    {
        private readonly RemoteViewerController _owner;
        private readonly Session _session;

        public SessionSink(RemoteViewerController owner, Session session)
        {
            _owner = owner;
            _session = session;
        }

        public ValueTask OnMetadataAsync(
            StreamMetadata metadata,
            CancellationToken cancellationToken) =>
            _owner.OnMetadataAsync(_session, metadata, cancellationToken);

        public ValueTask OnPacketAsync(
            VideoPacket packet,
            CancellationToken cancellationToken) =>
            _owner.OnPacketAsync(_session, packet, cancellationToken);
    }
}
