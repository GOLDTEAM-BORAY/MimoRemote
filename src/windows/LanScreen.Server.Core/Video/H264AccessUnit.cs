namespace LanScreen.Server.Core.Video;

public sealed record H264AccessUnit(
    ReadOnlyMemory<byte> Data,
    bool IsKeyFrame,
    bool ContainsCodecConfig,
    IReadOnlyList<byte> NalUnitTypes);
