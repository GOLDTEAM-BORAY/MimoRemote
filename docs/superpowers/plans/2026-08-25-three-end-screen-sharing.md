# BorayMstsc Three-End Screen Sharing Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (- [ ]) syntax for tracking.

**Goal:** Extend BorayMstsc.exe so one Windows instance can watch one upstream Windows screen while independently sharing its own primary screen to one downstream Android device.

**Architecture:** Keep the existing ASP.NET Core/WebSocket/H.264 broadcaster unchanged and add an independent Windows viewer pipeline that reuses POST /api/pair, GET /stream, and the LSC1 packet codec. The viewer sends H.264 access units to a separate FFmpeg decoder process, keeps one pooled latest BGRA frame, and presents it in a resizable WPF ViewerWindow. The upstream viewer and downstream broadcaster have separate controllers, cancellation scopes, status, and FFmpeg processes.

**Tech Stack:** C# 12, .NET 8, WPF, ASP.NET Core Kestrel, ClientWebSocket, FFmpeg H.264/rawvideo, xUnit, PowerShell, Kotlin Android client unchanged.

## Global Constraints

- A and B run Windows 10/11 x64 and the same BorayMstsc.exe.
- C runs Android 8.0 API 26 or later.
- A, B, and C connect to the same trusted WPA2/WPA3 phone hotspot.
- Each Windows instance watches at most one upstream Windows sender and serves at most one downstream viewer.
- Capture only the Windows primary display.
- Both links remain view-only video with no audio, remote input, recording, file transfer, clipboard synchronization, public-network traversal, or cloud relay.
- Each link defaults to 1920 x 1080, 15 FPS, and approximately 6 Mbps.
- Do not modify adapters, routes, DNS, proxy, VPN, hotspot, Internet Connection Sharing, or Windows firewall configuration.
- Register only the current Windows user for logon startup; never configure Windows auto-login or claim pre-login desktop capture.
- Start minimized only in `--autostart` mode, keep the tray icon and Task Manager process visible, and do not evade monitoring or security tools.
- Persist the six-digit pairing code with Windows DPAPI CurrentUser protection at `%LOCALAPPDATA%\BorayMstsc\pair-code.dat`; never log the plaintext.
- Keep one BorayMstsc instance per interactive user session and restore the window with tray double-click or `Ctrl+Alt+B`.
- Keep Android applicationId com.boray.lanscreen and keep protocol version 1 compatible with the existing Android APK.
- Never log a full pairing code, bearer token, H.264 payload, decoded frame, or screenshot.
- Use test-driven development: every production behavior begins with a failing automated test.
- Preserve unrelated user changes and commit each completed task separately.
- Push the reviewed source to a new branch in `https://github.com/GOLDTEAM-BORAY/MimoRemote.git`; do not force-push or overwrite remote `main`.

---

### Task 1: Upstream Connection Settings and Pairing Client

**Files:**
- Create: src/windows/LanScreen.Server.Core/Viewer/RemoteConnectionSettings.cs
- Create: src/windows/LanScreen.Server.Core/Viewer/RemotePairingResult.cs
- Create: src/windows/LanScreen.Server.Core/Viewer/IRemotePairingClient.cs
- Create: src/windows/LanScreen.Server.Core/Viewer/RemotePairingClient.cs
- Create: tests/windows/LanScreen.Server.Core.Tests/Viewer/RemoteConnectionSettingsTests.cs
- Create: tests/windows/LanScreen.Server.Core.Tests/Viewer/RemotePairingClientTests.cs

**Interfaces:**
- Consumes: LanAddressProvider.IsUsable(IPAddress), PairRequest, PairResponse.
- Produces:

~~~csharp
public sealed record RemoteConnectionSettings(IPAddress Address, int Port, string PairCode)
{
    public Uri PairUri { get; }
    public Uri StreamUri { get; }
    public static RemoteConnectionValidation Validate(string host, string port, string pairCode);
}

public sealed record RemoteConnectionValidation(
    RemoteConnectionSettings? Settings,
    string? ErrorMessage)
{
    public bool IsValid => Settings is not null;
}

public enum RemotePairingStatus
{
    Success,
    InvalidCode,
    RateLimited,
    ConnectionFailed,
    InvalidResponse,
}

public sealed record RemotePairingResult(
    RemotePairingStatus Status,
    string? Token = null,
    DateTimeOffset? RetryAfter = null,
    string? Diagnostic = null);

public interface IRemotePairingClient
{
    Task<RemotePairingResult> PairAsync(
        RemoteConnectionSettings settings,
        CancellationToken cancellationToken);
}
~~~

- [ ] **Step 1: Write failing connection validation tests**

~~~csharp
[Theory]
[InlineData("", "51900", "123456", "请输入上游电脑 IPv4")]
[InlineData("192.168.43.20", "0", "123456", "端口必须在 1 到 65535 之间")]
[InlineData("192.168.43.20", "51900", "12345", "配对码必须是 6 位数字")]
public void ValidateRejectsInvalidInput(
    string host,
    string port,
    string code,
    string expectedMessage)
{
    var result = RemoteConnectionSettings.Validate(host, port, code);

    Assert.False(result.IsValid);
    Assert.Equal(expectedMessage, result.ErrorMessage);
}

[Fact]
public void ValidateBuildsHttpAndWebSocketUris()
{
    var result = RemoteConnectionSettings.Validate("192.168.43.20", "51900", "123456");

    Assert.Equal("http://192.168.43.20:51900/api/pair", result.Settings!.PairUri.AbsoluteUri);
    Assert.Equal("ws://192.168.43.20:51900/stream", result.Settings.StreamUri.AbsoluteUri);
}
~~~

Test helpers in RemotePairingClientTests:

~~~csharp
private static RemoteConnectionSettings Settings() =>
    RemoteConnectionSettings.Validate("192.168.43.20", "51900", "123456").Settings!;

private sealed class RecordingHttpMessageHandler : HttpMessageHandler
{
    public RecordingHttpMessageHandler(HttpStatusCode statusCode, string content);
    public Uri? RequestUri { get; private set; }
    public string? CapturedAuthorization { get; private set; }
    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken);
}
~~~

SendAsync captures request.RequestUri and request.Headers.Authorization without capturing request content, then returns the constructor status and UTF-8 application/json content.

- [ ] **Step 2: Run validation tests and verify the red state**

Run:

~~~powershell
dotnet test tests/windows/LanScreen.Server.Core.Tests/LanScreen.Server.Core.Tests.csproj --filter "FullyQualifiedName~RemoteConnectionSettingsTests"
~~~

Expected: FAIL because RemoteConnectionSettings does not exist.

- [ ] **Step 3: Implement strict private IPv4, port, and pairing-code validation**

Use IPAddress.TryParse, require AddressFamily.InterNetwork, require LanAddressProvider.IsUsable, parse the port with invariant integer rules, and require exactly six ASCII digits. Build PairUri with scheme http and StreamUri with scheme ws.

- [ ] **Step 4: Write failing pairing response tests**

Use a RecordingHttpMessageHandler so tests do not open the network:

~~~csharp
[Fact]
public async Task PairAsyncMapsSuccessfulToken()
{
    var handler = new RecordingHttpMessageHandler(
        HttpStatusCode.OK,
        """{"token":"session-token"}""");
    var client = new RemotePairingClient(new HttpClient(handler));

    var result = await client.PairAsync(Settings(), CancellationToken.None);

    Assert.Equal(RemotePairingStatus.Success, result.Status);
    Assert.Equal("session-token", result.Token);
    Assert.Equal("/api/pair", handler.RequestUri!.AbsolutePath);
    Assert.DoesNotContain("123456", handler.CapturedAuthorization ?? string.Empty);
}

[Theory]
[InlineData(HttpStatusCode.Unauthorized, RemotePairingStatus.InvalidCode)]
[InlineData(HttpStatusCode.TooManyRequests, RemotePairingStatus.RateLimited)]
public async Task PairAsyncMapsExpectedHttpFailures(
    HttpStatusCode statusCode,
    RemotePairingStatus expected)
{
    var client = new RemotePairingClient(new HttpClient(
        new RecordingHttpMessageHandler(statusCode, """{"error":"denied"}""")));

    var result = await client.PairAsync(Settings(), CancellationToken.None);

    Assert.Equal(expected, result.Status);
    Assert.Null(result.Token);
}
~~~

- [ ] **Step 5: Run pairing tests and verify the red state**

Run:

~~~powershell
dotnet test tests/windows/LanScreen.Server.Core.Tests/LanScreen.Server.Core.Tests.csproj --filter "FullyQualifiedName~RemotePairingClientTests"
~~~

Expected: FAIL because RemotePairingClient does not exist.

- [ ] **Step 6: Implement RemotePairingClient**

