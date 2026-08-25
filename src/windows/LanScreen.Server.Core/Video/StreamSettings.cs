namespace LanScreen.Server.Core.Video;

public sealed record StreamSettings(
    int Width,
    int Height,
    int FramesPerSecond,
    int BitRate,
    int KeyFrameIntervalFrames,
    bool UseHardwareEncoding)
{
    public static StreamSettings Default { get; } = new(1920, 1080, 15, 6_000_000, 30, false);
}
