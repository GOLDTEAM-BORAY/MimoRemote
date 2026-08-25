using LanScreen.Server.Core.Viewer;
using Xunit.Sdk;

namespace LanScreen.Server.Core.Tests.Viewer;

public sealed class FfmpegDecodeCommandBuilderTests
{
    [Fact]
    public void BuildUsesAnnexBInputAndBgraRawOutput()
    {
        var arguments = FfmpegDecodeCommandBuilder.Build();

        Assert.Equal("h264", ValueAfter(arguments, "-f", occurrence: 1));
        Assert.Contains("pipe:0", arguments);
        Assert.Equal("bgra", ValueAfter(arguments, "-pix_fmt", occurrence: 1));
        Assert.Equal("rawvideo", ValueAfter(arguments, "-f", occurrence: 2));
        Assert.Equal("pipe:1", arguments[^1]);
        Assert.Contains("-fflags", arguments);
        Assert.Contains("nobuffer", arguments);
    }

    [Fact]
    public void BuildKeepsLowLatencyArgumentsInRequiredOrder()
    {
        Assert.Equal(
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
        ],
        FfmpegDecodeCommandBuilder.Build());
    }

    private static string ValueAfter(
        IReadOnlyList<string> arguments,
        string option,
        int occurrence)
    {
        var seen = 0;
        for (var index = 0; index < arguments.Count; index++)
        {
            if (!string.Equals(arguments[index], option, StringComparison.Ordinal))
            {
                continue;
            }

            seen++;
            if (seen == occurrence && index + 1 < arguments.Count)
            {
                return arguments[index + 1];
            }
        }

        throw new XunitException($"Option '{option}' occurrence {occurrence} has no following value.");
    }
}