Serialize PairRequest with PostAsJsonAsync, cap the HttpClient request to ten seconds with a linked CancellationTokenSource, deserialize PairResponse only for HTTP 200, and map HTTP 401, HTTP 429, transport exceptions, cancellation, empty tokens, and malformed JSON to the exact RemotePairingStatus values. Do not include the submitted code or token in Diagnostic.

- [ ] **Step 7: Run Task 1 tests**

Run:

~~~powershell
dotnet test tests/windows/LanScreen.Server.Core.Tests/LanScreen.Server.Core.Tests.csproj --filter "FullyQualifiedName~RemoteConnectionSettingsTests|FullyQualifiedName~RemotePairingClientTests"
~~~

Expected: PASS with zero failures.

- [ ] **Step 8: Commit Task 1**

~~~powershell
git add src/windows/LanScreen.Server.Core/Viewer tests/windows/LanScreen.Server.Core.Tests/Viewer
git commit -m "feat: add Windows upstream pairing client"
~~~

---

### Task 2: Authenticated Windows WebSocket Stream Client

**Files:**
- Create: src/windows/LanScreen.Server.Core/Viewer/StreamMetadata.cs
- Create: src/windows/LanScreen.Server.Core/Viewer/IScreenStreamSink.cs
- Create: src/windows/LanScreen.Server.Core/Viewer/IScreenWebSocketClient.cs
- Create: src/windows/LanScreen.Server.Core/Viewer/ScreenWebSocketClient.cs
- Create: src/windows/LanScreen.Server.Core/Viewer/RemoteStreamException.cs
- Create: tests/windows/LanScreen.Server.Core.Tests/Viewer/ScreenWebSocketClientTests.cs

**Interfaces:**
- Consumes: RemoteConnectionSettings.StreamUri, VideoPacketCodec.Decode, VideoPacketCodec.CurrentVersion.
- Produces:

~~~csharp
public sealed record StreamMetadata(
    int ProtocolVersion,
    int Width,
    int Height,
    int FramesPerSecond,
    int BitRate,
    string Codec);

public interface IScreenStreamSink
{
    ValueTask OnMetadataAsync(StreamMetadata metadata, CancellationToken cancellationToken);
    ValueTask OnPacketAsync(VideoPacket packet, CancellationToken cancellationToken);
}

public interface IScreenWebSocketClient
{
    Task RunAsync(
        Uri streamUri,
        string token,
        IScreenStreamSink sink,
        CancellationToken cancellationToken);
}

public enum RemoteStreamFailure
{
    AuthenticationRejected,
    ViewerBusy,
    ConnectionFailed,
    InvalidMetadata,
    InvalidPacket,
    UnexpectedClose,
}

public sealed class RemoteStreamException : Exception
{
    public RemoteStreamException(
        RemoteStreamFailure failure,
        string message,
        Exception? innerException = null);
    public RemoteStreamFailure Failure { get; }
}
~~~

- [ ] **Step 1: Write a failing authenticated stream test**

Build a loopback ScreenCastHost with the existing TwoFrameEncoder, obtain a token through POST /api/pair, and cancel after the first packet:

~~~csharp
[Fact]
public async Task RunAsyncDeliversMetadataAndFirstVideoPacket()
{
    await using var fixture = await ViewerHostFixture.StartAsync();
    var sink = new RecordingSink();
    using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    sink.PacketReceived += cancellation.Cancel;

    await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
        new ScreenWebSocketClient().RunAsync(
            fixture.StreamUri,
            fixture.Token,
            sink,
            cancellation.Token));

    Assert.Equal(VideoPacketCodec.CurrentVersion, sink.Metadata!.ProtocolVersion);
    Assert.Equal(1920, sink.Metadata.Width);
    Assert.True(sink.Packet!.Flags.HasFlag(VideoPacketFlags.KeyFrame));
}

[Theory]
[InlineData(HttpStatusCode.Unauthorized, RemoteStreamFailure.AuthenticationRejected)]
[InlineData(HttpStatusCode.Conflict, RemoteStreamFailure.ViewerBusy)]
public async Task RunAsyncMapsWebSocketUpgradeStatus(
    HttpStatusCode statusCode,
    RemoteStreamFailure expectedFailure)
{
    await using var fixture = await UpgradeFailureFixture.StartAsync(statusCode);

    var exception = await Assert.ThrowsAsync<RemoteStreamException>(() =>
        new ScreenWebSocketClient().RunAsync(
            fixture.StreamUri,
            "token",
            new RecordingSink(),
            CancellationToken.None));

    Assert.Equal(expectedFailure, exception.Failure);
}
~~~

- [ ] **Step 2: Run the stream test and verify the red state**

Run:

~~~powershell
dotnet test tests/windows/LanScreen.Server.Core.Tests/LanScreen.Server.Core.Tests.csproj --filter "FullyQualifiedName~ScreenWebSocketClientTests"
~~~

Expected: FAIL because ScreenWebSocketClient does not exist.

Test helpers in ScreenWebSocketClientTests:

- ViewerHostFixture starts ScreenCastHost on IPAddress.Loopback and port zero with PairingService code 123456, StreamSettings.Default, and a deterministic encoder that yields one keyframe containing codec configuration and then waits for cancellation. It obtains Token through POST /api/pair and exposes StreamUri plus a RemoteConnectionSettings using its actual loopback port and code 123456 for same-process integration tests. WaitForViewerDisconnectedAsync observes ScreenCastHost.IsViewerConnected with a two-second deadline.
- RecordingSink implements IScreenStreamSink, stores the first StreamMetadata and VideoPacket, exposes event Action PacketReceived, and invokes the event after storing the packet.
- PingServerFixture starts a loopback WebApplication on port zero, validates the Bearer header, accepts /stream, sends valid metadata followed by a ping JSON message, receives one complete text reply into TaskCompletionSource<string> Pong, and then waits for cancellation.
- UpgradeFailureFixture starts a loopback WebApplication on port zero whose /stream endpoint returns the constructor-provided HTTP status without accepting a WebSocket, and exposes StreamUri.

- [ ] **Step 3: Implement bounded WebSocket message reception**

ScreenWebSocketClient must:

- Add Authorization: Bearer plus the token before ConnectAsync.
- Accept fragmented WebSocket messages and reassemble them.
- Reject text messages larger than 4 KiB and binary messages larger than 16 MiB.
- Require one valid metadata message before any binary packet.
- Require protocolVersion 1, positive even width and height, positive frame rate and bit rate, and codec video/avc.
- Decode binary messages with VideoPacketCodec.Decode.
- Require each packet dimensions to match metadata dimensions.
- Set ClientWebSocket.Options.CollectHttpResponseDetails to true before ConnectAsync. If the upgrade fails, inspect ClientWebSocket.HttpStatusCode and map HTTP 401 to AuthenticationRejected, HTTP 409 to ViewerBusy, and every other handshake or transport failure to ConnectionFailed.
- Map invalid metadata, invalid packet, and unexpected close to the matching RemoteStreamFailure without including a token or payload.

The receive loop uses an ArrayPool byte buffer and returns it in finally.

- [ ] **Step 4: Write a failing heartbeat test**

Create a loopback WebSocket endpoint that sends a ping and records the next text message:

~~~csharp
[Fact]
public async Task RunAsyncAnswersPingWithPong()
{
    await using var fixture = await PingServerFixture.StartAsync();
    using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));

    var run = new ScreenWebSocketClient().RunAsync(
        fixture.StreamUri,
        "token",
        new RecordingSink(),
        cancellation.Token);
    var response = await fixture.Pong.Task.WaitAsync(TimeSpan.FromSeconds(5));
    cancellation.Cancel();

    Assert.Equal("pong", JsonDocument.Parse(response).RootElement.GetProperty("type").GetString());
    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
}
~~~

- [ ] **Step 5: Implement ping handling**

When a complete text message has type ping, serialize and send one complete pong message from the same receive loop. Ignore unknown text control messages after metadata. Keep only one WebSocket send operation active.

- [ ] **Step 6: Run Task 2 tests**

Run:

~~~powershell
dotnet test tests/windows/LanScreen.Server.Core.Tests/LanScreen.Server.Core.Tests.csproj --filter "FullyQualifiedName~ScreenWebSocketClientTests"
~~~

Expected: PASS with zero failures.

- [ ] **Step 7: Commit Task 2**

~~~powershell
git add src/windows/LanScreen.Server.Core/Viewer tests/windows/LanScreen.Server.Core.Tests/Viewer
git commit -m "feat: receive authenticated Windows screen streams"
~~~

---

### Task 3: Pooled Latest-Frame Queue and FFmpeg Decoder

