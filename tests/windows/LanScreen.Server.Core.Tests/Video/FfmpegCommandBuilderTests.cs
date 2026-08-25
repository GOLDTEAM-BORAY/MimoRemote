using LanScreen.Server.Core.Video;

namespace LanScreen.Server.Core.Tests.Video;

public sealed class FfmpegCommandBuilderTests
{
    [Fact]
    public void DefaultCommandAvoidsHardwareEncoderContention()
    {
        var args = FfmpegCommandBuilder.Build(StreamSettings.Default, "pipe:1");

        Assert.False(StreamSettings.Default.UseHardwareEncoding);
        Assert.DoesNotContain("-hw_encoding", args);
        Assert.Equal("gdigrab", ValueAfter(args, "-f"));
        Assert.Contains("desktop", args);
        Assert.Equal("h264_mf", ValueAfter(args, "-c:v"));
        Assert.Equal("display_remoting", ValueAfter(args, "-scenario"));
        Assert.Equal("h264_metadata=aud=insert", ValueAfter(args, "-bsf:v"));
        Assert.Equal("6000000", ValueAfter(args, "-b:v"));
        Assert.Equal("30", ValueAfter(args, "-g"));
        Assert.Equal("pipe:1", args[^1]);
    }

    [Fact]
    public void InvalidSettingsAreRejectedBeforeStartingProcess()
    {
        var settings = StreamSettings.Default with { FramesPerSecond = 0 };

        Assert.Throws<ArgumentOutOfRangeException>(() => FfmpegCommandBuilder.Build(settings, "pipe:1"));
    }

    [Fact]
    public async Task EncoderRejectsMissingExecutableBeforeCaptureStarts()
    {
        var encoder = new FfmpegVideoEncoder(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "ffmpeg.exe"));
        await using var enumerator = encoder.EncodeAsync(StreamSettings.Default, CancellationToken.None)
            .GetAsyncEnumerator(CancellationToken.None);

        await Assert.ThrowsAsync<FileNotFoundException>(() => enumerator.MoveNextAsync().AsTask());
    }

    private static string ValueAfter(IReadOnlyList<string> args, string option)
    {
        var index = args.IndexOf(option);
        Assert.InRange(index, 0, args.Count - 2);
        return args[index + 1];
    }
}

internal static class ReadOnlyListExtensions
{
    public static int IndexOf(this IReadOnlyList<string> values, string value)
    {
        for (var index = 0; index < values.Count; index++)
        {
            if (string.Equals(values[index], value, StringComparison.Ordinal))
            {
                return index;
            }
        }

        return -1;
    }
}
