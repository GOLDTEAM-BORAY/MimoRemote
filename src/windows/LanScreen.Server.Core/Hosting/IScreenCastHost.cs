using System.Net;

namespace LanScreen.Server.Core.Hosting;

public interface IScreenCastHost : IAsyncDisposable
{
    Uri BaseAddress { get; }

    Task StartAsync(IPAddress address, int port, CancellationToken cancellationToken);

    Task StopAsync(CancellationToken cancellationToken = default);
}
