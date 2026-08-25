using System.Net;
using System.Text;
using LanScreen.Server.Core.Viewer;

namespace LanScreen.Server.Core.Tests.Viewer;

public sealed class RemotePairingClientTests
{
    [Fact]
    public async Task PairAsyncMapsSuccessfulToken()
    {
        var handler = new RecordingHttpMessageHandler(
            HttpStatusCode.OK,
            """{"token":"session-token"}""");
        var client = new RemotePairingClient(new HttpClient(handler));

        var result = await client.PairAsync(Settings(), CancellationToken.None);

        Assert.Equal(RemotePairingStatus.Success, result.Status);
        Assert.Equal("session-token", result.Token);
        Assert.Equal("/api/pair", handler.RequestUri!.AbsolutePath);
        Assert.DoesNotContain("123456", handler.CapturedAuthorization ?? string.Empty);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, RemotePairingStatus.InvalidCode)]
    [InlineData(HttpStatusCode.TooManyRequests, RemotePairingStatus.RateLimited)]
    public async Task PairAsyncMapsExpectedHttpFailures(
        HttpStatusCode statusCode,
        RemotePairingStatus expected)
    {
        var client = new RemotePairingClient(new HttpClient(
            new RecordingHttpMessageHandler(statusCode, """{"error":"denied"}""")));

        var result = await client.PairAsync(Settings(), CancellationToken.None);

        Assert.Equal(expected, result.Status);
        Assert.Null(result.Token);
    }

    [Fact]
    public async Task PairAsyncMapsServerRetryAfterPayload()
    {
        var client = new RemotePairingClient(new HttpClient(
            new RecordingHttpMessageHandler(
                HttpStatusCode.TooManyRequests,
                """{"error":"rate_limited","retryAfter":"2026-08-25T00:01:00+00:00"}""")));

        var result = await client.PairAsync(Settings(), CancellationToken.None);

        Assert.Equal(RemotePairingStatus.RateLimited, result.Status);
        Assert.Equal(new DateTimeOffset(2026, 8, 25, 0, 1, 0, TimeSpan.Zero), result.RetryAfter);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{" )]
    public async Task PairAsyncMapsMissingOrMalformedSuccessPayloadToInvalidResponse(string content)
    {
        var client = new RemotePairingClient(new HttpClient(
            new RecordingHttpMessageHandler(HttpStatusCode.OK, content)));

        var result = await client.PairAsync(Settings(), CancellationToken.None);

        Assert.Equal(RemotePairingStatus.InvalidResponse, result.Status);
        Assert.Null(result.Token);
    }

    [Fact]
    public async Task PairAsyncMapsTransportFailureToConnectionFailed()
    {
        var client = new RemotePairingClient(new HttpClient(new ThrowingHttpMessageHandler()));

        var result = await client.PairAsync(Settings(), CancellationToken.None);

        Assert.Equal(RemotePairingStatus.ConnectionFailed, result.Status);
        Assert.Null(result.Token);
    }

    [Fact]
    public async Task PairAsyncMapsCancellationToConnectionFailed()
    {
        using var cancellationSource = new CancellationTokenSource();
        cancellationSource.Cancel();
        var client = new RemotePairingClient(new HttpClient(
            new RecordingHttpMessageHandler(HttpStatusCode.OK, """{"token":"session-token"}""")));

        var result = await client.PairAsync(Settings(), cancellationSource.Token);

        Assert.Equal(RemotePairingStatus.ConnectionFailed, result.Status);
        Assert.Null(result.Token);
    }

    private static RemoteConnectionSettings Settings() =>
        RemoteConnectionSettings.Validate("192.168.43.20", "51900", "123456").Settings!;

    private sealed class RecordingHttpMessageHandler : HttpMessageHandler
    {
        private readonly string _content;
        private readonly HttpStatusCode _statusCode;

        public RecordingHttpMessageHandler(HttpStatusCode statusCode, string content)
        {
            _statusCode = statusCode;
            _content = content;
        }

        public Uri? RequestUri { get; private set; }

        public string? CapturedAuthorization { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestUri = request.RequestUri;
            CapturedAuthorization = request.Headers.Authorization?.ToString();
            return Task.FromResult(new HttpResponseMessage(_statusCode)
            {
                Content = new StringContent(_content, Encoding.UTF8, "application/json"),
            });
        }
    }

    private sealed class ThrowingHttpMessageHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            throw new HttpRequestException("network unavailable");
    }
}
