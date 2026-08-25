using System.Buffers;

namespace LanScreen.Server.Core.Viewer;

public static class RawFrameReader
{
    public static async ValueTask<DecodedFrame?> ReadAsync(
        Stream stream,
        int width,
        int height,
        MemoryPool<byte> memoryPool,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(memoryPool);
        if (width <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width));
        }

        if (height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(height));
        }

        var frameLength = checked(width * height * 4);
        var owner = memoryPool.Rent(frameLength);
        try
        {
            var offset = 0;
            while (offset < frameLength)
            {
                var read = await stream.ReadAsync(
                    owner.Memory.Slice(offset, frameLength - offset),
                    cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    if (offset == 0)
                    {
                        return null;
                    }

                    throw new EndOfStreamException("FFmpeg ended in the middle of a raw video frame.");
                }

                offset += read;
            }

            var frame = new DecodedFrame(owner, width, height);
            owner = null!;
            return frame;
        }
        finally
        {
            owner?.Dispose();
        }
    }
}