**Files:**
- Create: src/windows/LanScreen.Server.Core/Viewer/DecodedFrame.cs
- Create: src/windows/LanScreen.Server.Core/Viewer/IDecodedFrameSink.cs
- Create: src/windows/LanScreen.Server.Core/Viewer/LatestFrameQueue.cs
- Create: src/windows/LanScreen.Server.Core/Viewer/FfmpegDecodeCommandBuilder.cs
- Create: src/windows/LanScreen.Server.Core/Viewer/IVideoDecoder.cs
- Create: src/windows/LanScreen.Server.Core/Viewer/IVideoDecoderFactory.cs
- Create: src/windows/LanScreen.Server.Core/Viewer/FfmpegVideoDecoder.cs
- Create: src/windows/LanScreen.Server.Core/Viewer/FfmpegVideoDecoderFactory.cs
- Create: src/windows/LanScreen.Server.Core/Viewer/IFfmpegDecoderProcess.cs
- Create: src/windows/LanScreen.Server.Core/Viewer/SystemFfmpegDecoderProcessFactory.cs
- Create: src/windows/LanScreen.Server.Core/Viewer/RawFrameReader.cs
- Create: tests/windows/LanScreen.Server.Core.Tests/Viewer/LatestFrameQueueTests.cs
- Create: tests/windows/LanScreen.Server.Core.Tests/Viewer/FfmpegDecodeCommandBuilderTests.cs
- Create: tests/windows/LanScreen.Server.Core.Tests/Viewer/FfmpegVideoDecoderTests.cs
- Create: tests/windows/LanScreen.Server.Core.Tests/Viewer/RawFrameReaderTests.cs

**Interfaces:**
- Consumes: StreamMetadata and FFmpeg executable path.
- Produces:

~~~csharp
public sealed class DecodedFrame : IDisposable
{
    public DecodedFrame(IMemoryOwner<byte> owner, int width, int height);
    public int Width { get; }
    public int Height { get; }
    public int Stride => checked(Width * 4);
    public ReadOnlyMemory<byte> Pixels { get; }
    public void Dispose();
}

public interface IDecodedFrameSink
{
    bool TryWrite(DecodedFrame frame);
}

public sealed class LatestFrameQueue : IDecodedFrameSink, IAsyncDisposable
{
    public bool TryWrite(DecodedFrame frame);
    public ValueTask<DecodedFrame> ReadAsync(CancellationToken cancellationToken);
    public ValueTask CompleteAsync();
    public ValueTask DisposeAsync();
}

public interface IVideoDecoder : IAsyncDisposable
{
    Task Completion { get; }
    Task StartAsync(
        StreamMetadata metadata,
        IDecodedFrameSink sink,
        CancellationToken cancellationToken);
    ValueTask WriteAsync(ReadOnlyMemory<byte> h264, CancellationToken cancellationToken);
    Task StopAsync(CancellationToken cancellationToken = default);
}

public interface IVideoDecoderFactory
{
    IVideoDecoder Create();
}

public interface IFfmpegDecoderProcess : IAsyncDisposable
{
    Stream StandardInput { get; }
    Stream StandardOutput { get; }
    TextReader StandardError { get; }
    bool HasExited { get; }
    int ExitCode { get; }
    Task WaitForExitAsync(CancellationToken cancellationToken);
    void KillProcessTree();
}

public interface IFfmpegDecoderProcessFactory
{
    IFfmpegDecoderProcess Start(
        string executablePath,
        IReadOnlyList<string> arguments);
}

public sealed class FfmpegVideoDecoderFactory : IVideoDecoderFactory
{
    public FfmpegVideoDecoderFactory(
        string executablePath,
        MemoryPool<byte>? memoryPool = null);
    public IVideoDecoder Create();
}
~~~

- [ ] **Step 1: Write failing latest-frame queue tests**

~~~csharp
[Fact]
public async Task TryWriteDropsAndDisposesOlderFrame()
{
    await using var queue = new LatestFrameQueue();
    var firstOwner = new TrackingMemoryOwner(16);
    var secondOwner = new TrackingMemoryOwner(16);

    Assert.True(queue.TryWrite(new DecodedFrame(firstOwner, 2, 2)));
    Assert.True(queue.TryWrite(new DecodedFrame(secondOwner, 2, 2)));
    using var latest = await queue.ReadAsync(CancellationToken.None);

    Assert.True(firstOwner.IsDisposed);
    Assert.False(secondOwner.IsDisposed);
    Assert.Equal(secondOwner.Memory.ToArray(), latest.Pixels.ToArray());
}
~~~

TrackingMemoryOwner implements IMemoryOwner<byte>, exposes Memory and IsDisposed, and sets IsDisposed exactly once from Dispose.

- [ ] **Step 2: Run the queue test and verify the red state**

Run:

~~~powershell
dotnet test tests/windows/LanScreen.Server.Core.Tests/LanScreen.Server.Core.Tests.csproj --filter "FullyQualifiedName~LatestFrameQueueTests"
~~~

Expected: FAIL because LatestFrameQueue does not exist.

- [ ] **Step 3: Implement capacity-one ownership-safe LatestFrameQueue**

Use Channel.CreateBounded with capacity one and SingleReader/SingleWriter. On TryWrite failure, remove and dispose the old item before retrying. CompleteAsync must complete the writer, drain and dispose the remaining frame, and make later writes dispose their input and return false.

- [ ] **Step 4: Write failing FFmpeg command tests**

~~~csharp
[Fact]
public void BuildUsesAnnexBInputAndBgraRawOutput()
{
    var arguments = FfmpegDecodeCommandBuilder.Build();

    Assert.Equal("h264", ValueAfter(arguments, "-f", occurrence: 1));
    Assert.Contains("pipe:0", arguments);
    Assert.Equal("bgra", ValueAfter(arguments, "-pix_fmt", occurrence: 1));
    Assert.Equal("rawvideo", ValueAfter(arguments, "-f", occurrence: 2));
    Assert.Equal("pipe:1", arguments[^1]);
    Assert.Contains("-fflags", arguments);
    Assert.Contains("nobuffer", arguments);
}
~~~

ValueAfter accepts the argument list, an option name, and a one-based occurrence number, then returns the item immediately after that occurrence or throws XunitException.

- [ ] **Step 5: Implement the decoder command builder**

The ordered arguments are:

~~~text
-hide_banner
-loglevel warning
-fflags nobuffer
-flags low_delay
-probesize 32
-analyzeduration 0
-f h264
-i pipe:0
-an
-sn
-dn
-pix_fmt bgra
-f rawvideo
pipe:1
~~~

- [ ] **Step 6: Write failing fragmented raw-frame tests**

~~~csharp
[Fact]
public async Task ReadAsyncCombinesFragmentedReadsIntoOneFrame()
{
    var bytes = Enumerable.Range(0, 32).Select(value => (byte)value).ToArray();
    await using var stream = new FragmentingReadStream(bytes, maximumRead: 3);

    using var frame = await RawFrameReader.ReadAsync(
        stream,
        width: 4,
        height: 2,
        MemoryPool<byte>.Shared,
        CancellationToken.None);

    Assert.Equal(bytes, frame!.Pixels.ToArray());
}

[Fact]
public async Task ReadAsyncReturnsNullOnlyForCleanEndOfStream()
{
    await using var stream = new MemoryStream();

    var frame = await RawFrameReader.ReadAsync(
        stream,
        4,
        2,
        MemoryPool<byte>.Shared,
        CancellationToken.None);

    Assert.Null(frame);
}
~~~

FragmentingReadStream derives from Stream, wraps a byte array, and makes every ReadAsync return at most maximumRead bytes even when the caller requests more. All write and seek members throw NotSupportedException.

- [ ] **Step 7: Implement RawFrameReader**

Rent exactly checked(width * height * 4) bytes from MemoryPool, loop until the frame is full, return null only when zero bytes arrive before the first frame byte, and throw EndOfStreamException if the stream ends in the middle of a frame. Dispose the owner on all unsuccessful exits.

- [ ] **Step 8: Implement FfmpegVideoDecoder**

Before implementation, add FfmpegVideoDecoderTests with a FakeDecoderProcess whose standard output blocks until cancellation, whose exit TaskCompletionSource can be completed by the test, and whose KillProcessTree and DisposeAsync calls are recorded:

~~~csharp
[Fact]
public async Task StopAsyncKillsAndDisposesOnlyItsOwnedProcess()
{
    var process = new FakeDecoderProcess();
    await using var decoder = CreateDecoder(process);
    await decoder.StartAsync(DefaultMetadata, new DisposingSink(), CancellationToken.None);

    await decoder.StopAsync();

    Assert.True(process.KillCalled);
    Assert.True(process.DisposeCalled);
    Assert.True(decoder.Completion.IsCompletedSuccessfully);
}

