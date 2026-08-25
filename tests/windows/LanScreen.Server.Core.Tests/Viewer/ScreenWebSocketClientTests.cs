using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text.Json;
using LanScreen.Protocol;
using LanScreen.Server.Core.Auth;
using LanScreen.Server.Core.Hosting;
using LanScreen.Server.Core.Video;
using LanScreen.Server.Core.Viewer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LanScreen.Server.Core.Tests.Viewer;

public sealed class ScreenWebSocketClientTests
{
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
        await fixture.WaitForViewerDisconnectedAsync();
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

    [Fact]
    public async Task RunAsyncMapsUnsupportedProtocolVersionToProtocolMismatch()
    {
        await using var fixture = await PingServerFixture.StartAsync(protocolVersion: 2);

        var exception = await Assert.ThrowsAsync<RemoteStreamException>(() =>
            new ScreenWebSocketClient().RunAsync(
                fixture.StreamUri,
                "token",
                new RecordingSink(),
                CancellationToken.None));

        Assert.Equal(RemoteStreamFailure.ProtocolMismatch, exception.Failure);
    }

    private sealed class RecordingSink : IScreenStreamSink
    {
        public event Action? PacketReceived;

        public StreamMetadata? Metadata { get; private set; }

        public VideoPacket? Packet { get; private set; }

        public ValueTask OnMetadataAsync(StreamMetadata metadata, CancellationToken cancellationToken)
        {
            Metadata = metadata;
            return ValueTask.CompletedTask;
        }

        public ValueTask OnPacketAsync(VideoPacket packet, CancellationToken cancellationToken)
        {
            Packet = packet;
            PacketReceived?.Invoke();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class ViewerHostFixture : IAsyncDisposable
    {
        private ViewerHostFixture(ScreenCastHost host, string token)
        {
            Host = host;
            Token = token;
            StreamUri = new UriBuilder(host.BaseAddress) { Scheme = "ws", Path = "/stream" }.Uri;
            RemoteConnectionSettings = new RemoteConnectionSettings(IPAddress.Loopback, StreamUri.Port, "123456");
        }

        public ScreenCastHost Host { get; }

        public string Token { get; }

        public Uri StreamUri { get; }

        public RemoteConnectionSettings RemoteConnectionSettings { get; }

        public static async Task<ViewerHostFixture> StartAsync()
        {
            var host = new ScreenCastHost(
                new PairingService("123456", TimeProvider.System),
                new StreamBroadcaster(new SingleFrameEncoder(), StreamSettings.Default, TimeProvider.System));
            await host.StartAsync(IPAddress.Loopback, 0, CancellationToken.None);

            using var client = new HttpClient { BaseAddress = host.BaseAddress };
            var response = await client.PostAsJsonAsync("/api/pair", new PairRequest("123456"));
            response.EnsureSuccessStatusCode();
            var pairing = await response.Content.ReadFromJsonAsync<PairResponse>();
            return new ViewerHostFixture(host, pairing!.Token);
        }

        public async Task WaitForViewerDisconnectedAsync()
        {
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(2);
            while (Host.IsViewerConnected && DateTime.UtcNow < deadline)
            {
                await Task.Delay(20);
            }

            Assert.False(Host.IsViewerConnected);
        }

        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    private sealed class PingServerFixture : IAsyncDisposable
    {
        private PingServerFixture(WebApplication application, Uri streamUri)
        {
            Application = application;
            StreamUri = streamUri;
        }

        public WebApplication Application { get; }

        public TaskCompletionSource<string> Pong { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Uri StreamUri { get; private set; }

        public static async Task<PingServerFixture> StartAsync(int protocolVersion = 1)
        {
            var builder = CreateLoopbackBuilder();
            var application = builder.Build();
            var fixture = new PingServerFixture(application, new Uri("ws://127.0.0.1/stream"));
            application.UseWebSockets();
            application.Map("/stream", async context =>
            {
                Assert.Equal("Bearer token", context.Request.Headers.Authorization.ToString());
                using var socket = await context.WebSockets.AcceptWebSocketAsync();
                await SendTextAsync(
                    socket,
                    $$"""{"type":"metadata","protocolVersion":{{protocolVersion}},"width":1920,"height":1080,"framesPerSecond":5,"bitRate":6000000,"codec":"video/avc"}""");
                await SendTextAsync(socket, """{"type":"ping"}""");
                fixture.Pong.TrySetResult(await ReceiveTextAsync(socket, context.RequestAborted));
            });
            await application.StartAsync();
            fixture.StreamUri = StreamUri(application);
            return fixture;
        }

        public async ValueTask DisposeAsync()
        {
            await Application.StopAsync();
            await Application.DisposeAsync();
        }
    }

    private sealed class UpgradeFailureFixture : IAsyncDisposable
    {
        private UpgradeFailureFixture(WebApplication application, Uri streamUri)
        {
            Application = application;
            StreamUri = streamUri;
        }

        public WebApplication Application { get; }

        public Uri StreamUri { get; }

        public static async Task<UpgradeFailureFixture> StartAsync(HttpStatusCode statusCode)
        {
            var builder = CreateLoopbackBuilder();
            var application = builder.Build();
            application.Map("/stream", context =>
            {
                context.Response.StatusCode = (int)statusCode;
                return Task.CompletedTask;
            });
            await application.StartAsync();
            return new UpgradeFailureFixture(application, StreamUri(application));
        }

        public async ValueTask DisposeAsync()
        {
            await Application.StopAsync();
            await Application.DisposeAsync();
        }
    }

    private sealed class SingleFrameEncoder : IVideoEncoder
    {
        public async IAsyncEnumerable<H264AccessUnit> EncodeAsync(
            StreamSettings settings,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            yield return new H264AccessUnit(
                new byte[] { 0, 0, 0, 1, 0x09, 0xF0, 0, 0, 0, 1, 0x67, 1, 0, 0, 0, 1, 0x68, 2, 0, 0, 0, 1, 0x65, 3 },
                true,
                true,
                new byte[] { 9, 7, 8, 5 });
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }
    }

    private static WebApplicationBuilder CreateLoopbackBuilder()
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(ScreenWebSocketClientTests).Assembly.GetName().Name,
        });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        return builder;
    }

    private static Uri StreamUri(WebApplication application)
    {
        var server = application.Services.GetRequiredService<IServer>();
        var address = server.Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        return new UriBuilder(address) { Scheme = "ws", Path = "/stream" }.Uri;
    }

    private static Task SendTextAsync(WebSocket socket, string text) =>
        socket.SendAsync(System.Text.Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, CancellationToken.None);

    private static async Task<string> ReceiveTextAsync(WebSocket socket, CancellationToken cancellationToken)
    {
        var buffer = new byte[1024];
        using var content = new MemoryStream();
        WebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(buffer, cancellationToken);
            content.Write(buffer, 0, result.Count);
        }
        while (!result.EndOfMessage);

        return System.Text.Encoding.UTF8.GetString(content.ToArray());
    }
}
