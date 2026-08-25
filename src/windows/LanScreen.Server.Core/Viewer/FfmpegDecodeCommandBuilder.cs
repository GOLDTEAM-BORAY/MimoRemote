namespace LanScreen.Server.Core.Viewer;

public static class FfmpegDecodeCommandBuilder
{
    private static readonly string[] Arguments =
    [
        "-hide_banner",
        "-loglevel", "warning",
        "-fflags", "nobuffer",
        "-flags", "low_delay",
        "-probesize", "32",
        "-analyzeduration", "0",
        "-f", "h264",
        "-i", "pipe:0",
        "-an",
        "-sn",
        "-dn",
        "-pix_fmt", "bgra",
        "-f", "rawvideo",
        "pipe:1",
    ];

    public static IReadOnlyList<string> Build()
    {
        return Arguments;
    }
}
