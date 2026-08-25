using System.Buffers.Binary;
using LanScreen.Protocol;

namespace LanScreen.Protocol.Tests;

public sealed class VideoPacketCodecTests
{
    [Fact]
    public void EncodeThenDecodePreservesPacketFields()
    {
        var packet = new VideoPacket(
            1,
            VideoPacketFlags.KeyFrame | VideoPacketFlags.CodecConfig,
            1920,
            1080,
            123_456,
            new byte[] { 0, 0, 0, 1, 0x67 });

        var decoded = VideoPacketCodec.Decode(VideoPacketCodec.Encode(packet));

        Assert.Equal(packet.Version, decoded.Version);
        Assert.Equal(packet.Flags, decoded.Flags);
        Assert.Equal(packet.Width, decoded.Width);
        Assert.Equal(packet.Height, decoded.Height);
        Assert.Equal(packet.PresentationTimeUs, decoded.PresentationTimeUs);
        Assert.Equal(packet.Payload.ToArray(), decoded.Payload.ToArray());
    }

    [Fact]
    public void DecodeRejectsPayloadLengthMismatch()
    {
        var bytes = new byte[24];
        "LSC1"u8.CopyTo(bytes);
        bytes[4] = 1;
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(6), 24);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(8), 1920);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(10), 1080);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(20), 1);

        Assert.Throws<InvalidDataException>(() => VideoPacketCodec.Decode(bytes));
    }

    [Fact]
    public void DecodeRejectsUnsupportedVersion()
    {
        var packet = new VideoPacket(1, VideoPacketFlags.None, 1920, 1080, 0, ReadOnlyMemory<byte>.Empty);
        var bytes = VideoPacketCodec.Encode(packet);
        bytes[4] = 2;

        Assert.Throws<InvalidDataException>(() => VideoPacketCodec.Decode(bytes));
    }
}
