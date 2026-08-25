using LanScreen.Server.Core.Video;

namespace LanScreen.Server.Core.Tests.Video;

public sealed class H264AnnexBParserTests
{
    private static readonly byte[] TwoAccessUnits =
    [
        0, 0, 0, 1, 0x09, 0xF0,
        0, 0, 0, 1, 0x67, 0x01,
        0, 0, 0, 1, 0x68, 0x02,
        0, 0, 0, 1, 0x65, 0x03,
        0, 0, 0, 1, 0x09, 0xF0,
        0, 0, 0, 1, 0x41, 0x04,
        0, 0, 0, 1, 0x09, 0xF0,
    ];

    [Fact]
    public void ParseCompleteGroupsNalsBetweenAccessUnitDelimiters()
    {
        var units = H264AnnexBParser.ParseComplete(TwoAccessUnits);

        Assert.Equal(2, units.Count);
        Assert.True(units[0].IsKeyFrame);
        Assert.True(units[0].ContainsCodecConfig);
        Assert.Equal(4, units[0].NalUnitTypes.Count);
        Assert.False(units[1].IsKeyFrame);
        Assert.False(units[1].ContainsCodecConfig);
    }

    [Fact]
    public void FeedPreservesStartCodeSplitAcrossChunks()
    {
        var parser = new H264AnnexBParser();
        var units = new List<H264AccessUnit>();

        units.AddRange(parser.Feed(TwoAccessUnits.AsSpan(0, 23)));
        units.AddRange(parser.Feed(TwoAccessUnits.AsSpan(23, 10)));
        units.AddRange(parser.Feed(TwoAccessUnits.AsSpan(33)));
        units.AddRange(parser.Complete());

        Assert.Equal(2, units.Count);
        Assert.Equal(TwoAccessUnits.AsSpan(0, 24).ToArray(), units[0].Data.ToArray());
        Assert.Equal(TwoAccessUnits.AsSpan(24, 12).ToArray(), units[1].Data.ToArray());
    }

    [Fact]
    public void ParseCompleteRejectsStreamWithoutAud()
    {
        var bytes = new byte[] { 0, 0, 0, 1, 0x67, 0x01 };

        Assert.Throws<InvalidDataException>(() => H264AnnexBParser.ParseComplete(bytes));
    }
}
