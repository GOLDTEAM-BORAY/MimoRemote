using System.Net;

namespace LanScreen.Server.Core.Hosting;

public interface IScreenCastHost : IAsyncDisposable
{
    event Action<bool>? ViewerConnectionChanged;

    Uri BaseAddress { get; }

    bool IsViewerConnected { get; }

    Task StartAsync(IPAddress address, int port, CancellationToken cancellationToken);

    Task StopAsync(CancellationToken cancellationToken = default);
}
