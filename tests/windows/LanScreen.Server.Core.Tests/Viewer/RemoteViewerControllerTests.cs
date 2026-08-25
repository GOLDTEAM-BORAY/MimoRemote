using System.Buffers;
using System.Net;
using LanScreen.Protocol;
using LanScreen.Server.Core.Viewer;

namespace LanScreen.Server.Core.Tests.Viewer;

public sealed class RemoteViewerControllerTests
{
    private static readonly StreamMetadata DefaultMetadata = new(
        ProtocolVersion: 1,
        Width: 1920,
        Height: 1080,
        FramesPerSecond: 15,
        BitRate: 6_000_000,
        Codec: "video/avc");

    private static readonly VideoPacket KeyFramePacket = new(
        Version: 1,
        Flags: VideoPacketFlags.KeyFrame | VideoPacketFlags.CodecConfig,
        Width: 1920,
        Height: 1080,
        PresentationTimeUs: 0,
        Payload: new byte[] { 0, 0, 0, 1 });

    [Fact]
    public async Task ConnectAsyncTransitionsToStreamingAfterMetadata()
    {
        var stream = new FakeStreamClient();
        var decoder = new FakeDecoder();
        await using var controller = CreateController(
            new FakePairingClient(RemotePairingStatus.Success, "token"),
            stream,
            decoder);

        var connect = controller.ConnectAsync(Settings(), CancellationToken.None);
        await stream.DeliverMetadataAsync(DefaultMetadata);

        Assert.True(await connect);
        Assert.Equal(RemoteViewerState.Streaming, controller.State);
        Assert.True(controller.IsConnected);
        Assert.True(decoder.Started);
    }

    [Fact]
    public async Task DecoderWriteFailureMovesViewerToFailed()
    {
        var stream = new FakeStreamClient();
        var decoder = new FakeDecoder { WriteFailure = new IOException("decoder stopped") };
        await using var controller = CreateController(
            new FakePairingClient(RemotePairingStatus.Success, "token"),
            stream,
            decoder);
        var connect = controller.ConnectAsync(Settings(), CancellationToken.None);
        await stream.DeliverMetadataAsync(DefaultMetadata);
        await connect;

        await Assert.ThrowsAsync<IOException>(() =>
            controller.OnPacketAsync(KeyFramePacket, CancellationToken.None).AsTask());

        Assert.Equal(RemoteViewerState.Failed, controller.State);
    }

    [Fact]
    public async Task UnexpectedDecoderExitCancelsViewerSession()
    {
        var stream = new FakeStreamClient();
        var decoder = new FakeDecoder();
        await using var controller = CreateController(
            new FakePairingClient(RemotePairingStatus.Success, "token"),
            stream,
            decoder);
        var failed = WaitForStateAsync(controller, RemoteViewerState.Failed);
        var connect = controller.ConnectAsync(Settings(), CancellationToken.None);
        await stream.DeliverMetadataAsync(DefaultMetadata);
        await connect;

        decoder.FailCompletion(new IOException("decoder exited"));
        await failed.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.True(stream.CancellationObserved);
        Assert.Equal("视频解码失败", controller.StatusText);
    }

    [Fact]
    public async Task DisconnectStopsOnlyViewerResources()
    {
        var decoder = new FakeDecoder();
        var stream = new FakeStreamClient();
        await using var controller = CreateController(
            new FakePairingClient(RemotePairingStatus.Success, "token"),
            stream,
            decoder);
        var connect = controller.ConnectAsync(Settings(), CancellationToken.None);
        await stream.DeliverMetadataAsync(DefaultMetadata);
        await connect;

        await controller.DisconnectAsync();

        Assert.True(decoder.Stopped);
        Assert.True(stream.CancellationObserved);
        Assert.Equal(RemoteViewerState.Disconnected, controller.State);
    }

    [Fact]
    public async Task DisconnectThenConnectCreatesANewSession()
    {
        var stream = new FakeStreamClient();
        await using var controller = CreateControllerWithFactory(
            new FakePairingClient(RemotePairingStatus.Success, "token"),
            stream,
            new SequenceDecoderFactory(new FakeDecoder(), new FakeDecoder()));

        var firstConnect = controller.ConnectAsync(Settings(), CancellationToken.None);
        await stream.DeliverMetadataAsync(DefaultMetadata);
        Assert.True(await firstConnect);
        await controller.DisconnectAsync();

        var secondConnect = controller.ConnectAsync(Settings(), CancellationToken.None);
        await stream.DeliverMetadataAsync(DefaultMetadata);

        Assert.True(await secondConnect);
        Assert.Equal(2, stream.RunCount);
    }