[Fact]
public async Task CompletionFaultsWhenFfmpegExitsUnexpectedly()
{
    var process = new FakeDecoderProcess();
    await using var decoder = CreateDecoder(process);
    await decoder.StartAsync(DefaultMetadata, new DisposingSink(), CancellationToken.None);

    process.Exit(exitCode: 1);

    await Assert.ThrowsAsync<IOException>(() => decoder.Completion);
}
~~~

DisposingSink implements IDecodedFrameSink and immediately disposes accepted frames. CreateDecoder injects a fixed executable path, MemoryPool<byte>.Shared, and a SingleProcessFactory returning the provided fake. FakeDecoderProcess never starts an operating-system process.

Run the focused tests and verify they fail because the decoder process abstractions and implementation do not exist:

~~~powershell
dotnet test tests/windows/LanScreen.Server.Core.Tests/LanScreen.Server.Core.Tests.csproj --filter "FullyQualifiedName~FfmpegVideoDecoderTests"
~~~

Then implement the decoder. Start only once. SystemFfmpegDecoderProcessFactory configures ProcessStartInfo with UseShellExecute false, CreateNoWindow true, redirected stdin/stdout/stderr, and FfmpegDecodeCommandBuilder arguments. FfmpegVideoDecoder starts three owned tasks:

- Monitor the FFmpeg process exit and fault Completion if it exits before an explicit stop.
- Read complete raw frames with RawFrameReader and transfer ownership to IDecodedFrameSink.
- Drain stderr into a bounded 40-line diagnostic queue.

WriteAsync uses one SemaphoreSlim to serialize direct payload writes to StandardInput and never stores H.264 payloads after the write completes. Completion succeeds only after an explicit StopAsync and faults on an unexpected process exit, invalid partial raw frame, or output-reader failure.

StopAsync cancels the read task, closes stdin, kills only its own process tree when it has not exited, awaits process exit, and disposes all resources. If StartAsync fails, no background task or process may remain.

- [ ] **Step 9: Run Task 3 tests**

Run:

~~~powershell
dotnet test tests/windows/LanScreen.Server.Core.Tests/LanScreen.Server.Core.Tests.csproj --filter "FullyQualifiedName~LatestFrameQueueTests|FullyQualifiedName~FfmpegDecodeCommandBuilderTests|FullyQualifiedName~FfmpegVideoDecoderTests|FullyQualifiedName~RawFrameReaderTests"
~~~

Expected: PASS with zero failures.

- [ ] **Step 10: Commit Task 3**

~~~powershell
git add src/windows/LanScreen.Server.Core/Viewer tests/windows/LanScreen.Server.Core.Tests/Viewer
git commit -m "feat: decode Windows screen streams with FFmpeg"
~~~

---

### Task 4: Independent Remote Viewer Session Controller

**Files:**
- Create: src/windows/LanScreen.Server.Core/Viewer/RemoteViewerState.cs
- Create: src/windows/LanScreen.Server.Core/Viewer/RemoteViewerController.cs
- Create: tests/windows/LanScreen.Server.Core.Tests/Viewer/RemoteViewerControllerTests.cs

**Interfaces:**
- Consumes: IRemotePairingClient, IScreenWebSocketClient, IVideoDecoderFactory, LatestFrameQueue.
- Produces:

~~~csharp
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
    public event EventHandler? StateChanged;
    public RemoteViewerState State { get; }
    public string StatusText { get; }
    public bool IsBusy { get; }
    public bool IsConnected { get; }
    public Task<bool> ConnectAsync(
        RemoteConnectionSettings settings,
        CancellationToken cancellationToken);
    public ValueTask<DecodedFrame> ReadFrameAsync(CancellationToken cancellationToken);
    public Task DisconnectAsync(CancellationToken cancellationToken = default);
}

public sealed class RemoteViewerController :
    IRemoteViewerController,
    IScreenStreamSink
{
    public RemoteViewerController(
        IRemotePairingClient pairingClient,
        IScreenWebSocketClient streamClient,
        IVideoDecoderFactory decoderFactory);
}
~~~

- [ ] **Step 1: Write failing controller state tests**

~~~csharp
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
~~~

- [ ] **Step 2: Run controller tests and verify the red state**

Run:

~~~powershell
dotnet test tests/windows/LanScreen.Server.Core.Tests/LanScreen.Server.Core.Tests.csproj --filter "FullyQualifiedName~RemoteViewerControllerTests"
~~~

Expected: FAIL because RemoteViewerController does not exist.

Test helpers in RemoteViewerControllerTests:

- Settings returns a validated 192.168.43.20:51900 connection with code 123456.
- DefaultMetadata is protocol 1, 1920 x 1080, 15 FPS, 6000000 bit rate, codec video/avc.
- KeyFramePacket is a protocol-1 1920 x 1080 keyframe with codec-config flags and a four-byte Annex-B payload.
- FakePairingClient returns the configured status and token without network access.
- FakeStreamClient records its cancellation token, exposes DeliverMetadataAsync, and keeps RunAsync active until cancellation.
- FakeDecoder records Started and Stopped, accepts payloads, throws WriteFailure when configured, and exposes a TaskCompletionSource-backed Completion task plus FailCompletion(Exception).
- SequenceDecoderFactory returns its configured fake decoders in order and throws if Create is called too many times.
- CreateController wraps one FakeDecoder in a single-use factory; CreateControllerWithFactory accepts an IVideoDecoderFactory directly. RemoteViewerController creates a fresh LatestFrameQueue for every successful connection attempt.
- WaitForStateAsync subscribes to StateChanged, completes when the requested state is observed, and always unsubscribes on completion or cancellation.

- [ ] **Step 3: Implement one-session state and cancellation ownership**

ConnectAsync must:

1. Reject a second connect while Pairing, Connecting, Streaming, or Stopping.
2. Pair and map each RemotePairingStatus to a stable Chinese StatusText: InvalidCode -> `配对码错误`; RateLimited -> `尝试过多，请稍后重试`; ConnectionFailed -> `无法连接上游电脑，请检查双方 IP、热点设备隔离和 Windows 专用网络防火墙`; InvalidResponse -> `上游返回了无效配对响应`.
3. Create a linked session CancellationTokenSource.
4. Create a fresh LatestFrameQueue and start IScreenWebSocketClient.RunAsync in an owned session task.
5. Wait for OnMetadataAsync to start the decoder and signal Streaming.
6. Return true only after Streaming; return false for expected pairing or connection failures.

OnMetadataAsync starts one owned decoder-completion observer. If Completion faults unexpectedly, set `视频解码失败`, cancel only the viewer session, and leave ScreenCastController untouched. OnPacketAsync must reject dimension changes, write only H.264 payload bytes to the decoder, and never retain a token or full packet in state. DisconnectAsync cancels and awaits the stream and decoder-completion tasks, stops and disposes the decoder, completes the frame queue, resets state to Disconnected, and is idempotent.

Map RemoteStreamFailure.ViewerBusy to `上游电脑已有其他设备正在观看`, protocol-version metadata failure to `上游协议版本不兼容`, decoder start/write failure to `视频解码失败`, and other stream failures to the same connection guidance used for RemotePairingStatus.ConnectionFailed. Diagnostic text may contain exception type and a sanitized message but never a token, pairing code, packet, or frame.

When a previously streaming WebSocket closes normally or unexpectedly, set `连接已断开` and do not retry in the background.

- [ ] **Step 4: Add independent disconnect tests**

~~~csharp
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
~~~

- [ ] **Step 5: Run Task 4 tests**

Run:

~~~powershell
dotnet test tests/windows/LanScreen.Server.Core.Tests/LanScreen.Server.Core.Tests.csproj --filter "FullyQualifiedName~RemoteViewerControllerTests"
~~~

Expected: PASS with zero failures.

- [ ] **Step 6: Commit Task 4**

~~~powershell
git add src/windows/LanScreen.Server.Core/Viewer tests/windows/LanScreen.Server.Core.Tests/Viewer
git commit -m "feat: orchestrate independent upstream viewer sessions"
~~~

---

### Task 5: WPF Viewer Window and Upstream Connection UI

**Files:**
- Create: src/windows/LanScreen.Server.Core/Ui/RemoteViewerFormState.cs
- Create: src/windows/LanScreen.Server/RemoteViewerViewModel.cs
- Create: src/windows/LanScreen.Server/ViewerWindow.xaml
- Create: src/windows/LanScreen.Server/ViewerWindow.xaml.cs
- Modify: src/windows/LanScreen.Server/MainViewModel.cs
- Modify: src/windows/LanScreen.Server/MainWindow.xaml
- Modify: src/windows/LanScreen.Server/MainWindow.xaml.cs
- Create: tests/windows/LanScreen.Server.Core.Tests/Ui/RemoteViewerFormStateTests.cs

