using System.Net;
using LanScreen.Server.Core.Hosting;
using LanScreen.Server.Core.Network;
using LanScreen.Server.Core.Tests.Viewer;
using LanScreen.Server.Core.Ui;
using LanScreen.Server.Core.Viewer;

namespace LanScreen.Server.Core.Tests.Integration;

public sealed class DualRoleSessionTests
{
    [Fact]
    public async Task UpstreamViewerAndDownstreamBroadcasterStopIndependently()
    {
        await using var upstreamA =
            await ScreenWebSocketClientTests.ViewerHostFixture.StartAsync();
        using var httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        await using var viewerB = CreateViewerWithRealClientsAndFakeDecoder(httpClient);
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

    private static RemoteViewerController CreateViewerWithRealClientsAndFakeDecoder(
        HttpClient httpClient) =>
        new(
            new RemotePairingClient(httpClient),
            new ScreenWebSocketClient(),
            new SequenceDecoderFactory(new FakeDecoder(), new FakeDecoder()));

    private static ScreenCastController CreateBroadcasterWithFakeHost() =>
        new(
            new FixedAddressProvider([IPAddress.Parse("192.168.43.20")]),
            new FakeHostFactory(),
            "123456");

    private sealed class FixedAddressProvider(
        IReadOnlyList<IPAddress> addresses) : ILanAddressProvider
    {
        public IReadOnlyList<IPAddress> GetCandidateAddresses() => addresses;
    }

    private sealed class FakeHostFactory : IScreenCastHostFactory
    {
        public IScreenCastHost Create(string pairCode)
        {
            Assert.Equal("123456", pairCode);
            return new FakeHost();
        }
    }

    private sealed class FakeHost : IScreenCastHost
    {
        public event Action<bool>? ViewerConnectionChanged
        {
            add { }
            remove { }
        }

        public Uri BaseAddress { get; private set; } = new("http://127.0.0.1");

        public bool IsViewerConnected => false;

        public Task StartAsync(
            IPAddress address,
            int port,
            CancellationToken cancellationToken)
        {
            BaseAddress = new Uri($"http://{address}:{port}");
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class SequenceDecoderFactory(params IVideoDecoder[] decoders)
        : IVideoDecoderFactory
    {
        private readonly Queue<IVideoDecoder> _decoders = new(decoders);

        public IVideoDecoder Create() => _decoders.Dequeue();
    }

    private sealed class FakeDecoder : IVideoDecoder
    {
        private readonly TaskCompletionSource _completion =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Completion => _completion.Task;

        public Task StartAsync(
            StreamMetadata metadata,
            IDecodedFrameSink sink,
            CancellationToken cancellationToken) => Task.CompletedTask;

        public ValueTask WriteAsync(
            ReadOnlyMemory<byte> h264,
            CancellationToken cancellationToken) => ValueTask.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken = default)
        {
            _completion.TrySetResult();
            return Task.CompletedTask;
        }

        public async ValueTask DisposeAsync()
        {
            await StopAsync();
        }
    }
}
