# LAN Screen Casting Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Build a Windows x64 background screen broadcaster and an installable Android APK that displays the Windows primary screen over the phone-hosted LAN without using an Internet service.

**Architecture:** A .NET 8 WPF process captures the primary desktop through a bundled FFmpeg executable, encodes H.264/Annex-B through Media Foundation, and publishes authenticated access units over an ASP.NET Core WebSocket endpoint. A Kotlin Android client pairs through HTTP, receives framed H.264 messages through OkHttp WebSocket, and decodes them to a `SurfaceView` using `MediaCodec`.

**Tech Stack:** .NET 8, WPF, ASP.NET Core/Kestrel, xUnit; FFmpeg `gdigrab` and `h264_mf`; Android API 26+, Kotlin with AGP 9.2.0, Gradle 9.4.1, JDK 17, OkHttp 4.12.0, JUnit 4.13.2.

## Global Constraints

- Windows target is Windows 10/11 x64; Android minimum is API 26.
- The first release captures only the primary display and allows one viewer.
- Default stream is 1920×1080, 15 FPS, 6 Mbps, H.264, with a two-second keyframe interval.
- The phone is view-only: no control, audio, file transfer, clipboard, recording, cloud relay, telemetry, or autostart.
- The network endpoint is TCP port 51900 on a LAN IPv4 address.
- Pair codes contain exactly six digits, rotate on every server process start, and five failures from one IP block attempts for 60 seconds.
- Session tokens are random, memory-only, and expire when the Windows process exits.
- Application-layer traffic is not encrypted; documentation must state that access security relies on the phone hotspot's WPA2/WPA3 configuration.
- No test, log, or diagnostic artifact may contain captured screen images or full session tokens.
- The repository remains self-contained: build scripts download tools into `.tools/`, while generated tools and outputs stay ignored by Git.

---

## Planned File Structure

```text
LanScreen.sln
Directory.Build.props
.gitignore
src/windows/LanScreen.Protocol/        # Binary video protocol only
src/windows/LanScreen.Server.Core/     # Pairing, networking, FFmpeg, stream orchestration
src/windows/LanScreen.Server/          # WPF UI, tray icon, app lifecycle
tests/windows/LanScreen.Protocol.Tests/
tests/windows/LanScreen.Server.Core.Tests/
src/android/                           # Native Android Gradle project
src/android/app/src/main/java/com/boray/lanscreen/
src/android/app/src/test/java/com/boray/lanscreen/
scripts/bootstrap-android.ps1
scripts/bootstrap-ffmpeg.ps1
scripts/build-all.ps1
docs/BUILD.md
docs/TESTING.md
third-party/FFmpeg-LICENSE.txt
third-party/FFmpeg-SOURCE.txt
```

## Task 1: Solution Skeleton and Binary Protocol

**Files:**
- Create: `.gitignore`
- Create: `Directory.Build.props`
- Create: `LanScreen.sln`
- Create: `src/windows/LanScreen.Protocol/LanScreen.Protocol.csproj`
- Create: `src/windows/LanScreen.Protocol/VideoPacket.cs`
- Create: `src/windows/LanScreen.Protocol/VideoPacketCodec.cs`
- Create: `tests/windows/LanScreen.Protocol.Tests/LanScreen.Protocol.Tests.csproj`
- Create: `tests/windows/LanScreen.Protocol.Tests/VideoPacketCodecTests.cs`

**Interfaces:**
- Produces: `VideoPacket(byte Version, VideoPacketFlags Flags, ushort Width, ushort Height, long PresentationTimeUs, ReadOnlyMemory<byte> Payload)`.
- Produces: `VideoPacketCodec.Encode(VideoPacket) -> byte[]` and `VideoPacketCodec.Decode(ReadOnlySpan<byte>) -> VideoPacket`.
- Protocol header is 24 bytes: ASCII `LSC1`, version, flags, header length, width, height, signed PTS microseconds, unsigned payload length; all multibyte integers are big-endian.

- [ ] **Step 1: Create the solution and failing protocol tests**