**Interfaces:**
- Consumes: IRemoteViewerController, RemoteConnectionSettings.Validate, DecodedFrame.
- Produces:

~~~csharp
public sealed class RemoteViewerFormState
{
    public string Host { get; set; } = string.Empty;
    public string Port { get; set; } = "51900";
    public string PairCode { get; set; } = string.Empty;
    public RemoteConnectionValidation Validate();
}

public sealed class RemoteViewerViewModel : INotifyPropertyChanged
{
    public string Host { get; set; }
    public string Port { get; set; }
    public string PairCode { get; set; }
    public string StatusText { get; }
    public bool CanConnect { get; }
    public bool CanDisconnect { get; }
    public Task<bool> ConnectAsync();
    public Task DisconnectAsync();
}
~~~

- [ ] **Step 1: Write failing view-model state tests**

~~~csharp
[Fact]
public void ValidateRejectsInvalidIpv4()
{
    var form = new RemoteViewerFormState
    {
        Host = "not-an-ip",
        Port = "51900",
        PairCode = "123456",
    };

    var result = form.Validate();

    Assert.False(result.IsValid);
    Assert.Contains("IPv4", result.ErrorMessage);
}
~~~

- [ ] **Step 2: Run the UI state test and verify the red state**

Run:

~~~powershell
dotnet test tests/windows/LanScreen.Server.Core.Tests/LanScreen.Server.Core.Tests.csproj --filter "FullyQualifiedName~RemoteViewerFormStateTests"
~~~

Expected: FAIL because RemoteViewerFormState does not exist.

- [ ] **Step 3: Add the upstream connection card to MainWindow**

Increase the main window minimum size so both roles remain readable. Add a card headed 观看另一台电脑 with IPv4, port, six-digit code, status, 开始观看, and 断开 controls. Bind all fields to RemoteViewerViewModel with UpdateSourceTrigger=PropertyChanged. Keep the existing sharing card and its status visible at the same time.

- [ ] **Step 4: Implement ViewerWindow**

ViewerWindow title is `BorayMstsc - 观看 {upstream IPv4}` and it contains a black background, an Image with Stretch=Uniform, a status overlay, a 全屏 button, and no input-control surface. On Loaded, start one frame pump:

~~~csharp
private async Task PumpFramesAsync(CancellationToken cancellationToken)
{
    while (!cancellationToken.IsCancellationRequested)
    {
        using var frame = await _controller.ReadFrameAsync(cancellationToken);
        await Dispatcher.InvokeAsync(() => Present(frame));
    }
}
~~~

Present creates or resizes a WriteableBitmap with PixelFormats.Bgra32, calls WritePixels with frame.Stride, and never stores the pooled DecodedFrame after Present returns. F11 toggles full screen and Escape leaves full screen. When the controller leaves Streaming, stop the frame pump and keep the window open with a `连接已断开` overlay; do not reconnect automatically.

The first Closing event cancels closing, disables the window, and starts one owned close task that awaits RemoteViewerViewModel.DisconnectAsync. That task sets a close-completed guard and calls Close again on the Dispatcher; the guarded second Closing event is allowed through. Application exit awaits this same task instead of starting a duplicate disconnect.

- [ ] **Step 5: Wire MainWindow lifecycle**

MainWindow opens one ViewerWindow only after ConnectAsync returns true. Activating connect while the window exists brings it to the foreground. Closing ViewerWindow clears the MainWindow reference but leaves ScreenCastController unchanged. Hiding the main window to tray does not close ViewerWindow or stop either active role.

- [ ] **Step 6: Build the WPF project**

Run:

~~~powershell
dotnet build src/windows/LanScreen.Server/LanScreen.Server.csproj --configuration Release --runtime win-x64
~~~

Expected: build succeeds with zero errors.

- [ ] **Step 7: Run Task 5 tests**

Run:

~~~powershell
dotnet test tests/windows/LanScreen.Server.Core.Tests/LanScreen.Server.Core.Tests.csproj --filter "FullyQualifiedName~RemoteViewerFormStateTests|FullyQualifiedName~RemoteViewerControllerTests"
~~~

Expected: PASS with zero failures.

- [ ] **Step 8: Commit Task 5**

~~~powershell
git add src/windows/LanScreen.Server tests/windows/LanScreen.Server.Core.Tests/Ui src/windows/LanScreen.Server.Core/Ui
git commit -m "feat: add Windows upstream viewer interface"
~~~

---

### Task 6: Persistent Pairing Code and Current-User Startup Primitives

**Files:**
- Create: src/windows/LanScreen.Server.Core/Startup/LaunchOptions.cs
- Create: src/windows/LanScreen.Server.Core/Startup/ISecretProtector.cs
- Create: src/windows/LanScreen.Server.Core/Startup/PersistentPairCodeProvider.cs
- Create: src/windows/LanScreen.Server.Core/Startup/StartupCommandBuilder.cs
- Create: src/windows/LanScreen.Server.Core/Startup/SingleInstanceLease.cs
- Create: src/windows/LanScreen.Server/WindowsDpapiSecretProtector.cs
- Create: src/windows/LanScreen.Server/CurrentUserStartupRegistration.cs
- Modify: src/windows/LanScreen.Server/LanScreen.Server.csproj
- Create: tests/windows/LanScreen.Server.Core.Tests/Startup/LaunchOptionsTests.cs
- Create: tests/windows/LanScreen.Server.Core.Tests/Startup/PersistentPairCodeProviderTests.cs
- Create: tests/windows/LanScreen.Server.Core.Tests/Startup/StartupCommandBuilderTests.cs
- Create: tests/windows/LanScreen.Server.Core.Tests/Startup/SingleInstanceLeaseTests.cs

**Interfaces:**
- Consumes: PairCodeGenerator.Create and Windows DPAPI CurrentUser scope.
- Produces:

~~~csharp
public sealed record LaunchOptions(bool StartMinimized)
{
    public static LaunchOptions Parse(IReadOnlyList<string> arguments);
}

public interface ISecretProtector
{
    byte[] Protect(byte[] plaintext);
    byte[] Unprotect(byte[] protectedData);
}

public sealed record PairCodeLoadResult(
    string PairCode,
    bool Persisted,
    bool Regenerated,
    string? Warning);

public sealed class PersistentPairCodeProvider
{
    public PersistentPairCodeProvider(
        string filePath,
        ISecretProtector protector,
        Func<string> pairCodeFactory);
    public PairCodeLoadResult GetOrCreate();
}

public static class StartupCommandBuilder
{
    public static string Build(string executablePath);
}

public sealed class SingleInstanceLease : IDisposable
{
    public static bool TryAcquire(string mutexName, out SingleInstanceLease? lease);
    public void Dispose();
}

public sealed record StartupRegistrationResult(bool Registered, string? Warning);

public sealed class WindowsDpapiSecretProtector : ISecretProtector
{
    public byte[] Protect(byte[] plaintext);
    public byte[] Unprotect(byte[] protectedData);
}

public sealed class CurrentUserStartupRegistration
{
    public StartupRegistrationResult EnsureRegistered(string executablePath);
}
~~~

- [ ] **Step 1: Write failing launch, persistence, and single-instance tests**

~~~csharp
[Theory]
[InlineData(new string[0], false)]
[InlineData(new[] { "--autostart" }, true)]
[InlineData(new[] { "--AUTOSTART" }, true)]
public void ParseRecognizesOnlyAutostart(string[] arguments, bool expected)
{
    Assert.Equal(expected, LaunchOptions.Parse(arguments).StartMinimized);
}

[Fact]
public void GetOrCreateReusesProtectedValidPairCode()
{
    using var directory = new TemporaryDirectory();
    var path = Path.Combine(directory.Path, "pair-code.dat");
    var protector = new ReversibleTestProtector();
    var first = new PersistentPairCodeProvider(path, protector, () => "123456").GetOrCreate();
    var second = new PersistentPairCodeProvider(path, protector, () => "654321").GetOrCreate();

    Assert.Equal("123456", first.PairCode);
    Assert.Equal("123456", second.PairCode);
    Assert.True(first.Regenerated);
    Assert.False(second.Regenerated);
    Assert.False(File.ReadAllBytes(path).SequenceEqual(Encoding.UTF8.GetBytes("123456")));
}

[Fact]
public void GetOrCreateReplacesCorruptProtectedDataWithoutLoggingPlaintext()
{
    using var directory = new TemporaryDirectory();
    var path = Path.Combine(directory.Path, "pair-code.dat");
    File.WriteAllBytes(path, [1, 2, 3]);

    var result = new PersistentPairCodeProvider(
        path,
        new ReversibleTestProtector { RejectUnprotect = true },
        () => "246810").GetOrCreate();

    Assert.Equal("246810", result.PairCode);
    Assert.True(result.Regenerated);
    Assert.DoesNotContain("246810", result.Warning ?? string.Empty);
}

