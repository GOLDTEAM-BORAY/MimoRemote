namespace LanScreen.Server.Core.Viewer;

public sealed record StreamMetadata(
    int ProtocolVersion,
    int Width,
    int Height,
    int FramesPerSecond,
    int BitRate,
    string Codec);
