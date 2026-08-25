using System.Buffers.Binary;

namespace LanScreen.Protocol;

public static class VideoPacketCodec
{
    private static ReadOnlySpan<byte> Magic => "LSC1"u8;

    public const byte CurrentVersion = 1;
    public const ushort HeaderLength = 24;

    public static byte[] Encode(VideoPacket packet)
    {
        ArgumentNullException.ThrowIfNull(packet);

        if (packet.Version != CurrentVersion)
        {
            throw new InvalidDataException($"Unsupported protocol version: {packet.Version}.");
        }

        if (packet.Width == 0 || packet.Height == 0)
        {
            throw new InvalidDataException("Video dimensions must be positive.");
        }

        var result = new byte[checked(HeaderLength + packet.Payload.Length)];
        Magic.CopyTo(result);
        result[4] = packet.Version;
        result[5] = (byte)packet.Flags;
        BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(6), HeaderLength);
        BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(8), packet.Width);
        BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(10), packet.Height);
        BinaryPrimitives.WriteInt64BigEndian(result.AsSpan(12), packet.PresentationTimeUs);
        BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(20), checked((uint)packet.Payload.Length));
        packet.Payload.Span.CopyTo(result.AsSpan(HeaderLength));
        return result;
    }

    public static VideoPacket Decode(ReadOnlySpan<byte> encoded)
    {
        if (encoded.Length < HeaderLength)
        {
            throw new InvalidDataException("Video packet is shorter than the protocol header.");
        }

        if (!encoded[..Magic.Length].SequenceEqual(Magic))
        {
            throw new InvalidDataException("Video packet magic is invalid.");
        }

        var version = encoded[4];
        if (version != CurrentVersion)
        {
            throw new InvalidDataException($"Unsupported protocol version: {version}.");
        }

        var headerLength = BinaryPrimitives.ReadUInt16BigEndian(encoded[6..]);
        if (headerLength != HeaderLength)
        {
            throw new InvalidDataException($"Unsupported header length: {headerLength}.");
        }

        var width = BinaryPrimitives.ReadUInt16BigEndian(encoded[8..]);
        var height = BinaryPrimitives.ReadUInt16BigEndian(encoded[10..]);
        if (width == 0 || height == 0)
        {
            throw new InvalidDataException("Video dimensions must be positive.");
        }

        var payloadLength = BinaryPrimitives.ReadUInt32BigEndian(encoded[20..]);
        var expectedLength = checked((long)HeaderLength + payloadLength);
        if (encoded.Length != expectedLength)
        {
            throw new InvalidDataException(
                $"Video payload length mismatch: header declares {payloadLength}, packet contains {encoded.Length - HeaderLength}.");
        }

        return new VideoPacket(
            version,
            (VideoPacketFlags)encoded[5],
            width,
            height,
            BinaryPrimitives.ReadInt64BigEndian(encoded[12..]),
            encoded[HeaderLength..].ToArray());
    }
}