[Fact]
public void BuildQuotesExecutableAndAddsAutostartArgument()
{
    Assert.Equal(
        "\"C:\\Program Files\\BorayMstsc\\BorayMstsc.exe\" --autostart",
        StartupCommandBuilder.Build("C:\\Program Files\\BorayMstsc\\BorayMstsc.exe"));
}

[Fact]
public async Task TryAcquireRejectsSecondLeaseWithSameName()
{
    var name = $"Local\\BorayMstsc-Test-{Guid.NewGuid():N}";
    Assert.True(SingleInstanceLease.TryAcquire(name, out var first));
    using (first)
    {
        var acquired = await Task.Run(() =>
        {
            var success = SingleInstanceLease.TryAcquire(name, out var second);
            second?.Dispose();
            return success;
        });
        Assert.False(acquired);
    }
}
~~~

TemporaryDirectory creates a unique directory below Path.GetTempPath and recursively removes only that exact directory from Dispose. ReversibleTestProtector prefixes and reverses bytes for deterministic tests, and RejectUnprotect affects only Unprotect; it is test-only and never used in production.

- [ ] **Step 2: Run the startup tests and verify the red state**

~~~powershell
$localHost = (Resolve-Path .tools/dotnet8/dotnet.exe).Path
dotnet test tests/windows/LanScreen.Server.Core.Tests/LanScreen.Server.Core.Tests.csproj --filter "FullyQualifiedName~Startup" -- "RunConfiguration.DotNetHostPath=$localHost"
~~~

Expected: FAIL because the startup types do not exist.

- [ ] **Step 3: Implement validation and atomic protected storage**

LaunchOptions uses case-insensitive exact argument comparison. PersistentPairCodeProvider accepts only six ASCII digits after unprotecting. On missing, corrupt, undecryptable, or invalid data it generates a new code, validates the factory output, protects UTF-8 bytes, writes a sibling `.tmp` file, and atomically moves it over the destination. On persistence failure it deletes only its own temporary file, returns the in-memory code with Persisted false and a fixed warning that contains no code or protected bytes, and never deletes unrelated files.

SingleInstanceLease owns one named Mutex and releases/disposes it exactly once. Abandoned mutex acquisition succeeds. StartupCommandBuilder rejects blank paths, quotes the full path, escapes embedded quotes by rejecting paths containing `\"`, and appends exactly one `--autostart` argument.

- [ ] **Step 4: Implement Windows DPAPI and current-user Run registration**

Add package reference `System.Security.Cryptography.ProtectedData` version `8.0.0` to LanScreen.Server.csproj. WindowsDpapiSecretProtector calls ProtectedData.Protect/Unprotect with optional entropy null and DataProtectionScope.CurrentUser.

CurrentUserStartupRegistration.EnsureRegistered opens only `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`, writes value name `BorayMstsc` with StartupCommandBuilder.Build(Environment.ProcessPath!), and returns a fixed success/failure result. It must not access HKLM, request elevation, configure auto-login, or include the pair code in the registry value or diagnostics.

- [ ] **Step 5: Build and run focused tests**

~~~powershell
dotnet test tests/windows/LanScreen.Server.Core.Tests/LanScreen.Server.Core.Tests.csproj --filter "FullyQualifiedName~Startup" -- "RunConfiguration.DotNetHostPath=$localHost"
dotnet build src/windows/LanScreen.Server/LanScreen.Server.csproj --configuration Release --runtime win-x64
~~~

Expected: startup tests and WPF build pass with zero failures/errors.

- [ ] **Step 6: Commit Task 6**

~~~powershell
git add src/windows/LanScreen.Server.Core/Startup src/windows/LanScreen.Server tests/windows/LanScreen.Server.Core.Tests/Startup
git commit -m "feat: persist pairing and register user startup"
~~~

---

### Task 7: Background Sharing, Network Safety, Application Composition, and Exit Cleanup

**Files:**
- Create: src/windows/LanScreen.Server.Core/Network/INetworkChangeMonitor.cs
- Create: src/windows/LanScreen.Server.Core/Network/SystemNetworkChangeMonitor.cs
- Create: src/windows/LanScreen.Server.Core/Startup/BackgroundShareCoordinator.cs
- Create: src/windows/LanScreen.Server.Core/Ui/ApplicationResourceLifetime.cs
- Modify: src/windows/LanScreen.Server/App.xaml.cs
- Modify: src/windows/LanScreen.Server/MainViewModel.cs
- Modify: src/windows/LanScreen.Server/MainWindow.xaml.cs
- Modify: src/windows/LanScreen.Server/DiagnosticLog.cs
- Modify: src/windows/LanScreen.Server/TrayIconController.cs
- Create: src/windows/LanScreen.Server/WindowHotKeyController.cs
- Create: tests/windows/LanScreen.Server.Core.Tests/Startup/BackgroundShareCoordinatorTests.cs
- Create: tests/windows/LanScreen.Server.Core.Tests/Integration/DualRoleSessionTests.cs
- Create: tests/windows/LanScreen.Server.Core.Tests/Ui/ApplicationResourceLifetimeTests.cs

**Interfaces:**
- Consumes: NetworkChange.NetworkAddressChanged, FfmpegVideoDecoderFactory, RemotePairingClient, ScreenWebSocketClient, RemoteViewerController.
- Produces:

~~~csharp
public interface INetworkChangeMonitor : IDisposable
{
    event EventHandler? AddressChanged;
}

public sealed class BackgroundShareChangedEventArgs : EventArgs
{
    public BackgroundShareChangedEventArgs(bool restarted, IReadOnlyList<Exception> failures);
    public bool Restarted { get; }
    public IReadOnlyList<Exception> Failures { get; }
}

public sealed class BackgroundShareCoordinator : IAsyncDisposable
{
    public BackgroundShareCoordinator(
        INetworkChangeMonitor monitor,
        Func<CancellationToken, Task> disconnectViewer,
        Func<CancellationToken, Task> stopBroadcaster,
        Func<CancellationToken, Task> startBroadcaster);
    public bool AutoShareEnabled { get; }
    public event EventHandler<BackgroundShareChangedEventArgs>? NetworkHandled;
    public Task EnableAndStartAsync(CancellationToken cancellationToken);
    public Task StopAndDisableAsync(CancellationToken cancellationToken);
    public Task HandleAddressChangedAsync(CancellationToken cancellationToken);
    public ValueTask DisposeAsync();
}

public sealed class ApplicationResourceLifetime : IAsyncDisposable
{
    public ApplicationResourceLifetime(
        IAsyncDisposable backgroundShareCoordinator,
        IAsyncDisposable remoteViewer,
        IAsyncDisposable screenCaster);
    public ValueTask DisposeAsync();
}

public sealed class WindowHotKeyController : IDisposable
{
    public WindowHotKeyController(MainWindow window, Action restoreWindow);
    public bool TryRegister(out string? warning);
    public void Dispose();
}
~~~

RecordingAsyncDisposable stores a name and shared List<string>; its first DisposeAsync adds the name and later calls do nothing. ThrowingAsyncDisposable records its name and then throws the constructor-provided exception.

- [ ] **Step 1: Write failing network-change and dual-role lifecycle tests**

~~~csharp
[Fact]
public async Task HandleAddressChangedRestartsBroadcasterAfterStoppingBothRoles()
{
    var order = new List<string>();
    using var monitor = new FakeNetworkChangeMonitor();
    await using var coordinator = new BackgroundShareCoordinator(
        monitor,
        _ => { order.Add("viewer"); return Task.CompletedTask; },
        _ => { order.Add("stop"); return Task.CompletedTask; },
        _ => { order.Add("start"); return Task.CompletedTask; });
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
        _ =>
        {
            return Task.CompletedTask;
        },
        _ => { starts++; return Task.CompletedTask; });
    await coordinator.EnableAndStartAsync(CancellationToken.None);
    await coordinator.StopAndDisableAsync(CancellationToken.None);

    await coordinator.HandleAddressChangedAsync(CancellationToken.None);

    Assert.Equal(1, starts);
    Assert.False(coordinator.AutoShareEnabled);
}

[Fact]
public async Task DisposeAsyncStopsMonitorViewerAndBroadcasterAndIsIdempotent()
{
    var order = new List<string>();
    var network = new RecordingAsyncDisposable("background", order);
    var viewer = new RecordingAsyncDisposable("viewer", order);
    var broadcaster = new RecordingAsyncDisposable("broadcaster", order);
    var lifetime = new ApplicationResourceLifetime(network, viewer, broadcaster);

    await lifetime.DisposeAsync();
    await lifetime.DisposeAsync();

    Assert.Equal(["background", "viewer", "broadcaster"], order);
}