```csharp
[Fact]
public void Encode_then_decode_preserves_packet_fields()
{
    var packet = new VideoPacket(1, VideoPacketFlags.KeyFrame | VideoPacketFlags.CodecConfig,
        1920, 1080, 123_456, new byte[] { 0, 0, 0, 1, 0x67 });

    var decoded = VideoPacketCodec.Decode(VideoPacketCodec.Encode(packet));

    Assert.Equal(packet.Version, decoded.Version);
    Assert.Equal(packet.Flags, decoded.Flags);
    Assert.Equal(packet.Width, decoded.Width);
    Assert.Equal(packet.Height, decoded.Height);
    Assert.Equal(packet.PresentationTimeUs, decoded.PresentationTimeUs);
    Assert.Equal(packet.Payload.ToArray(), decoded.Payload.ToArray());
}

[Fact]
public void Decode_rejects_payload_length_mismatch()
{
    var bytes = new byte[VideoPacketCodec.HeaderLength];
    "LSC1"u8.CopyTo(bytes);
    bytes[4] = 1;
    BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(6), VideoPacketCodec.HeaderLength);
    BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(20), 1);

    Assert.Throws<InvalidDataException>(() => VideoPacketCodec.Decode(bytes));
}
```

- [ ] **Step 2: Run the test and verify RED**

Run: `dotnet test tests/windows/LanScreen.Protocol.Tests/LanScreen.Protocol.Tests.csproj`

Expected: compilation fails because `VideoPacket`, `VideoPacketFlags`, and `VideoPacketCodec` do not exist.

- [ ] **Step 3: Implement the minimal protocol types and codec**

```csharp
[Flags]
public enum VideoPacketFlags : byte { None = 0, KeyFrame = 1, CodecConfig = 2 }

public sealed record VideoPacket(
    byte Version,
    VideoPacketFlags Flags,
    ushort Width,
    ushort Height,
    long PresentationTimeUs,
    ReadOnlyMemory<byte> Payload);
```

`Encode` writes exactly 24 header bytes then the payload. `Decode` validates magic, version `1`, header length `24`, positive dimensions, and exact payload length before creating the record.

- [ ] **Step 4: Run protocol tests and verify GREEN**

Run: `dotnet test tests/windows/LanScreen.Protocol.Tests/LanScreen.Protocol.Tests.csproj --configuration Release`

Expected: all tests pass with zero warnings.

- [ ] **Step 5: Commit**

```powershell
git add .gitignore Directory.Build.props LanScreen.sln src/windows/LanScreen.Protocol tests/windows/LanScreen.Protocol.Tests
git commit -m "feat: define screen stream protocol"
```

## Task 2: Pairing, Rate Limiting, and LAN Address Selection

**Files:**
- Create: `src/windows/LanScreen.Server.Core/LanScreen.Server.Core.csproj`
- Create: `src/windows/LanScreen.Server.Core/Auth/PairingService.cs`
- Create: `src/windows/LanScreen.Server.Core/Auth/PairingResult.cs`
- Create: `src/windows/LanScreen.Server.Core/Network/ILanAddressProvider.cs`
- Create: `src/windows/LanScreen.Server.Core/Network/LanAddressProvider.cs`
- Create: `tests/windows/LanScreen.Server.Core.Tests/LanScreen.Server.Core.Tests.csproj`
- Create: `tests/windows/LanScreen.Server.Core.Tests/Auth/PairingServiceTests.cs`
- Create: `tests/windows/LanScreen.Server.Core.Tests/Network/LanAddressProviderTests.cs`

**Interfaces:**
- Produces: `PairingService(string pairCode, TimeProvider timeProvider)`.
- Produces: `PairingResult Pair(string sourceAddress, string submittedCode)` and `bool ValidateToken(string token)`.
- Produces: `IReadOnlyList<IPAddress> ILanAddressProvider.GetCandidateAddresses()`.

- [ ] **Step 1: Write failing pairing and address-filter tests**