    [Fact]
    public async Task ConcurrentDisconnectCallsCleanUpSessionExactlyOnce()
    {
        var decoder = new FakeDecoder();
        var stream = new FakeStreamClient();
        await using var controller = CreateController(
            new FakePairingClient(RemotePairingStatus.Success, "token"),
            stream,
            decoder);
        var connect = controller.ConnectAsync(Settings(), CancellationToken.None);
        await stream.DeliverMetadataAsync(DefaultMetadata);
        await connect;

        await Task.WhenAll(controller.DisconnectAsync(), controller.DisconnectAsync());

        Assert.Equal(1, decoder.StopCount);
        Assert.Equal(1, decoder.DisposeCount);
        Assert.Equal(RemoteViewerState.Disconnected, controller.State);
    }

    [Theory]
    [InlineData(RemotePairingStatus.InvalidCode, "配对码错误")]
    [InlineData(RemotePairingStatus.RateLimited, "尝试过多，请稍后重试")]
    [InlineData(
        RemotePairingStatus.ConnectionFailed,
        "无法连接上游电脑，请检查双方 IP、热点设备隔离和 Windows 专用网络防火墙")]
    [InlineData(RemotePairingStatus.InvalidResponse, "上游返回了无效配对响应")]
    public async Task PairingFailuresReturnFalseWithStableStatus(
        RemotePairingStatus pairingStatus,
        string expectedStatus)
    {
        await using var controller = CreateController(
            new FakePairingClient(pairingStatus),
            new FakeStreamClient(),
            new FakeDecoder());

        var connected = await controller.ConnectAsync(Settings(), CancellationToken.None);

        Assert.False(connected);
        Assert.Equal(RemoteViewerState.Failed, controller.State);
        Assert.Equal(expectedStatus, controller.StatusText);
    }