[Fact]
public async Task DisposeAsyncContinuesAfterFailureAndAggregatesAtEnd()
{
    var order = new List<string>();
    var lifetime = new ApplicationResourceLifetime(
        new ThrowingAsyncDisposable("background", order, new IOException("background")),
        new RecordingAsyncDisposable("viewer", order),
        new RecordingAsyncDisposable("broadcaster", order));

    var exception = await Assert.ThrowsAsync<AggregateException>(
        () => lifetime.DisposeAsync().AsTask());

    Assert.Equal(["background", "viewer", "broadcaster"], order);
    Assert.Single(exception.InnerExceptions);
}

[Fact]
public async Task UpstreamViewerAndDownstreamBroadcasterStopIndependently()
{
    await using var upstreamA = await ViewerHostFixture.StartAsync();
    await using var viewerB = CreateViewerWithRealClientsAndFakeDecoder();
    await using var broadcasterB = CreateBroadcasterWithFakeHost();

    await broadcasterB.StartAsync(CancellationToken.None);
    Assert.True(await viewerB.ConnectAsync(
        upstreamA.ConnectionSettings,
        CancellationToken.None));

    await viewerB.DisconnectAsync();
    Assert.True(broadcasterB.IsRunning);
    await upstreamA.WaitForViewerDisconnectedAsync();

    Assert.True(await viewerB.ConnectAsync(
        upstreamA.ConnectionSettings,
        CancellationToken.None));
    await broadcasterB.StopAsync(CancellationToken.None);

    Assert.True(viewerB.IsConnected);
}
~~~

FakeNetworkChangeMonitor exposes RaiseAddressChanged and records disposal. CreateViewerWithRealClientsAndFakeDecoder uses RemotePairingClient, ScreenWebSocketClient, and a SequenceDecoderFactory with two fake decoders. CreateBroadcasterWithFakeHost uses ScreenCastController with a private IPv4 fake address provider and an IScreenCastHostFactory whose host records start/stop without binding a port. The integration test reuses the internal ViewerHostFixture from ScreenWebSocketClientTests, so no external network or real FFmpeg is required.

- [ ] **Step 2: Run the lifecycle test and verify the red state**

Run:

~~~powershell
dotnet test tests/windows/LanScreen.Server.Core.Tests/LanScreen.Server.Core.Tests.csproj --filter "FullyQualifiedName~BackgroundShareCoordinatorTests|FullyQualifiedName~DualRoleSessionTests|FullyQualifiedName~ApplicationResourceLifetimeTests"
~~~

Expected: FAIL because the background-sharing, dual-role viewer, and application-lifetime production types do not exist.

- [ ] **Step 3: Implement network-aware background sharing**

SystemNetworkChangeMonitor wraps NetworkChange.NetworkAddressChanged and unsubscribes exactly once from Dispose. BackgroundShareCoordinator subscribes to INetworkChangeMonitor, serializes callbacks, and coalesces overlapping notifications. EnableAndStartAsync sets AutoShareEnabled before attempting start so a missing hotspot can recover on the next address event. StopAndDisableAsync clears AutoShareEnabled before stopping so a later event cannot undo the user's manual stop.

For each handled address change, call disconnectViewer and stopBroadcaster in that order, attempt both even after a failure, and call startBroadcaster only when AutoShareEnabled remains true. Raise NetworkHandled once with fixed state plus sanitized failure objects after all required actions. Disposing unsubscribes the monitor, waits for an active callback, prevents future actions, and never restarts after disposal.

The coordinator only reacts to address notifications. It must not write adapter settings or invoke netsh, PowerShell networking cmdlets, route, DNS, proxy, VPN, Internet Connection Sharing, hotspot, or firewall APIs.

- [ ] **Step 4: Compose production dependencies in App.OnStartup**

Parse LaunchOptions and acquire `Local\BorayMstsc` with SingleInstanceLease before constructing application resources. If acquisition fails, call Shutdown without binding a port. Resolve the persistent-pair-code path under LocalApplicationData, load it with WindowsDpapiSecretProtector, and pass the returned code to ScreenCastController. Call CurrentUserStartupRegistration.EnsureRegistered with Environment.ProcessPath; registration failure is non-fatal and must surface only a fixed UI warning.

Implement ApplicationResourceLifetime with an Interlocked one-time guard; dispose the background-share coordinator first, viewer second, and broadcaster third. If any disposal throws, continue disposing later resources and then throw one AggregateException containing the captured failures. Resolve one packaged FFmpeg path and pass it separately to ScreenCastHostFactory and FfmpegVideoDecoderFactory. Construct RemotePairingClient with an HttpClient that has a ten-second timeout, construct ScreenWebSocketClient, then construct RemoteViewerController and RemoteViewerViewModel. Pass ScreenCastController, BackgroundShareCoordinator, the viewer view model, and fixed startup/persistence warnings into MainViewModel.

Construct SystemNetworkChangeMonitor and BackgroundShareCoordinator with RemoteViewerController.DisconnectAsync, ScreenCastController.StopAsync, and ScreenCastController.StartAsync delegates. MainViewModel.StartAsync calls EnableAndStartAsync; StopAsync calls StopAndDisableAsync. On NetworkHandled, show `网络地址已变化，本机共享已自动重新启动；上游观看请手动重连` when Restarted with no failures, otherwise `网络地址已变化，请检查手机热点连接`; do not expose exception text. Store one ApplicationResourceLifetime that owns the coordinator and both role controllers.

Create the MainWindow and tray before starting background sharing. If LaunchOptions.StartMinimized is false, show the window; otherwise leave it hidden. In both modes create a visible tray icon and start `EnableAndStartAsync` through one observed startup task whose exception is sent only to DiagnosticLog.

- [ ] **Step 5: Make application exit ordered and idempotent**

ExitAsync must:

1. Guard against reentry with _isExiting.
2. Dispose WindowHotKeyController so no new restore callback begins.
3. Await ApplicationResourceLifetime.DisposeAsync, which stops the coordinator and both role controllers in the tested order.
4. Dispose HttpClient, SingleInstanceLease, and tray icon in finally.
5. Call Shutdown only after owned resources have stopped.

DiagnosticLog may record exception type, message, stack trace, and timestamp. It must not accept or serialize connection settings, pairing request bodies, bearer headers, video packets, or frames.

- [ ] **Step 6: Update tray and quick-show behavior**

Keep 打开主窗口, 开始投屏, 停止投屏, and 退出. Upstream disconnection remains in the main window; do not add dynamic upstream items to the tray. Double-click and 打开主窗口 both call the same MainWindow.Restore method. The tray 退出 action stops both roles.

WindowHotKeyController uses RegisterHotKey on the MainWindow handle with modifiers Control | Alt and virtual key B. Its HwndSource hook calls MainWindow.Restore only for its own hotkey ID. Registration failure records a fixed warning and leaves tray restore available. Dispose removes the hook and calls UnregisterHotKey exactly once. Do not register a system service, hide the process, remove the tray, or bypass security/monitoring software.

- [ ] **Step 7: Run lifecycle and full Windows tests**

Run:

~~~powershell
$localHost = (Resolve-Path .tools/dotnet8/dotnet.exe).Path
dotnet test LanScreen.sln --configuration Release -- "RunConfiguration.DotNetHostPath=$localHost"
~~~

Expected: all protocol, server, viewer, decoder, and lifecycle tests pass with zero failures.

- [ ] **Step 8: Commit Task 7**

~~~powershell
git add src/windows/LanScreen.Server src/windows/LanScreen.Server.Core tests/windows/LanScreen.Server.Core.Tests
git commit -m "feat: run BorayMstsc in resilient background mode"
~~~

---

### Task 8: Packaging, Documentation, and Automated Release Verification

**Files:**
- Modify: scripts/build-all.ps1
- Modify: README.md
- Modify: docs/BUILD.md
- Modify: docs/TESTING.md
- Modify: artifacts/checksums.sha256

**Interfaces:**
- Consumes: BorayMstsc Windows project, Android project, bundled FFmpeg.
- Produces:
  - artifacts/windows/BorayMstsc.exe
  - artifacts/BorayMstsc-Windows-x64.zip
  - artifacts/android/BorayMstsc-debug.apk
  - artifacts/android/BorayMstsc-release-unsigned.apk
  - artifacts/checksums.sha256

- [ ] **Step 1: Record the build-script configuration exception and baseline decoder capability**

Do not use a source-text grep as a test. The user approved this PowerShell packaging change as a configuration TDD exception. Before changing the script, run the real bundled executable:

