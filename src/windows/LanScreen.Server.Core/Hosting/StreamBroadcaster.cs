using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Text.Json;
using LanScreen.Protocol;
using LanScreen.Server.Core.Video;
using Microsoft.AspNetCore.Http;

namespace LanScreen.Server.Core.Hosting;

public sealed class StreamBroadcaster
{
    private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan HeartbeatTimeout = TimeSpan.FromSeconds(15);
    private const int PendingVideoFrameCapacity = 2;

    private readonly IVideoEncoder _encoder;
    private readonly TimeProvider _timeProvider;
    private int _viewerCount;

    public StreamBroadcaster(IVideoEncoder encoder, StreamSettings settings, TimeProvider timeProvider)
    {
        _encoder = encoder ?? throw new ArgumentNullException(nameof(encoder));
        Settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public StreamSettings Settings { get; }

    public event Action<bool>? ViewerConnectionChanged;

    public bool IsViewerConnected => Volatile.Read(ref _viewerCount) != 0;

    public bool TryAcquireViewer(out IDisposable? lease)
    {
        if (Interlocked.CompareExchange(ref _viewerCount, 1, 0) != 0)
        {
            lease = null;
            return false;
        }

        lease = new ViewerLease(this);
        ViewerConnectionChanged?.Invoke(true);
        return true;
    }

    public async Task AcceptAsync(HttpContext context)
    {
        if (!TryAcquireViewer(out var lease))
        {
            context.Response.StatusCode = StatusCodes.Status409Conflict;
            await context.Response.WriteAsJsonAsync(new { error = "viewer_busy" }).ConfigureAwait(false);
            return;
        }

        using (lease)
        using (var socket = await context.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false))
        using (var sessionCancellation = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted))
        using (var sendGate = new SemaphoreSlim(1, 1))
        {
            var cancellationToken = sessionCancellation.Token;
            var lastPongTicks = new StrongBox<long>(_timeProvider.GetUtcNow().UtcTicks);
            var receiver = ReceiveControlMessagesAsync(socket, lastPongTicks, sessionCancellation);
            var heartbeat = SendHeartbeatsAsync(socket, lastPongTicks, sendGate, sessionCancellation);

            try
            {
                await SendJsonAsync(socket, new
                {
                    type = "metadata",
                    protocolVersion = 1,
                    width = Settings.Width,
                    height = Settings.Height,
                    framesPerSecond = Settings.FramesPerSecond,
                    bitRate = Settings.BitRate,
                    codec = "video/avc",
                }, sendGate, cancellationToken).ConfigureAwait(false);

                var pendingFrames = new RecoverableAccessUnitQueue(PendingVideoFrameCapacity);
                var producer = FillPendingFramesAsync(pendingFrames, cancellationToken);
                var started = false;
                long frameNumber = 0;
                try
                {
                    await foreach (var accessUnit in pendingFrames.ReadAllAsync(cancellationToken).ConfigureAwait(false))
                    {
                        if (!started)
                        {
                            if (!accessUnit.IsKeyFrame || !accessUnit.ContainsCodecConfig)
                            {
                                continue;
                            }

                            started = true;
                        }

                        var flags = VideoPacketFlags.None;
                        if (accessUnit.IsKeyFrame)
                        {
                            flags |= VideoPacketFlags.KeyFrame;
                        }

                        if (accessUnit.ContainsCodecConfig)
                        {
                            flags |= VideoPacketFlags.CodecConfig;
                        }

                        var packet = new VideoPacket(
                            VideoPacketCodec.CurrentVersion,
                            flags,
                            checked((ushort)Settings.Width),
                            checked((ushort)Settings.Height),
                            frameNumber * 1_000_000L / Settings.FramesPerSecond,
                            accessUnit.Data);
                        frameNumber++;
                        await SendBinaryAsync(socket, VideoPacketCodec.Encode(packet), sendGate, cancellationToken)
                            .ConfigureAwait(false);
                    }
                }
                finally
                {
                    sessionCancellation.Cancel();
                    await producer.ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
            catch (WebSocketException)
            {
                sessionCancellation.Cancel();
            }
            finally
            {
                sessionCancellation.Cancel();
                await IgnoreExpectedSessionEndAsync(receiver).ConfigureAwait(false);
                await IgnoreExpectedSessionEndAsync(heartbeat).ConfigureAwait(false);
                if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                {
                    await socket.CloseOutputAsync(
                        WebSocketCloseStatus.NormalClosure,
                        "stream ended",
                        CancellationToken.None).ConfigureAwait(false);
                }
            }
        }
    }

    private async Task FillPendingFramesAsync(
        RecoverableAccessUnitQueue pendingFrames,
        CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var accessUnit in _encoder.EncodeAsync(Settings, cancellationToken).ConfigureAwait(false))
            {
                pendingFrames.TryWrite(accessUnit);
            }

            pendingFrames.Complete();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            pendingFrames.Complete();
        }
        catch (Exception exception)
        {
            pendingFrames.Complete(exception);
        }
    }

    private async Task ReceiveControlMessagesAsync(
        WebSocket socket,
        StrongBox<long> lastPongTicks,
        CancellationTokenSource sessionCancellation)
    {
        var buffer = new byte[1024];
        try
        {
            while (!sessionCancellation.IsCancellationRequested)
            {
                var result = await socket.ReceiveAsync(buffer, sessionCancellation.Token).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    sessionCancellation.Cancel();
                    return;
                }

                if (result.MessageType != WebSocketMessageType.Text || !result.EndOfMessage)
                {
                    continue;
                }

                using var document = JsonDocument.Parse(buffer.AsMemory(0, result.Count));
                if (document.RootElement.TryGetProperty("type", out var type)
                    && string.Equals(type.GetString(), "pong", StringComparison.Ordinal))
                {
                    Interlocked.Exchange(ref lastPongTicks.Value, _timeProvider.GetUtcNow().UtcTicks);
                }
            }
        }
        catch (OperationCanceledException) when (sessionCancellation.IsCancellationRequested)
        {
        }
        catch (WebSocketException)
        {
            sessionCancellation.Cancel();
        }
    }

    private async Task SendHeartbeatsAsync(
        WebSocket socket,
        StrongBox<long> lastPongTicks,
        SemaphoreSlim sendGate,
        CancellationTokenSource sessionCancellation)
    {
        try
        {
            while (!sessionCancellation.IsCancellationRequested)
            {
                await Task.Delay(HeartbeatInterval, _timeProvider, sessionCancellation.Token).ConfigureAwait(false);
                var now = _timeProvider.GetUtcNow();
                var lastPong = new DateTimeOffset(Interlocked.Read(ref lastPongTicks.Value), TimeSpan.Zero);
                if (now - lastPong >= HeartbeatTimeout)
                {
                    sessionCancellation.Cancel();
                    return;
                }

                await SendJsonAsync(
                    socket,
                    new { type = "ping", timestamp = now.ToUnixTimeMilliseconds() },
                    sendGate,
                    sessionCancellation.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (sessionCancellation.IsCancellationRequested)
        {
        }
        catch (WebSocketException)
        {
            sessionCancellation.Cancel();
        }
    }

    private static async Task SendJsonAsync(
        WebSocket socket,
        object value,
        SemaphoreSlim sendGate,
        CancellationToken cancellationToken)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value);
        await SendAsync(socket, bytes, WebSocketMessageType.Text, sendGate, cancellationToken).ConfigureAwait(false);
    }

    private static Task SendBinaryAsync(
        WebSocket socket,
        byte[] bytes,
        SemaphoreSlim sendGate,
        CancellationToken cancellationToken) =>
        SendAsync(socket, bytes, WebSocketMessageType.Binary, sendGate, cancellationToken);

    private static async Task SendAsync(
        WebSocket socket,
        byte[] bytes,
        WebSocketMessageType messageType,
        SemaphoreSlim sendGate,
        CancellationToken cancellationToken)
    {
        await sendGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await socket.SendAsync(bytes, messageType, true, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            sendGate.Release();
        }
    }

    private static async Task IgnoreExpectedSessionEndAsync(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (WebSocketException)
        {
        }
    }

    private void ReleaseViewer()
    {
        Volatile.Write(ref _viewerCount, 0);
        ViewerConnectionChanged?.Invoke(false);
    }

    private sealed class ViewerLease : IDisposable
    {
        private StreamBroadcaster? _owner;

        public ViewerLease(StreamBroadcaster owner)
        {
            _owner = owner;
        }

        public void Dispose()
        {
            Interlocked.Exchange(ref _owner, null)?.ReleaseViewer();
        }
    }
}