```csharp
[Fact]
public void Fifth_bad_code_blocks_source_for_sixty_seconds()
{
    var clock = new FakeTimeProvider();
    var service = new PairingService("123456", clock);
    for (var i = 0; i < 5; i++) service.Pair("192.168.43.1", "000000");

    Assert.Equal(PairingStatus.RateLimited, service.Pair("192.168.43.1", "123456").Status);
    clock.Advance(TimeSpan.FromSeconds(60));
    Assert.Equal(PairingStatus.Success, service.Pair("192.168.43.1", "123456").Status);
}

[Theory]
[InlineData("127.0.0.1", false)]
[InlineData("169.254.1.2", false)]
[InlineData("192.168.43.20", true)]
[InlineData("10.0.0.8", true)]
public void Address_filter_accepts_only_usable_ipv4(string value, bool expected)
{
    Assert.Equal(expected, LanAddressProvider.IsUsable(IPAddress.Parse(value)));
}
```

- [ ] **Step 2: Run the tests and verify RED**

Run: `dotnet test tests/windows/LanScreen.Server.Core.Tests/LanScreen.Server.Core.Tests.csproj`

Expected: compilation fails because pairing and address-provider types do not exist.

- [ ] **Step 3: Implement minimal pairing and address selection**

```csharp
public PairingResult Pair(string sourceAddress, string submittedCode)
{
    var state = GetAttemptState(sourceAddress);
    if (state.BlockedUntil > _time.GetUtcNow()) return PairingResult.RateLimited(state.BlockedUntil);
    if (!CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(_pairCode), Encoding.ASCII.GetBytes(submittedCode)))
        return RegisterFailure(state);

    var token = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
    _validTokens.Add(token);
    state.Clear();
    return PairingResult.Success(token);
}
```

`LanAddressProvider` enumerates operational interfaces with an IPv4 gateway, excludes loopback, link-local, tunnel, and virtual-interface descriptions, and returns stable sorted candidates.

- [ ] **Step 4: Run core tests and verify GREEN**

Run: `dotnet test tests/windows/LanScreen.Server.Core.Tests/LanScreen.Server.Core.Tests.csproj --configuration Release`

Expected: all pairing and networking tests pass.

- [ ] **Step 5: Commit**

```powershell
git add src/windows/LanScreen.Server.Core tests/windows/LanScreen.Server.Core.Tests LanScreen.sln
git commit -m "feat: add LAN pairing and address selection"
```

## Task 3: H.264 Annex-B Parsing and FFmpeg Encoder Process

**Files:**
- Create: `src/windows/LanScreen.Server.Core/Video/H264AccessUnit.cs`
- Create: `src/windows/LanScreen.Server.Core/Video/H264AnnexBParser.cs`
- Create: `src/windows/LanScreen.Server.Core/Video/StreamSettings.cs`
- Create: `src/windows/LanScreen.Server.Core/Video/IVideoEncoder.cs`
- Create: `src/windows/LanScreen.Server.Core/Video/FfmpegVideoEncoder.cs`
- Create: `src/windows/LanScreen.Server.Core/Video/FfmpegCommandBuilder.cs`
- Create: `tests/windows/LanScreen.Server.Core.Tests/Video/H264AnnexBParserTests.cs`
- Create: `tests/windows/LanScreen.Server.Core.Tests/Video/FfmpegCommandBuilderTests.cs`
- Create: `scripts/bootstrap-ffmpeg.ps1`
- Create: `third-party/FFmpeg-SOURCE.txt`
- Create: `third-party/FFmpeg-LICENSE.txt`

**Interfaces:**
- Produces: `IAsyncEnumerable<H264AccessUnit> IVideoEncoder.EncodeAsync(StreamSettings, CancellationToken)`.
- Produces: `IReadOnlyList<string> FfmpegCommandBuilder.Build(StreamSettings settings, string outputTarget)`.
- Consumes: FFmpeg Annex-B stdout containing AUD NAL units inserted by `h264_metadata=aud=insert`.

- [ ] **Step 1: Write failing Annex-B and command tests**

