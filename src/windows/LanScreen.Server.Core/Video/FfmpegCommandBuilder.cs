using System.Globalization;

namespace LanScreen.Server.Core.Video;

public static class FfmpegCommandBuilder
{
    public static IReadOnlyList<string> Build(StreamSettings settings, string outputTarget)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputTarget);
        Validate(settings);

        var invariant = CultureInfo.InvariantCulture;
        var scaleFilter = $"scale={settings.Width}:{settings.Height}:force_original_aspect_ratio=decrease,"
            + $"pad={settings.Width}:{settings.Height}:(ow-iw)/2:(oh-ih)/2,format=nv12";

        var arguments = new List<string>
        {
            "-hide_banner", "-loglevel", "warning",
            "-f", "gdigrab", "-framerate", settings.FramesPerSecond.ToString(invariant), "-i", "desktop",
            "-vf", scaleFilter,
            "-an", "-c:v", "h264_mf",
        };

        if (settings.UseHardwareEncoding)
        {
            arguments.AddRange(["-hw_encoding", "1"]);
        }

        arguments.AddRange(
        [
            "-rate_control", "cbr",
            "-scenario", "display_remoting",
            "-b:v", settings.BitRate.ToString(invariant),
            "-g", settings.KeyFrameIntervalFrames.ToString(invariant),
            "-bf", "0",
            "-bsf:v", "h264_metadata=aud=insert",
            "-f", "h264",
            outputTarget,
        ]);

        return arguments;
    }

    private static void Validate(StreamSettings settings)
    {
        if (settings.Width is <= 0 or > ushort.MaxValue || settings.Width % 2 != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(settings), "Width must be a positive even UInt16 value.");
        }

        if (settings.Height is <= 0 or > ushort.MaxValue || settings.Height % 2 != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(settings), "Height must be a positive even UInt16 value.");
        }

        if (settings.FramesPerSecond is <= 0 or > 120)
        {
            throw new ArgumentOutOfRangeException(nameof(settings), "Frame rate must be between 1 and 120.");
        }

        if (settings.BitRate <= 0 || settings.KeyFrameIntervalFrames <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(settings), "Bit rate and keyframe interval must be positive.");
        }
    }
}
