using System.Net;
using LanScreen.Server.Core.Hosting;
using LanScreen.Server.Core.Network;

namespace LanScreen.Server.Core.Ui;

public sealed class ScreenCastController : IAsyncDisposable
{
    private readonly ILanAddressProvider _addressProvider;
    private readonly IScreenCastHostFactory _hostFactory;
    private IScreenCastHost? _host;

    public ScreenCastController(
        ILanAddressProvider addressProvider,
        IScreenCastHostFactory hostFactory,
        string pairCode)
    {
        _addressProvider = addressProvider ?? throw new ArgumentNullException(nameof(addressProvider));
        _hostFactory = hostFactory ?? throw new ArgumentNullException(nameof(hostFactory));
        if (pairCode is not { Length: 6 } || pairCode.Any(character => character is < '0' or > '9'))
        {
            throw new ArgumentException("Pair code must contain exactly six digits.", nameof(pairCode));
        }

        PairCode = pairCode;
    }

    public const int DefaultPort = 51900;

    public event EventHandler? StateChanged;

    public string PairCode { get; }

    public string StatusText { get; private set; } = "未启动";

    public string AddressText { get; private set; } = "—";

    public bool IsRunning { get; private set; }

    public bool IsBusy { get; private set; }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (IsRunning || IsBusy)
        {
            return;
        }

        IsBusy = true;
        StatusText = "正在启动…";
        NotifyStateChanged();

        try
        {
            var address = SelectAddress(_addressProvider.GetCandidateAddresses());
            if (address is null)
            {
                StatusText = "未检测到可用的局域网 IPv4 地址，请先将电脑连接到手机热点。";
                return;
            }

            var host = _hostFactory.Create(PairCode);
            host.ViewerConnectionChanged += Host_ViewerConnectionChanged;
            try
            {
                await host.StartAsync(address, DefaultPort, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                host.ViewerConnectionChanged -= Host_ViewerConnectionChanged;
                await host.DisposeAsync().ConfigureAwait(false);
                throw;
            }

            _host = host;
            AddressText = $"{address}:{DefaultPort}";
            IsRunning = true;
            StatusText = host.IsViewerConnected ? "正在投屏" : "等待手机连接";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            StatusText = "启动已取消";
        }
        catch (Exception exception)
        {
            StatusText = $"启动失败：{exception.Message}";
        }
        finally
        {
            IsBusy = false;
            NotifyStateChanged();
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        NotifyStateChanged();
        var host = _host;
        _host = null;
        try
        {
            if (host is not null)
            {
                host.ViewerConnectionChanged -= Host_ViewerConnectionChanged;
                try
                {
                    await host.StopAsync(cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    await host.DisposeAsync().ConfigureAwait(false);
                }
            }

            StatusText = "已停止";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            StatusText = "停止已取消";
        }
        catch (Exception exception)
        {
            StatusText = $"停止失败：{exception.Message}";
        }
        finally
        {
            IsRunning = false;
            IsBusy = false;
            NotifyStateChanged();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync(CancellationToken.None).ConfigureAwait(false);
    }

    private static IPAddress? SelectAddress(IReadOnlyList<IPAddress> addresses) => addresses.FirstOrDefault();

    private void Host_ViewerConnectionChanged(bool isConnected)
    {
        if (!IsRunning)
        {
            return;
        }

        StatusText = isConnected ? "正在投屏" : "等待手机连接";
        NotifyStateChanged();
    }

    private void NotifyStateChanged() => StateChanged?.Invoke(this, EventArgs.Empty);
}