```csharp
[Fact]
public void Parser_groups_nals_between_access_unit_delimiters()
{
    byte[] stream = [
        0,0,0,1,0x09,0xF0,
        0,0,0,1,0x67,0x01,
        0,0,0,1,0x68,0x02,
        0,0,0,1,0x65,0x03,
        0,0,0,1,0x09,0xF0,
        0,0,0,1,0x41,0x04,
        0,0,0,1,0x09,0xF0];

    var units = H264AnnexBParser.ParseComplete(stream);

    Assert.Equal(2, units.Count);
    Assert.True(units[0].IsKeyFrame);
    Assert.True(units[0].ContainsCodecConfig);
    Assert.False(units[1].IsKeyFrame);
}

[Fact]
public void Command_uses_primary_desktop_and_media_foundation_h264()
{
    var args = FfmpegCommandBuilder.Build(StreamSettings.Default, "pipe:1");
    Assert.Contains("gdigrab", args);
    Assert.Contains("desktop", args);
    Assert.Contains("h264_mf", args);
    Assert.Contains("display_remoting", args);
    Assert.Contains("h264_metadata=aud=insert", args);
}
```

- [ ] **Step 2: Run video tests and verify RED**

Run: `dotnet test tests/windows/LanScreen.Server.Core.Tests/LanScreen.Server.Core.Tests.csproj --filter "FullyQualifiedName~Video"`

Expected: compilation fails because parser, settings, and command builder do not exist.

- [ ] **Step 3: Implement the streaming parser and command builder**

The command builder emits the following equivalent argument sequence without shell interpolation:

```text
-hide_banner -loglevel warning -f gdigrab -framerate 15 -i desktop
-vf scale=1920:1080:force_original_aspect_ratio=decrease,pad=1920:1080:(ow-iw)/2:(oh-ih)/2,format=nv12
-an -c:v h264_mf -rate_control cbr -scenario display_remoting -b:v 6000000
-g 30 -bf 0 -bsf:v h264_metadata=aud=insert -f h264 pipe:1
```

`FfmpegVideoEncoder` launches `.tools/ffmpeg/ffmpeg.exe` with redirected stdout/stderr, parses stdout incrementally without unbounded buffering, surfaces stderr in a bounded diagnostic ring, and kills only its own child process tree when cancelled.

- [ ] **Step 4: Run video tests and an FFmpeg capability probe**

Run: `dotnet test tests/windows/LanScreen.Server.Core.Tests/LanScreen.Server.Core.Tests.csproj --filter "FullyQualifiedName~Video" --configuration Release`

Run after bootstrap: `.\.tools\ffmpeg\ffmpeg.exe -hide_banner -encoders`

Expected: tests pass; output contains `h264_mf`. If `h264_mf` is absent, bootstrap fails with a clear compatibility message instead of creating an incomplete tool cache.

- [ ] **Step 5: Commit**

```powershell
git add src/windows/LanScreen.Server.Core/Video tests/windows/LanScreen.Server.Core.Tests/Video scripts/bootstrap-ffmpeg.ps1 third-party
git commit -m "feat: add desktop H264 encoder pipeline"
```

## Task 4: Authenticated HTTP and WebSocket Stream Host

**Files:**
- Create: `src/windows/LanScreen.Server.Core/Hosting/ScreenCastHost.cs`
- Create: `src/windows/LanScreen.Server.Core/Hosting/ScreenCastState.cs`
- Create: `src/windows/LanScreen.Server.Core/Hosting/PairRequest.cs`
- Create: `src/windows/LanScreen.Server.Core/Hosting/PairResponse.cs`
- Create: `src/windows/LanScreen.Server.Core/Hosting/StatusResponse.cs`
- Create: `src/windows/LanScreen.Server.Core/Hosting/StreamBroadcaster.cs`
- Create: `tests/windows/LanScreen.Server.Core.Tests/Hosting/ScreenCastHostTests.cs`
- Create: `tests/windows/LanScreen.Server.Core.Tests/Hosting/StreamBroadcasterTests.cs`

**Interfaces:**
- Produces: `Task ScreenCastHost.StartAsync(IPAddress address, int port, CancellationToken)` and `Task StopAsync()`.
- Consumes: `PairingService`, `IVideoEncoder`, and `VideoPacketCodec`.
- Produces endpoints `POST /api/pair`, `GET /api/status`, and `GET /stream`.

- [ ] **Step 1: Write failing in-memory host tests**