    [Fact]
    public async Task DisconnectDuringPairingCancelsAttemptAndLeavesDisconnected()
    {
        var pairing = new BlockingPairingClient();
        await using var controller = CreateController(
            pairing,
            new FakeStreamClient(),
            new FakeDecoder());
        var connect = controller.ConnectAsync(Settings(), CancellationToken.None);
        await pairing.Started;

        var disconnect = controller.DisconnectAsync();
        await pairing.CancellationObserved;
        var returnedBeforePairingStopped = disconnect.IsCompleted;
        pairing.Release(new RemotePairingResult(RemotePairingStatus.ConnectionFailed));

        await disconnect;
        Assert.False(returnedBeforePairingStopped);
        Assert.False(await connect.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal(RemoteViewerState.Disconnected, controller.State);
    }

    [Fact]
    public async Task DisconnectWhileWaitingForMetadataCompletesConnectAsFalse()
    {
        var stream = new FakeStreamClient();
        await using var controller = CreateController(
            new FakePairingClient(RemotePairingStatus.Success, "token"),
            stream,
            new FakeDecoder());
        var connect = controller.ConnectAsync(Settings(), CancellationToken.None);
        await stream.Started;

        await controller.DisconnectAsync();

        Assert.False(await connect.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal(RemoteViewerState.Disconnected, controller.State);
    }

    [Fact]
    public async Task ConnectAsyncRejectsAnotherConnectWhileSessionIsActive()
    {
        var pairing = new FakePairingClient(RemotePairingStatus.Success, "token");
        var stream = new FakeStreamClient();
        await using var controller = CreateController(pairing, stream, new FakeDecoder());
        var firstConnect = controller.ConnectAsync(Settings(), CancellationToken.None);
        await stream.DeliverMetadataAsync(DefaultMetadata);
        Assert.True(await firstConnect);

        Assert.False(await controller.ConnectAsync(Settings(), CancellationToken.None));
        Assert.Equal(1, pairing.CallCount);
        Assert.Equal(1, stream.RunCount);
    }

    [Fact]
    public async Task ViewerBusyStreamFailureUsesDedicatedStatus()
    {
        var stream = new FakeStreamClient
        {
            InitialRunFailure = new RemoteStreamException(
                RemoteStreamFailure.ViewerBusy,
                "conflict"),
        };
        await using var controller = CreateController(
            new FakePairingClient(RemotePairingStatus.Success, "token"),
            stream,
            new FakeDecoder());

        var connected = await controller.ConnectAsync(Settings(), CancellationToken.None);

        Assert.False(connected);
        Assert.Equal(RemoteViewerState.Failed, controller.State);
        Assert.Equal("上游电脑已有其他设备正在观看", controller.StatusText);
    }

    [Fact]
    public async Task ProtocolMismatchStreamFailureUsesProtocolStatus()
    {
        var stream = new FakeStreamClient
        {
            InitialRunFailure = new RemoteStreamException(
                RemoteStreamFailure.ProtocolMismatch,
                "protocol mismatch"),
        };
        await using var controller = CreateController(
            new FakePairingClient(RemotePairingStatus.Success, "token"),
            stream,
            new FakeDecoder());

        Assert.False(await controller.ConnectAsync(Settings(), CancellationToken.None));
        Assert.Equal(RemoteViewerState.Failed, controller.State);
        Assert.Equal("上游协议版本不兼容", controller.StatusText);
    }

    [Fact]
    public async Task GenericStreamFailureUsesConnectionGuidance()
    {
        var stream = new FakeStreamClient
        {
            InitialRunFailure = new RemoteStreamException(
                RemoteStreamFailure.ConnectionFailed,
                "token 123456 must not leak"),
        };
        await using var controller = CreateController(
            new FakePairingClient(RemotePairingStatus.Success, "session-secret"),
            stream,
            new FakeDecoder());

        var connected = await controller.ConnectAsync(Settings(), CancellationToken.None);

        Assert.False(connected);
        Assert.Equal(
            "无法连接上游电脑，请检查双方 IP、热点设备隔离和 Windows 专用网络防火墙",
            controller.StatusText);
        Assert.DoesNotContain("session-secret", controller.StatusText);
        Assert.DoesNotContain("123456", controller.StatusText);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StreamEndAfterStreamingMovesToFailedWithoutRetry(bool faults)
    {
        var stream = new FakeStreamClient();
        await using var controller = CreateController(
            new FakePairingClient(RemotePairingStatus.Success, "token"),
            stream,
            new FakeDecoder());
        var disconnected = WaitForStateAsync(controller, RemoteViewerState.Failed);
        var connect = controller.ConnectAsync(Settings(), CancellationToken.None);
        await stream.DeliverMetadataAsync(DefaultMetadata);
        Assert.True(await connect);

        if (faults)
        {
            stream.FailRun(new IOException("socket closed"));
        }
        else
        {
            stream.CompleteRun();
        }

        await disconnected.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal("连接已断开", controller.StatusText);
        Assert.Equal(1, stream.RunCount);
    }

    [Fact]
    public async Task UnsupportedMetadataProtocolFailsBeforeDecoderStarts()
    {
        var stream = new FakeStreamClient();
        var decoder = new FakeDecoder();
        await using var controller = CreateController(
            new FakePairingClient(RemotePairingStatus.Success, "token"),
            stream,
            decoder);
        var connect = controller.ConnectAsync(Settings(), CancellationToken.None);
        var incompatible = DefaultMetadata with { ProtocolVersion = 2 };

        var error = await Assert.ThrowsAsync<RemoteStreamException>(() =>
            stream.DeliverMetadataAsync(incompatible));

        Assert.Equal(RemoteStreamFailure.ProtocolMismatch, error.Failure);
        Assert.False(await connect);
        Assert.False(decoder.Started);
        Assert.Equal("上游协议版本不兼容", controller.StatusText);
    }

    [Fact]
    public async Task PacketDimensionChangeFailsWithoutWritingPayload()
    {
        var stream = new FakeStreamClient();
        var decoder = new FakeDecoder();
        await using var controller = CreateController(
            new FakePairingClient(RemotePairingStatus.Success, "token"),
            stream,
            decoder);
        var connect = controller.ConnectAsync(Settings(), CancellationToken.None);
        await stream.DeliverMetadataAsync(DefaultMetadata);
        await connect;
        var changedDimensions = KeyFramePacket with { Width = 1280 };

        var error = await Assert.ThrowsAsync<RemoteStreamException>(() =>
            controller.OnPacketAsync(changedDimensions, CancellationToken.None).AsTask());

        Assert.Equal(RemoteStreamFailure.InvalidPacket, error.Failure);
        Assert.Equal(0, decoder.WriteCount);
        Assert.Equal(RemoteViewerState.Failed, controller.State);
    }

    [Fact]
    public async Task PacketWritesOnlyH264PayloadToDecoder()
    {
        var stream = new FakeStreamClient();
        var decoder = new FakeDecoder();
        await using var controller = CreateController(
            new FakePairingClient(RemotePairingStatus.Success, "token"),
            stream,
            decoder);
        var connect = controller.ConnectAsync(Settings(), CancellationToken.None);
        await stream.DeliverMetadataAsync(DefaultMetadata);
        await connect;

        await controller.OnPacketAsync(KeyFramePacket, CancellationToken.None);

        Assert.Equal(new byte[] { 0, 0, 0, 1 }, decoder.LastWrite);
    }

    [Fact]
    public async Task DecoderStartFailureReturnsFalseWithDecoderStatus()
    {
        var stream = new FakeStreamClient();
        var decoder = new FakeDecoder { StartFailure = new IOException("cannot start") };
        await using var controller = CreateController(
            new FakePairingClient(RemotePairingStatus.Success, "token"),
            stream,
            decoder);
        var connect = controller.ConnectAsync(Settings(), CancellationToken.None);

        await Assert.ThrowsAsync<IOException>(() => stream.DeliverMetadataAsync(DefaultMetadata));

        Assert.False(await connect);
        Assert.Equal(RemoteViewerState.Failed, controller.State);
        Assert.Equal("视频解码失败", controller.StatusText);
    }

    [Fact]
    public async Task DecoderFailureDuringMetadataMakesConnectReturnFalse()
    {
        var stream = new FakeStreamClient();
        var decoder = new FakeDecoder
        {
            CompletionFailureOnStart = new IOException("decoder exited during start"),
        };
        await using var controller = CreateController(
            new FakePairingClient(RemotePairingStatus.Success, "token"),
            stream,
            decoder);
        var connect = controller.ConnectAsync(Settings(), CancellationToken.None);

        await stream.DeliverMetadataAsync(DefaultMetadata);

        Assert.False(await connect.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal(RemoteViewerState.Failed, controller.State);
        Assert.Equal("视频解码失败", controller.StatusText);
    }

    [Fact]
    public async Task DisconnectDuringDecoderFactoryCreationDisposesUnpublishedResources()
    {
        var decoder = new FakeDecoder();
        var factory = new BlockingDecoderFactory(decoder);
        var stream = new FakeStreamClient();
        await using var controller = CreateControllerWithFactory(
            new FakePairingClient(RemotePairingStatus.Success, "token"),
            stream,
            factory);
        var connect = Task.Run(() => controller.ConnectAsync(Settings(), CancellationToken.None));
        await factory.Entered;

        var disconnect = controller.DisconnectAsync();
        var returnedBeforeFactoryStopped = disconnect.IsCompleted;
        factory.Release();

        await disconnect.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(returnedBeforeFactoryStopped);
        Assert.False(await connect.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal(1, decoder.DisposeCount);
        Assert.Equal(0, stream.RunCount);
        Assert.Equal(RemoteViewerState.Disconnected, controller.State);
    }

    [Fact]
    public async Task ReadFrameUsesCurrentSessionsFreshQueue()
    {
        var firstDecoder = new FakeDecoder();
        var secondDecoder = new FakeDecoder();
        var stream = new FakeStreamClient();
        await using var controller = CreateControllerWithFactory(
            new FakePairingClient(RemotePairingStatus.Success, "token"),
            stream,
            new SequenceDecoderFactory(firstDecoder, secondDecoder));
        var firstConnect = controller.ConnectAsync(Settings(), CancellationToken.None);
        await stream.DeliverMetadataAsync(DefaultMetadata);
        await firstConnect;
        using var firstFrame = new DecodedFrame(MemoryPool<byte>.Shared.Rent(4), 1, 1);
        Assert.True(firstDecoder.DeliverFrame(firstFrame));
        Assert.Same(firstFrame, await controller.ReadFrameAsync(CancellationToken.None));
        await controller.DisconnectAsync();

        var secondConnect = controller.ConnectAsync(Settings(), CancellationToken.None);
        await stream.DeliverMetadataAsync(DefaultMetadata);
        await secondConnect;
        using var secondFrame = new DecodedFrame(MemoryPool<byte>.Shared.Rent(4), 1, 1);
        Assert.True(secondDecoder.DeliverFrame(secondFrame));

        Assert.Same(secondFrame, await controller.ReadFrameAsync(CancellationToken.None));
    }

    [Fact]
    public async Task DisconnectWaitsForStreamLaunchWindowBeforeReturning()
    {
        var stream = new BlockingLaunchStreamClient();
        var decoder = new FakeDecoder();
        await using var controller = CreateController(
            new FakePairingClient(RemotePairingStatus.Success, "token"),
            stream,
            decoder);
        var connect = Task.Run(() => controller.ConnectAsync(Settings(), CancellationToken.None));
        await stream.LaunchEntered;

        var disconnect = controller.DisconnectAsync();

        var returnedBeforeLaunchStopped = disconnect.IsCompleted;
        stream.ReleaseLaunch();
        await disconnect.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(returnedBeforeLaunchStopped);
        Assert.False(await connect.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.True(stream.CancellationObserved);
        Assert.Equal(1, decoder.DisposeCount);
        Assert.Equal(RemoteViewerState.Disconnected, controller.State);
    }

    [Fact]
    public async Task StaleMetadataFromPreviousSessionCannotStartNewDecoder()
    {
        var firstDecoder = new FakeDecoder();
        var secondDecoder = new FakeDecoder();
        var stream = new FakeStreamClient();
        await using var controller = CreateControllerWithFactory(
            new FakePairingClient(RemotePairingStatus.Success, "token"),
            stream,
            new SequenceDecoderFactory(firstDecoder, secondDecoder));
        var firstConnect = controller.ConnectAsync(Settings(), CancellationToken.None);
        await stream.DeliverMetadataAsync(DefaultMetadata);
        await firstConnect;
        await controller.DisconnectAsync();
        var secondConnect = controller.ConnectAsync(Settings(), CancellationToken.None);
        await stream.WaitForRunAsync(2);

        await stream.DeliverMetadataForRunAsync(0, DefaultMetadata);

        Assert.False(secondDecoder.Started);
        await stream.DeliverMetadataForRunAsync(1, DefaultMetadata);
        Assert.True(await secondConnect);
    }

    [Fact]
    public async Task StalePacketFromPreviousSessionCannotWriteNewDecoder()
    {
        var firstDecoder = new FakeDecoder();
        var secondDecoder = new FakeDecoder();
        var stream = new FakeStreamClient();
        await using var controller = CreateControllerWithFactory(
            new FakePairingClient(RemotePairingStatus.Success, "token"),
            stream,
            new SequenceDecoderFactory(firstDecoder, secondDecoder));
        var firstConnect = controller.ConnectAsync(Settings(), CancellationToken.None);
        await stream.DeliverMetadataAsync(DefaultMetadata);
        await firstConnect;
        await controller.DisconnectAsync();
        var secondConnect = controller.ConnectAsync(Settings(), CancellationToken.None);
        await stream.DeliverMetadataAsync(DefaultMetadata);
        await secondConnect;

        await stream.DeliverPacketForRunAsync(0, KeyFramePacket);

        Assert.Equal(0, secondDecoder.WriteCount);
        await stream.DeliverPacketForRunAsync(1, KeyFramePacket);
        Assert.Equal(1, secondDecoder.WriteCount);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task CleanupFailureStillDisposesResourcesAndAllowsReconnect(
        bool stopFails,
        bool disposeFails)
    {
        var firstDecoder = new FakeDecoder
        {
            StopFailure = stopFails ? new IOException("stop secret 123456") : null,
            DisposeFailure = disposeFails ? new IOException("dispose secret token") : null,
        };
        var secondDecoder = new FakeDecoder();
        var stream = new FakeStreamClient();
        await using var controller = CreateControllerWithFactory(
            new FakePairingClient(RemotePairingStatus.Success, "token"),
            stream,
            new SequenceDecoderFactory(firstDecoder, secondDecoder));
        var firstConnect = controller.ConnectAsync(Settings(), CancellationToken.None);
        await stream.DeliverMetadataAsync(DefaultMetadata);
        await firstConnect;

        var cleanupError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            controller.DisconnectAsync());

        Assert.Equal("One or more viewer resources failed to stop.", cleanupError.Message);
        Assert.DoesNotContain("123456", cleanupError.Message);
        Assert.DoesNotContain("token", cleanupError.Message);
        Assert.Equal(1, firstDecoder.DisposeCount);
        Assert.Equal(RemoteViewerState.Disconnected, controller.State);
        var secondConnect = controller.ConnectAsync(Settings(), CancellationToken.None);
        await stream.DeliverMetadataAsync(DefaultMetadata);
        Assert.True(await secondConnect);
    }

    [Fact]
    public async Task ThrowingPairingClientFailsCleanlyAndAllowsReconnect()
    {
        var pairing = new SequencePairingClient(
            new HttpRequestException("pair code 123456 leaked"),
            new RemotePairingResult(RemotePairingStatus.Success, "token"));
        var stream = new FakeStreamClient();
        await using var controller = CreateController(pairing, stream, new FakeDecoder());

        Assert.False(await controller.ConnectAsync(Settings(), CancellationToken.None));
        Assert.Equal(RemoteViewerState.Failed, controller.State);
        Assert.Equal(
            "无法连接上游电脑，请检查双方 IP、热点设备隔离和 Windows 专用网络防火墙",
            controller.StatusText);

        var reconnect = controller.ConnectAsync(Settings(), CancellationToken.None);
        await stream.DeliverMetadataAsync(DefaultMetadata);
        Assert.True(await reconnect);
    }

    [Fact]
    public async Task ThrowingDecoderFactoryFailsCleanlyAndAllowsReconnect()
    {
        var decoder = new FakeDecoder();
        var factory = new ThrowOnceDecoderFactory(
            new IOException("factory token 123456 leaked"),
            decoder);
        var stream = new FakeStreamClient();
        await using var controller = CreateControllerWithFactory(
            new FakePairingClient(RemotePairingStatus.Success, "token"),
            stream,
            factory);

        Assert.False(await controller.ConnectAsync(Settings(), CancellationToken.None));
        Assert.Equal(RemoteViewerState.Failed, controller.State);
        Assert.Equal("视频解码失败", controller.StatusText);

        var reconnect = controller.ConnectAsync(Settings(), CancellationToken.None);
        await stream.DeliverMetadataAsync(DefaultMetadata);
        Assert.True(await reconnect);
    }

    private static RemoteConnectionSettings Settings() =>
        RemoteConnectionSettings.Validate("192.168.43.20", "51900", "123456").Settings!;

    private static RemoteViewerController CreateController(
        IRemotePairingClient pairingClient,
        IScreenWebSocketClient streamClient,
        FakeDecoder decoder) =>
        CreateControllerWithFactory(
            pairingClient,
            streamClient,
            new SequenceDecoderFactory(decoder));

    private static RemoteViewerController CreateControllerWithFactory(
        IRemotePairingClient pairingClient,
        IScreenWebSocketClient streamClient,
        IVideoDecoderFactory decoderFactory) =>
        new(pairingClient, streamClient, decoderFactory);

    private static Task WaitForStateAsync(
        RemoteViewerController controller,
        RemoteViewerState expectedState)
    {
        if (controller.State == expectedState)
        {
            return Task.CompletedTask;
        }

        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler? handler = null;
        handler = (_, _) =>
        {
            if (controller.State != expectedState)
            {
                return;
            }

            controller.StateChanged -= handler;
            completion.TrySetResult();
        };
        controller.StateChanged += handler;
        return completion.Task;
    }

    private sealed class FakePairingClient : IRemotePairingClient
    {
        private readonly RemotePairingResult _result;

        public FakePairingClient(RemotePairingStatus status, string? token = null)
        {
            _result = new RemotePairingResult(status, token);
        }

        public int CallCount { get; private set; }

        public Task<RemotePairingResult> PairAsync(
            RemoteConnectionSettings settings,
            CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(_result);
        }
    }

    private sealed class BlockingPairingClient : IRemotePairingClient
    {
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _cancellationObserved =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<RemotePairingResult> _result =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Started => _started.Task;

        public Task CancellationObserved => _cancellationObserved.Task;

        public async Task<RemotePairingResult> PairAsync(
            RemoteConnectionSettings settings,
            CancellationToken cancellationToken)
        {
            _started.TrySetResult();
            using var registration = cancellationToken.Register(() => _cancellationObserved.TrySetResult());
            return await _result.Task;
        }

        public void Release(RemotePairingResult result) => _result.TrySetResult(result);
    }

    private sealed class FakeStreamClient : IScreenWebSocketClient
    {
        private readonly SemaphoreSlim _started = new(0);
        private readonly object _gate = new();
        private readonly List<StreamRun> _runs = [];
        private IScreenStreamSink? _sink;
        private CancellationToken _cancellationToken;
        private TaskCompletionSource? _runCompletion;

        public Exception? InitialRunFailure { get; init; }

        public Task Started => _started.CurrentCount > 0
            ? Task.CompletedTask
            : WaitForStartAsync();

        public bool CancellationObserved => _cancellationToken.IsCancellationRequested;

        public int RunCount { get; private set; }

        public async Task RunAsync(
            Uri streamUri,
            string token,
            IScreenStreamSink sink,
            CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                _sink = sink;
                _cancellationToken = cancellationToken;
                _runCompletion = new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                _runs.Add(new StreamRun(sink, cancellationToken, _runCompletion));
                RunCount++;
            }

            _started.Release();
            try
            {
                if (InitialRunFailure is not null)
                {
                    throw InitialRunFailure;
                }

                await _runCompletion.Task.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
        }

        public async Task DeliverMetadataAsync(StreamMetadata metadata)
        {
            await _started.WaitAsync();
            IScreenStreamSink sink;
            CancellationToken cancellationToken;
            lock (_gate)
            {
                sink = _sink!;
                cancellationToken = _cancellationToken;
            }

            await sink.OnMetadataAsync(metadata, cancellationToken);
        }

        public Task DeliverMetadataForRunAsync(int runIndex, StreamMetadata metadata)
        {
            StreamRun run;
            lock (_gate)
            {
                run = _runs[runIndex];
            }

            return run.Sink.OnMetadataAsync(metadata, run.CancellationToken).AsTask();
        }

        public Task DeliverPacketForRunAsync(int runIndex, VideoPacket packet)
        {
            StreamRun run;
            lock (_gate)
            {
                run = _runs[runIndex];
            }

            return run.Sink.OnPacketAsync(packet, run.CancellationToken).AsTask();
        }

        public async Task WaitForRunAsync(int expectedCount)
        {
            while (true)
            {
                lock (_gate)
                {
                    if (_runs.Count >= expectedCount)
                    {
                        return;
                    }
                }

                await _started.WaitAsync();
                _started.Release();
                await Task.Yield();
            }
        }

        public void CompleteRun()
        {
            lock (_gate)
            {
                _runCompletion!.TrySetResult();
            }
        }

        public void FailRun(Exception exception)
        {
            lock (_gate)
            {
                _runCompletion!.TrySetException(exception);
            }
        }

        private async Task WaitForStartAsync()
        {
            await _started.WaitAsync();
            _started.Release();
        }

        private sealed record StreamRun(
            IScreenStreamSink Sink,
            CancellationToken CancellationToken,
            TaskCompletionSource Completion);
    }

    private sealed class BlockingLaunchStreamClient : IScreenWebSocketClient
    {
        private readonly TaskCompletionSource _launchEntered =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ManualResetEventSlim _releaseLaunch = new();

        public Task LaunchEntered => _launchEntered.Task;

        public bool CancellationObserved { get; private set; }

        public Task RunAsync(
            Uri streamUri,
            string token,
            IScreenStreamSink sink,
            CancellationToken cancellationToken)
        {
            cancellationToken.Register(() => CancellationObserved = true);
            _launchEntered.TrySetResult();
            _releaseLaunch.Wait();
            return Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }

        public void ReleaseLaunch() => _releaseLaunch.Set();
    }

    private sealed class FakeDecoder : IVideoDecoder
    {
        private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Completion => _completion.Task;

        public bool Started { get; private set; }

        public bool Stopped { get; private set; }

        public int StopCount { get; private set; }

        public int DisposeCount { get; private set; }

        public Exception? WriteFailure { get; init; }

        public Exception? StartFailure { get; init; }

        public Exception? CompletionFailureOnStart { get; init; }

        public Exception? StopFailure { get; init; }

        public Exception? DisposeFailure { get; init; }

        public int WriteCount { get; private set; }

        public byte[]? LastWrite { get; private set; }

        private IDecodedFrameSink? FrameSink { get; set; }

        public Task StartAsync(
            StreamMetadata metadata,
            IDecodedFrameSink sink,
            CancellationToken cancellationToken)
        {
            Started = true;
            FrameSink = sink;
            if (StartFailure is not null)
            {
                return Task.FromException(StartFailure);
            }

            if (CompletionFailureOnStart is not null)
            {
                _completion.TrySetException(CompletionFailureOnStart);
            }

            return Task.CompletedTask;
        }

        public ValueTask WriteAsync(
            ReadOnlyMemory<byte> h264,
            CancellationToken cancellationToken)
        {
            WriteCount++;
            LastWrite = h264.ToArray();
            return WriteFailure is null
                ? ValueTask.CompletedTask
                : ValueTask.FromException(WriteFailure);
        }

        public Task StopAsync(CancellationToken cancellationToken = default)
        {
            Stopped = true;
            StopCount++;
            _completion.TrySetResult();
            return StopFailure is null
                ? Task.CompletedTask
                : Task.FromException(StopFailure);
        }

        public ValueTask DisposeAsync()
        {
            DisposeCount++;
            _completion.TrySetResult();
            return DisposeFailure is null
                ? ValueTask.CompletedTask
                : ValueTask.FromException(DisposeFailure);
        }

        public void FailCompletion(Exception exception) =>
            _completion.TrySetException(exception);

        public bool DeliverFrame(DecodedFrame frame) => FrameSink!.TryWrite(frame);
    }

    private sealed class SequenceDecoderFactory : IVideoDecoderFactory
    {
        private readonly Queue<IVideoDecoder> _decoders;

        public SequenceDecoderFactory(params IVideoDecoder[] decoders)
        {
            _decoders = new Queue<IVideoDecoder>(decoders);
        }

        public IVideoDecoder Create() =>
            _decoders.Count > 0
                ? _decoders.Dequeue()
                : throw new InvalidOperationException("No fake decoder remains.");
    }

    private sealed class BlockingDecoderFactory : IVideoDecoderFactory
    {
        private readonly FakeDecoder _decoder;
        private readonly TaskCompletionSource _entered =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ManualResetEventSlim _release = new();

        public BlockingDecoderFactory(FakeDecoder decoder)
        {
            _decoder = decoder;
        }

        public Task Entered => _entered.Task;

        public IVideoDecoder Create()
        {
            _entered.TrySetResult();
            _release.Wait();
            return _decoder;
        }

        public void Release() => _release.Set();
    }

    private sealed class SequencePairingClient : IRemotePairingClient
    {
        private readonly Queue<object> _results;

        public SequencePairingClient(params object[] results)
        {
            _results = new Queue<object>(results);
        }

        public Task<RemotePairingResult> PairAsync(
            RemoteConnectionSettings settings,
            CancellationToken cancellationToken)
        {
            var result = _results.Dequeue();
            return result is Exception exception
                ? Task.FromException<RemotePairingResult>(exception)
                : Task.FromResult((RemotePairingResult)result);
        }
    }

    private sealed class ThrowOnceDecoderFactory : IVideoDecoderFactory
    {
        private readonly Exception _exception;
        private readonly IVideoDecoder _decoder;
        private bool _thrown;

        public ThrowOnceDecoderFactory(Exception exception, IVideoDecoder decoder)
        {
            _exception = exception;
            _decoder = decoder;
        }

        public IVideoDecoder Create()
        {
            if (!_thrown)
            {
                _thrown = true;
                throw _exception;
            }

            return _decoder;
        }
    }
}
