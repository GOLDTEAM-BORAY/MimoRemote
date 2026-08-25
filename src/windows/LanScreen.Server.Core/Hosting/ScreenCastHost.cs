using System.Net;
using LanScreen.Server.Core.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LanScreen.Server.Core.Hosting;

public sealed class ScreenCastHost : IScreenCastHost
{
    private readonly PairingService _pairingService;
    private readonly StreamBroadcaster _broadcaster;
    private WebApplication? _application;
    private Uri? _baseAddress;

    public ScreenCastHost(PairingService pairingService, StreamBroadcaster broadcaster)
    {
        _pairingService = pairingService ?? throw new ArgumentNullException(nameof(pairingService));
        _broadcaster = broadcaster ?? throw new ArgumentNullException(nameof(broadcaster));
    }

    public event Action<bool>? ViewerConnectionChanged
    {
        add => _broadcaster.ViewerConnectionChanged += value;
        remove => _broadcaster.ViewerConnectionChanged -= value;
    }

    public Uri BaseAddress => _baseAddress ?? throw new InvalidOperationException("The screen-cast host is not running.");

    public bool IsViewerConnected => _broadcaster.IsViewerConnected;

    public async Task StartAsync(IPAddress address, int port, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (_application is not null)
        {
            throw new InvalidOperationException("The screen-cast host is already running.");
        }

        if (port is < 0 or > ushort.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(port));
        }

        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(ScreenCastHost).Assembly.GetName().Name,
        });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(address, port));

        var application = builder.Build();
        application.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.Zero });
        MapEndpoints(application);

        try
        {
            await application.StartAsync(cancellationToken).ConfigureAwait(false);
            var server = application.Services.GetRequiredService<IServer>();
            var addresses = server.Features.Get<IServerAddressesFeature>()?.Addresses;
            var actualAddress = addresses?.SingleOrDefault()
                ?? throw new InvalidOperationException("Kestrel did not publish its listening address.");
            _baseAddress = new Uri(actualAddress, UriKind.Absolute);
            _application = application;
        }
        catch
        {
            await application.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        if (_application is null)
        {
            return;
        }

        var application = _application;
        _application = null;
        _baseAddress = null;
        try
        {
            await application.StopAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await application.DisposeAsync().ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
    }

    private void MapEndpoints(WebApplication application)
    {
        application.MapPost("/api/pair", (PairRequest request, HttpContext context) =>
        {
            var sourceAddress = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            var result = _pairingService.Pair(sourceAddress, request.Code);
            return result.Status switch
            {
                PairingStatus.Success => Results.Ok(new PairResponse(result.Token!)),
                PairingStatus.RateLimited => Results.Json(
                    new { error = "rate_limited", retryAfter = result.RetryAfter },
                    statusCode: StatusCodes.Status429TooManyRequests),
                _ => Results.Json(new { error = "invalid_code" }, statusCode: StatusCodes.Status401Unauthorized),
            };
        });

        application.MapGet("/api/status", () => Results.Ok(new StatusResponse(
            1,
            _broadcaster.IsViewerConnected ? "streaming" : "waiting",
            _broadcaster.Settings.Width,
            _broadcaster.Settings.Height,
            _broadcaster.Settings.FramesPerSecond,
            _broadcaster.Settings.BitRate)));

        application.Map("/stream", async context =>
        {
            if (!TryReadBearerToken(context, out var token) || !_pairingService.ValidateToken(token))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }

            if (!context.WebSockets.IsWebSocketRequest)
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }

            await _broadcaster.AcceptAsync(context).ConfigureAwait(false);
        });
    }

    private static bool TryReadBearerToken(HttpContext context, out string token)
    {
        const string prefix = "Bearer ";
        var authorization = context.Request.Headers.Authorization.ToString();
        if (authorization.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            token = authorization[prefix.Length..].Trim();
            return token.Length > 0;
        }

        token = string.Empty;
        return false;
    }
}