```csharp
[Fact]
public async Task Pair_returns_token_only_for_current_code()
{
    await using var fixture = await HostFixture.StartAsync(pairCode: "123456");
    Assert.Equal(HttpStatusCode.Unauthorized,
        (await fixture.Client.PostAsJsonAsync("/api/pair", new { code = "000000" })).StatusCode);

    var response = await fixture.Client.PostAsJsonAsync("/api/pair", new { code = "123456" });
    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    Assert.False(string.IsNullOrWhiteSpace((await response.Content.ReadFromJsonAsync<PairResponse>())!.Token));
}

[Fact]
public async Task Stream_rejects_missing_token()
{
    await using var fixture = await HostFixture.StartAsync(pairCode: "123456");
    var exception = await Assert.ThrowsAsync<WebSocketException>(() => fixture.ConnectStreamAsync(token: null));
    Assert.Contains("401", exception.Message);
}
```

- [ ] **Step 2: Run hosting tests and verify RED**

Run: `dotnet test tests/windows/LanScreen.Server.Core.Tests/LanScreen.Server.Core.Tests.csproj --filter "FullyQualifiedName~Hosting"`

Expected: compilation fails because hosting types and fixture do not exist.

- [ ] **Step 3: Implement endpoints and single-viewer broadcaster**

```csharp
app.MapPost("/api/pair", (PairRequest request, HttpContext context, PairingService pairing) =>
{
    var source = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    return PairingHttpResult.From(pairing.Pair(source, request.Code));
});

app.Map("/stream", async context =>
{
    if (!TryReadBearerToken(context, out var token) || !pairing.ValidateToken(token))
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return;
    }
    await broadcaster.AcceptAsync(context, context.RequestAborted);
});
```

`StreamBroadcaster` permits one active socket, waits for an IDR containing or prepended with cached SPS/PPS, sends metadata JSON once, encodes each `H264AccessUnit` as one WebSocket binary message, sends a ping control JSON every five seconds, and ends the session after 15 seconds without a pong.

- [ ] **Step 4: Run all Windows tests and verify GREEN**

Run: `dotnet test LanScreen.sln --configuration Release`

Expected: all protocol, pairing, parser, and hosting tests pass.

- [ ] **Step 5: Commit**

```powershell
git add src/windows/LanScreen.Server.Core/Hosting tests/windows/LanScreen.Server.Core.Tests/Hosting
git commit -m "feat: host authenticated screen stream"
```

## Task 5: WPF Window, Tray Lifecycle, and Windows Publish

**Files:**
- Create: `src/windows/LanScreen.Server/LanScreen.Server.csproj`
- Create: `src/windows/LanScreen.Server/App.xaml`
- Create: `src/windows/LanScreen.Server/App.xaml.cs`
- Create: `src/windows/LanScreen.Server/MainWindow.xaml`
- Create: `src/windows/LanScreen.Server/MainWindow.xaml.cs`
- Create: `src/windows/LanScreen.Server/MainViewModel.cs`
- Create: `src/windows/LanScreen.Server/TrayIconController.cs`
- Create: `src/windows/LanScreen.Server/Properties/PublishProfiles/win-x64.pubxml`
- Create: `tests/windows/LanScreen.Server.Core.Tests/Ui/MainWindowStateTests.cs`

**Interfaces:**
- Consumes: `ILanAddressProvider` and `ScreenCastHost`.
- Produces: `MainViewModel.StartCommand`, `StopCommand`, `StatusText`, `AddressText`, `PairCode`, and `IsStreaming`.

- [ ] **Step 1: Write failing view-state tests**

```csharp
[Fact]
public async Task Start_without_lan_address_shows_actionable_error()
{
    var vm = ViewModelFixture.Create(addresses: []);
    await vm.StartAsync();
    Assert.Equal("未检测到可用的局域网 IPv4 地址，请先将电脑连接到手机热点。", vm.StatusText);
    Assert.False(vm.IsStreaming);
}

[Fact]
public async Task Stop_returns_to_waiting_state()
{
    var vm = ViewModelFixture.Create(addresses: [IPAddress.Parse("192.168.43.20")]);
    await vm.StartAsync();
    await vm.StopAsync();
    Assert.Equal("已停止", vm.StatusText);
}
```

- [ ] **Step 2: Run UI state tests and verify RED**

Run: `dotnet test tests/windows/LanScreen.Server.Core.Tests/LanScreen.Server.Core.Tests.csproj --filter "FullyQualifiedName~Ui"`

Expected: compilation fails because the view model does not exist.

