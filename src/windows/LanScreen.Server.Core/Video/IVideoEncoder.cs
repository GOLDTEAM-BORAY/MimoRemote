namespace LanScreen.Server.Core.Video;

public interface IVideoEncoder
{
    IAsyncEnumerable<H264AccessUnit> EncodeAsync(StreamSettings settings, CancellationToken cancellationToken);
}
