using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LanScreen.Server.Core.Hosting;

namespace LanScreen.Server.Core.Viewer;

public sealed class RemotePairingClient : IRemotePairingClient
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    private readonly HttpClient _httpClient;

    public RemotePairingClient(HttpClient httpClient)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    }

    public async Task<RemotePairingResult> PairAsync(
        RemoteConnectionSettings settings,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(RequestTimeout);

        try
        {
            using var response = await _httpClient.PostAsJsonAsync(
                settings.PairUri,
                new PairRequest(settings.PairCode),
                timeoutSource.Token);

            return response.StatusCode switch
            {
                HttpStatusCode.OK => await ReadSuccessAsync(response, timeoutSource.Token),
                HttpStatusCode.Unauthorized => new RemotePairingResult(RemotePairingStatus.InvalidCode),
                HttpStatusCode.TooManyRequests => await ReadRateLimitAsync(response, timeoutSource.Token),
                _ => new RemotePairingResult(
                    RemotePairingStatus.ConnectionFailed,
                    Diagnostic: $"Pairing endpoint returned HTTP {(int)response.StatusCode}."),
            };
        }
        catch (OperationCanceledException)
        {
            return new RemotePairingResult(
                RemotePairingStatus.ConnectionFailed,
                Diagnostic: "Pairing request was cancelled or timed out.");
        }
        catch (HttpRequestException)
        {
            return new RemotePairingResult(
                RemotePairingStatus.ConnectionFailed,
                Diagnostic: "Unable to reach the pairing endpoint.");
        }
    }

    private static async Task<RemotePairingResult> ReadSuccessAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        try
        {
            var payload = await response.Content.ReadFromJsonAsync<PairResponse>(cancellationToken: cancellationToken);
            if (string.IsNullOrWhiteSpace(payload?.Token))
            {
                return new RemotePairingResult(
                    RemotePairingStatus.InvalidResponse,
                    Diagnostic: "Pairing response did not contain a usable token.");
            }

            return new RemotePairingResult(RemotePairingStatus.Success, payload.Token);
        }
        catch (JsonException)
        {
            return new RemotePairingResult(
                RemotePairingStatus.InvalidResponse,
                Diagnostic: "Pairing response was not valid JSON.");
        }
        catch (NotSupportedException)
        {
            return new RemotePairingResult(
                RemotePairingStatus.InvalidResponse,
                Diagnostic: "Pairing response used an unsupported content type.");
        }
    }

    private static async Task<RemotePairingResult> ReadRateLimitAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        try
        {
            var payload = await response.Content.ReadFromJsonAsync<RateLimitResponse>(
                cancellationToken: cancellationToken);
            if (payload?.RetryAfter is { } retryAfter)
            {
                return new RemotePairingResult(RemotePairingStatus.RateLimited, RetryAfter: retryAfter);
            }
        }
        catch (JsonException)
        {
        }
        catch (NotSupportedException)
        {
        }

        return new RemotePairingResult(RemotePairingStatus.RateLimited, RetryAfter: GetRetryAfter(response));
    }

    private static DateTimeOffset? GetRetryAfter(HttpResponseMessage response)
    {
        var retryAfter = response.Headers.RetryAfter;
        if (retryAfter?.Date is { } date)
        {
            return date;
        }

        return retryAfter?.Delta is { } delay
            ? DateTimeOffset.UtcNow.Add(delay)
            : null;
    }

    private sealed record RateLimitResponse(DateTimeOffset? RetryAfter);
}