- [ ] **Step 3: Implement the minimal WPF application**

The WPF window displays status, `IPv4:51900`, pair code, and fixed quality settings. Closing hides the window; the tray menu exposes open, start/stop, and explicit exit. `App.OnExit` awaits host shutdown and child-encoder termination. The publish profile sets:

```xml
<TargetFramework>net8.0-windows10.0.19041.0</TargetFramework>
<RuntimeIdentifier>win-x64</RuntimeIdentifier>
<SelfContained>true</SelfContained>
<PublishSingleFile>true</PublishSingleFile>
<PublishTrimmed>false</PublishTrimmed>
```

- [ ] **Step 4: Run tests, build, and publish**

Run: `dotnet test LanScreen.sln --configuration Release`

Run: `dotnet build src/windows/LanScreen.Server/LanScreen.Server.csproj --configuration Release --runtime win-x64`

Run: `dotnet publish src/windows/LanScreen.Server/LanScreen.Server.csproj --configuration Release --runtime win-x64 --self-contained true -p:PublishDir=..\..\..\artifacts\windows\`

Expected: tests, build, and publish exit zero; `artifacts/windows/LanScreen.Server.exe` exists.

- [ ] **Step 5: Commit**

```powershell
git add src/windows/LanScreen.Server tests/windows/LanScreen.Server.Core.Tests/Ui LanScreen.sln
git commit -m "feat: add Windows tray broadcaster"
```

## Task 6: Android Project, Validation, and Protocol Parser

**Files:**
- Create: `src/android/settings.gradle.kts`
- Create: `src/android/build.gradle.kts`
- Create: `src/android/gradle.properties`
- Create: `src/android/app/build.gradle.kts`
- Create: `src/android/app/src/main/AndroidManifest.xml`
- Create: `src/android/app/src/main/java/com/boray/lanscreen/ConnectionSettings.kt`
- Create: `src/android/app/src/main/java/com/boray/lanscreen/protocol/VideoPacket.kt`
- Create: `src/android/app/src/main/java/com/boray/lanscreen/protocol/VideoPacketCodec.kt`
- Create: `src/android/app/src/test/java/com/boray/lanscreen/ConnectionSettingsTest.kt`
- Create: `src/android/app/src/test/java/com/boray/lanscreen/protocol/VideoPacketCodecTest.kt`
- Create: `scripts/bootstrap-android.ps1`

**Interfaces:**
- Produces: `ConnectionSettings.validate(ip: String, port: String, code: String): ValidationResult`.
- Produces: `VideoPacketCodec.decode(bytes: ByteArray): VideoPacket`, matching the 24-byte .NET protocol exactly.

- [ ] **Step 1: Bootstrap JDK 17, Android SDK, and Gradle wrapper locally**

`scripts/bootstrap-android.ps1` downloads archives only to `.tools/downloads`, verifies hard-coded SHA-256 values, extracts to `.tools/jdk` and `.tools/android-sdk`, installs `platforms;android-36`, `build-tools;36.0.0`, and creates Gradle 9.4.1 wrapper files. It writes no system environment variables.

Run: `powershell -NoProfile -ExecutionPolicy Bypass -File scripts/bootstrap-android.ps1`

Expected: `.tools/jdk/bin/java.exe`, `.tools/android-sdk/platform-tools/adb.exe`, and `src/android/gradlew.bat` exist.

- [ ] **Step 2: Write failing Android validation and shared-vector tests**

```kotlin
@Test fun `connection input requires lan IPv4 and six digit code`() {
    assertTrue(ConnectionSettings.validate("192.168.43.20", "51900", "123456").isValid)
    assertFalse(ConnectionSettings.validate("example.com", "51900", "123456").isValid)
    assertFalse(ConnectionSettings.validate("192.168.43.20", "51900", "12345").isValid)
}

