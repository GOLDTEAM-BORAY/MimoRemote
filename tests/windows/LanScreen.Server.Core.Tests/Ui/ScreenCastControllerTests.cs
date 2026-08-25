using System.Net;
using LanScreen.Server.Core.Hosting;
using LanScreen.Server.Core.Network;
using LanScreen.Server.Core.Ui;

namespace LanScreen.Server.Core.Tests.Ui;

public sealed class ScreenCastControllerTests
{
    [Fact]
    public async Task StartWithoutLanAddressShowsActionableError()
    {
        var host = new RecordingHost();
        var controller = new ScreenCastController(
            new FixedAddressProvider([]),
            new FixedHostFactory(host),
            "123456");

        await controller.StartAsync(CancellationToken.None);

        Assert.Equal("未检测到可用的局域网 IPv4 地址，请先将电脑连接到手机热点。", controller.StatusText);
        Assert.False(controller.IsRunning);
        Assert.Equal(0, host.StartCount);
    }

    [Fact]
    public async Task StopReleasesHostAndReturnsToStoppedState()
    {
        var host = new RecordingHost();
        var controller = new ScreenCastController(
            new FixedAddressProvider([IPAddress.Parse("192.168.43.20")]),
            new FixedHostFactory(host),
            "123456");

        await controller.StartAsync(CancellationToken.None);
        await controller.StopAsync(CancellationToken.None);

        Assert.Equal(1, host.StartCount);
        Assert.Equal(IPAddress.Parse("192.168.43.20"), host.LastAddress);
        Assert.Equal(ScreenCastController.DefaultPort, host.LastPort);
        Assert.Equal(1, host.StopCount);
        Assert.Equal("已停止", controller.StatusText);
        Assert.False(controller.IsRunning);
    }

    [Fact]
    public async Task StopFailureStillDisposesOwnedHost()
    {
        var host = new RecordingHost(throwOnStop: true);
        var controller = new ScreenCastController(
            new FixedAddressProvider([IPAddress.Parse("192.168.43.20")]),
            new FixedHostFactory(host),
            "123456");
        await controller.StartAsync(CancellationToken.None);

        await controller.StopAsync(CancellationToken.None);

        Assert.Equal(1, host.StopCount);
        Assert.Equal(1, host.DisposeCount);
        Assert.False(controller.IsRunning);
    }

    [Fact]
    public async Task ViewerConnectionUpdatesVisibleStatus()
    {
        var host = new RecordingHost();
        var controller = new ScreenCastController(
            new FixedAddressProvider([IPAddress.Parse("192.168.43.20")]),
            new FixedHostFactory(host),
            "123456");

        await controller.StartAsync(CancellationToken.None);
        host.SetViewerConnected(true);
        Assert.Equal("正在投屏", controller.StatusText);

        host.SetViewerConnected(false);
        Assert.Equal("等待手机连接", controller.StatusText);
    }

    [Theory]
    [InlineData("000000")]
    [InlineData("123456")]
    [InlineData("999999")]
    public void PairCodeValidationAcceptsSixDigits(string pairCode)
    {
        var controller = new ScreenCastController(
            new FixedAddressProvider([]),
            new FixedHostFactory(new RecordingHost()),
            pairCode);

        Assert.Equal(pairCode, controller.PairCode);
    }

    private sealed class FixedAddressProvider(IReadOnlyList<IPAddress> addresses) : ILanAddressProvider
    {
        public IReadOnlyList<IPAddress> GetCandidateAddresses() => addresses;
    }

    private sealed class FixedHostFactory(IScreenCastHost host) : IScreenCastHostFactory
    {
        public IScreenCastHost Create(string pairCode)
        {
            Assert.Equal("123456", pairCode);
            return host;
        }
    }

    private sealed class RecordingHost(bool throwOnStop = false) : IScreenCastHost
    {
        public event Action<bool>? ViewerConnectionChanged;

        public Uri BaseAddress { get; private set; } = new("http://127.0.0.1");

        public bool IsViewerConnected { get; private set; }

        public int StartCount { get; private set; }

        public int StopCount { get; private set; }

        public int DisposeCount { get; private set; }

        public IPAddress? LastAddress { get; private set; }

        public int LastPort { get; private set; }

        public Task StartAsync(IPAddress address, int port, CancellationToken cancellationToken)
        {
            StartCount++;
            LastAddress = address;
            LastPort = port;
            BaseAddress = new Uri($"http://{address}:{port}");
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken = default)
        {
            StopCount++;
            if (throwOnStop)
            {
                throw new IOException("stop failed");
            }

            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            DisposeCount++;
            return ValueTask.CompletedTask;
        }

        public void SetViewerConnected(bool isConnected)
        {
            IsViewerConnected = isConnected;
            ViewerConnectionChanged?.Invoke(isConnected);
        }
    }
}
