namespace LanScreen.Protocol;

[Flags]
public enum VideoPacketFlags : byte
{
    None = 0,
    KeyFrame = 1,
    CodecConfig = 2,
}

public sealed record VideoPacket(
    byte Version,
    VideoPacketFlags Flags,
    ushort Width,
    ushort Height,
    long PresentationTimeUs,
    ReadOnlyMemory<byte> Payload);