@Test fun `decode reads network byte order shared vector`() {
    val packet = VideoPacketCodec.decode(SHARED_PACKET_VECTOR)
    assertEquals(1920, packet.width)
    assertEquals(1080, packet.height)
    assertEquals(123456L, packet.presentationTimeUs)
    assertTrue(packet.isKeyFrame)
    assertArrayEquals(byteArrayOf(0, 0, 0, 1, 0x67), packet.payload)
}
```

- [ ] **Step 3: Run Android unit tests and verify RED**

Run from `src/android`: `.\gradlew.bat testDebugUnitTest`

Expected: Kotlin compilation fails because validation and protocol classes do not exist.

- [ ] **Step 4: Implement validation and decoder**

`ConnectionSettings` accepts only RFC1918 IPv4 values, port range `1..65535`, and exactly six ASCII digits. `VideoPacketCodec` uses `ByteBuffer.order(ByteOrder.BIG_ENDIAN)`, validates `LSC1`, version `1`, header size `24`, positive dimensions, and exact payload length.

- [ ] **Step 5: Run Android unit tests and verify GREEN**

Run from `src/android`: `.\gradlew.bat testDebugUnitTest`

Expected: all JVM unit tests pass.

- [ ] **Step 6: Commit**

```powershell
git add src/android scripts/bootstrap-android.ps1
git commit -m "feat: add Android protocol foundation"
```

## Task 7: Android Pairing, WebSocket, MediaCodec, and UI

**Files:**
- Create: `src/android/app/src/main/java/com/boray/lanscreen/network/PairingClient.kt`
- Create: `src/android/app/src/main/java/com/boray/lanscreen/network/ScreenWebSocket.kt`
- Create: `src/android/app/src/main/java/com/boray/lanscreen/player/AccessUnitQueue.kt`
- Create: `src/android/app/src/main/java/com/boray/lanscreen/player/H264Decoder.kt`
- Create: `src/android/app/src/main/java/com/boray/lanscreen/MainActivity.kt`
- Create: `src/android/app/src/main/res/layout/activity_main.xml`
- Create: `src/android/app/src/main/res/layout/view_connection.xml`
- Create: `src/android/app/src/main/res/layout/view_player.xml`
- Create: `src/android/app/src/main/res/values/strings.xml`
- Create: `src/android/app/src/main/res/values/themes.xml`
- Create: `src/android/app/src/test/java/com/boray/lanscreen/player/AccessUnitQueueTest.kt`
- Create: `src/android/app/src/test/java/com/boray/lanscreen/network/ConnectionStateTest.kt`

**Interfaces:**
- Consumes: `ConnectionSettings` and `VideoPacketCodec`.
- Produces: `suspend fun PairingClient.pair(settings): PairResult`.
- Produces: `ScreenWebSocket.connect(url, token, listener)` and `disconnect()`.
- Produces: `H264Decoder.start(surface, width, height)`, `queue(packet)`, and `stop()`.

- [ ] **Step 1: Write failing queue and state tests**

```kotlin
@Test fun `queue drops backlog through the newest keyframe`() {
    val queue = AccessUnitQueue(maxDurationUs = 2_000_000)
    queue.offer(packet(pts = 0, key = true))
    queue.offer(packet(pts = 1_000_000, key = false))
    queue.offer(packet(pts = 2_500_000, key = true))
    queue.offer(packet(pts = 2_600_000, key = false))
    assertEquals(2_500_000, queue.take().presentationTimeUs)
}

@Test fun `authentication failure returns to connection screen with message`() {
    val state = ConnectionStateMachine()
    state.connect()
    state.authenticationFailed()
    assertEquals(ConnectionScreen("配对码错误"), state.current)
}
```

- [ ] **Step 2: Run Android tests and verify RED**

Run from `src/android`: `.\gradlew.bat testDebugUnitTest`

Expected: compilation fails because queue and state-machine classes do not exist.

- [ ] **Step 3: Implement pairing and WebSocket transport**

`PairingClient` posts JSON to `http://<ip>:<port>/api/pair` with 10-second connect/read timeouts. `ScreenWebSocket` connects to `ws://<ip>:<port>/stream` with `Authorization: Bearer <token>`, answers server ping JSON with pong JSON, and maps HTTP/WebSocket failures to Chinese connection-state messages. Tokens remain in memory and logs redact them.

- [ ] **Step 4: Implement `MediaCodec` decoder and backlog policy**