~~~powershell
.tools/ffmpeg/ffmpeg.exe -hide_banner -decoders | Select-String -Pattern '^\s*V\S*\s+h264\s'
~~~

Expected: at least one H.264 video decoder line. The post-change behavior gate is the complete build in Step 4, which executes the published FFmpeg capability check.

- [ ] **Step 2: Validate H.264 encoding and decoding in build-all.ps1**

Keep the existing h264_mf encoder check. Add:

~~~powershell
$ffmpegDecoders = & $publishedFfmpeg -hide_banner -decoders 2>&1 | Out-String
if ($LASTEXITCODE -ne 0 -or $ffmpegDecoders -notmatch '(?m)^\s*V\S*\s+h264\s') {
    throw 'Published FFmpeg does not expose H.264 decoding.'
}
~~~

- [ ] **Step 3: Update user documentation**

README must include exact A, B, and C steps:

1. A starts 共享本机屏幕 and gives A IP/code to B.
2. B enters A IP/code under 观看另一台电脑.
3. B independently starts 共享本机屏幕 and gives B IP/code to C.
4. C connects to B with the existing Android App.
5. A→B and B→C disconnect independently.

docs/BUILD.md must retain the exact artifact names. docs/TESTING.md must add a three-end table with Pass, Fail, and NOT RUN states for the nine acceptance cases from the design spec.

README must also document that BorayMstsc registers only the current user for login startup, starts minimized to a visible tray in `--autostart` mode, automatically starts local sharing, stores the stable pair code with Windows DPAPI, requires Windows user login, and can be restored with tray double-click or `Ctrl+Alt+B`. Document disabling startup through Windows Task Manager Startup Apps or deleting only the `BorayMstsc` value under the current-user Run key. Explicitly state that it does not configure auto-login, hide the process, or change network settings.

- [ ] **Step 4: Run the complete build**

Ensure no BorayMstsc or FFmpeg process is running from artifacts/windows, then run:

~~~powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/build-all.ps1
~~~

Expected:

- Windows tests report zero failures.
- Android testDebugUnitTest passes.
- Android lintDebug reports zero errors.
- Android assembleDebug and assembleRelease pass.
- BorayMstsc.exe and all four named delivery artifacts exist.
- FFmpeg exposes h264_mf encoding and H.264 decoding.
- checksums.sha256 contains every delivery file.

- [ ] **Step 5: Verify Windows viewer UI and process cleanup**

Launch artifacts/windows/BorayMstsc.exe. Confirm the main title is BorayMstsc, both 共享本机屏幕 and 观看另一台电脑 sections exist, local sharing starts automatically, tray double-click restores the window, and `Ctrl+Alt+B` restores it after hiding. Then run:

~~~powershell
Get-ItemPropertyValue 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name BorayMstsc
Test-Path (Join-Path $env:LOCALAPPDATA 'BorayMstsc\pair-code.dat')
~~~

Expected: the Run value is a quoted absolute BorayMstsc.exe path followed by `--autostart`, and the protected pair-code file exists. Do not print or decode the file. Close via the tray Exit command and run:

~~~powershell
Get-Process BorayMstsc,ffmpeg -ErrorAction SilentlyContinue
~~~

Expected: no BorayMstsc or owned ffmpeg process remains.

- [ ] **Step 6: Verify APK compatibility and checksums**

~~~powershell
.tools/android-sdk/build-tools/36.0.0/aapt2.exe dump badging artifacts/android/BorayMstsc-debug.apk
.tools/android-sdk/build-tools/36.0.0/apksigner.bat verify --verbose artifacts/android/BorayMstsc-debug.apk
Get-Content artifacts/checksums.sha256
~~~

Expected: applicationId remains com.boray.lanscreen, application label is BorayMstsc, APK signature verification succeeds, and recomputed SHA-256 values match.

- [ ] **Step 7: Commit Task 8**

~~~powershell
git add scripts/build-all.ps1 README.md docs/BUILD.md docs/TESTING.md artifacts/checksums.sha256
git commit -m "build: package BorayMstsc three-end sharing"
~~~

---

### Task 9: Same-Hotspot Three-Device and Restart Acceptance

**Files:**
- Modify: docs/TESTING.md

**Interfaces:**
- Consumes: BorayMstsc-Windows-x64.zip on A and B, BorayMstsc-debug.apk on C.
- Produces: dated, evidence-based three-device acceptance results.

- [ ] **Step 1: Record the test topology before launching**

On A and B run:

~~~powershell
Get-NetIPConfiguration | Select-Object InterfaceAlias,IPv4Address,IPv4DefaultGateway
$peerIpv4 = Read-Host '输入另一台电脑在 BorayMstsc 中显示的 IPv4'
Test-NetConnection -ComputerName $peerIpv4 -Port 51900
~~~

Record A IP, B IP, hotspot gateway, Windows versions, Wi-Fi profile, and test date in docs/TESTING.md. Do not record pairing codes or tokens.

- [ ] **Step 2: Verify A to B viewing**

Start sharing on A. Enter A IP and current A code on B. Pass only if B opens ViewerWindow, preserves aspect ratio, and shows changing A desktop content without persistent corruption.

- [ ] **Step 3: Verify simultaneous B to C viewing**

While B continues watching A, start sharing on B and connect C using B IP and B code. Pass only if C shows the real B primary display and the moving A ViewerWindow is visible inside it.

- [ ] **Step 4: Verify independent failure boundaries**

Perform these actions one at a time and record each result:

1. Stop A sharing: B reports upstream disconnected while C continues viewing B.
2. Reconnect B to A: B resumes viewing without restarting B sharing.
3. Disconnect C: B continues viewing A.
4. Reconnect C to B: C resumes without reconnecting B to A.
5. Enter a wrong code from B and from C: neither unauthorized viewer receives video.

- [ ] **Step 5: Verify hotspot and Internet behavior**

With both streams active, on A and B run one HTTP probe and record success:

~~~powershell
curl.exe --silent --show-error --max-time 10 http://www.msftconnecttest.com/connecttest.txt
~~~

Disconnect and reconnect the phone hotspot once. Pass only if both applications report disconnection without changing adapter, route, DNS, proxy, or VPN settings, each enabled local sharing service automatically listens again on its current private IPv4, and the upstream Windows viewing connection remains manual. If the hotspot assigns a different IPv4, use the newly displayed address; do not claim address persistence.

- [ ] **Step 6: Verify Windows restart and login startup**

On A, visually note whether the current pair code remains the same without writing it into docs/TESTING.md. Restart Windows and log into the same user account. Pass only if BorayMstsc starts without opening the main window, remains visible in the tray and Task Manager, automatically starts local sharing when the hotspot address is available, and shows the same pair code when opened with `Ctrl+Alt+B`.

From B, connect to A using A's current IPv4 and the previously known code. If the hotspot assigned a different IPv4, update only the address. Pass only if video resumes without generating or communicating a new pair code. Confirm the program did not configure Windows auto-login and cannot stream before the user logs in.

- [ ] **Step 7: Run the 30-minute stability test**

Every five minutes record BorayMstsc and ffmpeg CPU, working set, link status, and whether latency is growing. At the end, exit A and B through the tray and confirm no owned ffmpeg remains. Mark any unperformed check NOT RUN; do not infer a pass from automated tests.

- [ ] **Step 8: Commit the acceptance record**

~~~powershell
git add docs/TESTING.md
git commit -m "test: record three-device hotspot acceptance"
~~~

---

## Final Verification Gate

- [ ] Run git diff --check and confirm a clean worktree.
- [ ] Run the full Windows solution tests in Release and record the total and failures.
- [ ] Run Android testDebugUnitTest, lintDebug, assembleDebug, and assembleRelease.
- [ ] Run scripts/build-all.ps1 from a clean artifacts directory.
- [ ] Verify BorayMstsc.exe product metadata, window title, and dual-role controls.
- [ ] Verify current-user Run registration, minimized tray startup, DPAPI pair-code reuse, single-instance behavior, tray double-click, and `Ctrl+Alt+B` restore.
- [ ] Verify the process remains visible in Task Manager and no monitoring-evasion or hidden-service behavior was added.
- [ ] Verify H.264 encoder and decoder capability in the bundled FFmpeg.
- [ ] Verify APK applicationId, label, signature, and SDK levels.
- [ ] Recompute every SHA-256 entry.
- [ ] Report the three-device items as PASS, FAIL, or NOT RUN with dated evidence.
- [ ] Request code review before merging the feature branch.
- [ ] After final review and fixes, fetch `https://github.com/GOLDTEAM-BORAY/MimoRemote.git`, confirm remote `main` is not being rewritten, and push `HEAD` to `refs/heads/codex/boraymstsc-three-end` without `--force`.
