namespace LanScreen.Server.Core.Hosting;

public sealed record StatusResponse(
    int ProtocolVersion,
    string State,
    int Width,
    int Height,
    int FramesPerSecond,
    int BitRate);