```kotlin
val format = MediaFormat.createVideoFormat(MediaFormat.MIMETYPE_VIDEO_AVC, width, height)
codec = MediaCodec.createDecoderByType(MediaFormat.MIMETYPE_VIDEO_AVC).apply {
    configure(format, surface, null, 0)
    start()
}
```

The decoder worker waits for codec configuration plus IDR, queues complete Annex-B access units with microsecond PTS, drains output buffers with rendering enabled, rebuilds on dimension change, and releases codec/thread resources on disconnect or `Activity.onStop`.

- [ ] **Step 5: Implement the two-screen Android UI**

The connection view contains IP, fixed default port `51900`, six-digit numeric pair code, connect button, and status text. It saves only IP and port in `SharedPreferences`. The player view uses `SurfaceView`, preserves aspect ratio, toggles controls on tap, enters immersive mode in landscape, and exposes an explicit disconnect action.

- [ ] **Step 6: Run tests, Lint, and APK builds**

Run from `src/android`: `.\gradlew.bat testDebugUnitTest lintDebug assembleDebug assembleRelease`

Expected: unit tests and Lint pass; both APK tasks exit zero; unsigned Release and installable Debug APK files exist under `app/build/outputs/apk/`.

- [ ] **Step 7: Commit**

```powershell
git add src/android/app
git commit -m "feat: add Android screen viewer"
```

## Task 8: Reproducible Build, Packaging, Documentation, and End-to-End Verification

**Files:**
- Create: `scripts/build-all.ps1`
- Create: `docs/BUILD.md`
- Create: `docs/TESTING.md`
- Create: `README.md`
- Modify: `.gitignore`

**Interfaces:**
- Produces: `artifacts/windows/` self-contained Windows package.
- Produces: `artifacts/android/LanScreen-debug.apk` and `artifacts/checksums.sha256`.

- [ ] **Step 1: Add a failing packaging preflight**

```powershell
$required = @(
  '.tools\ffmpeg\ffmpeg.exe',
  '.tools\jdk\bin\java.exe',
  '.tools\android-sdk\platform-tools\adb.exe'
)
$missing = $required | Where-Object { -not (Test-Path -LiteralPath $_) }
if ($missing) { throw "Missing bootstrapped tools: $($missing -join ', ')" }
```

Run: `powershell -NoProfile -ExecutionPolicy Bypass -File scripts/build-all.ps1`

Expected: fails before implementation because the complete build and artifact copy steps do not yet exist.

- [ ] **Step 2: Implement the full build script and documentation**

`build-all.ps1` runs both bootstrap scripts, `dotnet test`, Windows publish, Android unit tests, Lint and APK build, copies runtime and license files, and creates SHA-256 checksums. `README.md` gives the three-step use flow. `BUILD.md` contains exact offline/rebuild commands. `TESTING.md` contains the hotspot, mobile-data-off, wrong-code, reconnect, orientation, 30-minute soak, CPU/memory observation, and firewall-private-network checks.

- [ ] **Step 3: Run the complete automated verification**

Run: `powershell -NoProfile -ExecutionPolicy Bypass -File scripts/build-all.ps1`

Expected: exit zero; all tests and Lint pass; Windows EXE, FFmpeg license, Android APK, and checksums exist in `artifacts/`.

- [ ] **Step 4: Run Windows smoke checks**

Start `artifacts/windows/LanScreen.Server.exe`, verify it displays a LAN IP, port, six-digit code and 1080p/15 FPS/6 Mbps, minimize it to tray, restore it, then exit and confirm no child `ffmpeg.exe` remains.

- [ ] **Step 5: Run Android and hotspot acceptance when a device is available**

Install with `.\.tools\android-sdk\platform-tools\adb.exe install -r artifacts\android\LanScreen-debug.apk`, turn mobile data off while leaving the hotspot enabled, connect using the displayed IP/code, and record each acceptance result in `docs/TESTING.md`. Run for 30 minutes, rotate the phone, interrupt/re-enable the hotspot, and verify incorrect-code rate limiting.

If no Android device is connected, mark these checks exactly as `NOT RUN — no connected Android device`; do not infer them from JVM tests or a Windows smoke test.

- [ ] **Step 6: Commit**

```powershell
git add .gitignore README.md docs scripts artifacts/checksums.sha256
git commit -m "build: package and document LAN screen casting"
```
