using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text.Json;
using LanScreen.Protocol;
using LanScreen.Server.Core.Auth;
using LanScreen.Server.Core.Hosting;
using LanScreen.Server.Core.Video;

namespace LanScreen.Server.Core.Tests.Hosting;

public sealed class ScreenCastHostTests
{
    [Fact]
    public async Task PairReturnsTokenOnlyForCurrentCode()
    {
        await using var fixture = await HostFixture.StartAsync();

        var denied = await fixture.Client.PostAsJsonAsync("/api/pair", new { code = "000000" });
        var accepted = await fixture.Client.PostAsJsonAsync("/api/pair", new { code = "123456" });
        var result = await accepted.Content.ReadFromJsonAsync<PairResponse>();

        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        Assert.False(string.IsNullOrWhiteSpace(result?.Token));
    }

    [Fact]
    public async Task StreamRejectsMissingTokenBeforeWebSocketUpgrade()
    {
        await using var fixture = await HostFixture.StartAsync();

        var response = await fixture.Client.GetAsync("/stream");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task StatusDoesNotExposePairCode()
    {
        await using var fixture = await HostFixture.StartAsync();

        var json = await fixture.Client.GetStringAsync("/api/status");

        Assert.DoesNotContain("123456", json, StringComparison.Ordinal);
        Assert.DoesNotContain("pairCode", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AuthorizedStreamSkipsDeltaFrameAndSendsFirstDecodableKeyFrame()
    {
        await using var fixture = await HostFixture.StartAsync(new TwoFrameEncoder());
        var pair = await (await fixture.Client.PostAsJsonAsync("/api/pair", new { code = "123456" }))
            .Content.ReadFromJsonAsync<PairResponse>();
        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Authorization", $"Bearer {pair!.Token}");
        await socket.ConnectAsync(fixture.WebSocketUri, CancellationToken.None);

        var metadata = await ReceiveMessageAsync(socket);
        var video = await ReceiveMessageAsync(socket);
        var packet = VideoPacketCodec.Decode(video.Payload);

        Assert.Equal(WebSocketMessageType.Text, metadata.Type);
        Assert.Contains("metadata", JsonDocument.Parse(metadata.Payload).RootElement.GetProperty("type").GetString());
        Assert.Equal(WebSocketMessageType.Binary, video.Type);
        Assert.True(packet.Flags.HasFlag(VideoPacketFlags.KeyFrame));
        Assert.True(packet.Flags.HasFlag(VideoPacketFlags.CodecConfig));
        Assert.Equal(TwoFrameEncoder.KeyFrame, packet.Payload.ToArray());
    }

    private static async Task<ReceivedMessage> ReceiveMessageAsync(ClientWebSocket socket)
    {
        var buffer = new byte[4096];
        using var content = new MemoryStream();
        WebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(buffer, CancellationToken.None);
            content.Write(buffer, 0, result.Count);
        }
        while (!result.EndOfMessage);

        return new ReceivedMessage(result.MessageType, content.ToArray());
    }

    private sealed record ReceivedMessage(WebSocketMessageType Type, byte[] Payload);

    private sealed class TwoFrameEncoder : IVideoEncoder
    {
        public static readonly byte[] KeyFrame = [0, 0, 0, 1, 0x09, 0xF0, 0, 0, 0, 1, 0x67, 1, 0, 0, 0, 1, 0x68, 2, 0, 0, 0, 1, 0x65, 3];

        public async IAsyncEnumerable<H264AccessUnit> EncodeAsync(
            StreamSettings settings,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            yield return new H264AccessUnit(
                new byte[] { 0, 0, 0, 1, 0x09, 0xF0, 0, 0, 0, 1, 0x41, 1 },
                false,
                false,
                new byte[] { 9, 1 });
            yield return new H264AccessUnit(KeyFrame, true, true, new byte[] { 9, 7, 8, 5 });
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }
    }

    private sealed class EmptyEncoder : IVideoEncoder
    {
        public async IAsyncEnumerable<H264AccessUnit> EncodeAsync(
            StreamSettings settings,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.CompletedTask;
            yield break;
        }
    }

    private sealed class HostFixture : IAsyncDisposable
    {
        private HostFixture(ScreenCastHost host)
        {
            Host = host;
            Client = new HttpClient { BaseAddress = host.BaseAddress };
            WebSocketUri = new UriBuilder(host.BaseAddress) { Scheme = "ws", Path = "/stream" }.Uri;
        }

        public ScreenCastHost Host { get; }

        public HttpClient Client { get; }

        public Uri WebSocketUri { get; }

        public static async Task<HostFixture> StartAsync(IVideoEncoder? encoder = null)
        {
            var pairing = new PairingService("123456", TimeProvider.System);
            var broadcaster = new StreamBroadcaster(encoder ?? new EmptyEncoder(), StreamSettings.Default, TimeProvider.System);
            var host = new ScreenCastHost(pairing, broadcaster);
            await host.StartAsync(IPAddress.Loopback, 0, CancellationToken.None);
            return new HostFixture(host);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Host.DisposeAsync();
        }
    }
}
