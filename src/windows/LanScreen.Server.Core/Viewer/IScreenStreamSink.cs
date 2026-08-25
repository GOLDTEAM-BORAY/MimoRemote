using LanScreen.Protocol;

namespace LanScreen.Server.Core.Viewer;

public interface IScreenStreamSink
{
    ValueTask OnMetadataAsync(StreamMetadata metadata, CancellationToken cancellationToken);

    ValueTask OnPacketAsync(VideoPacket packet, CancellationToken cancellationToken);
}
