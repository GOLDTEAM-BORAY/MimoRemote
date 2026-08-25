namespace LanScreen.Server.Core.Viewer;

public interface IVideoDecoder : IAsyncDisposable
{
    Task Completion { get; }

    Task StartAsync(
        StreamMetadata metadata,
        IDecodedFrameSink sink,
        CancellationToken cancellationToken);

    ValueTask WriteAsync(ReadOnlyMemory<byte> h264, CancellationToken cancellationToken);

    Task StopAsync(CancellationToken cancellationToken = default);
}
