using System.Buffers;

namespace LanScreen.Server.Core.Viewer;

public sealed class FfmpegVideoDecoderFactory : IVideoDecoderFactory
{
    private readonly string _executablePath;
    private readonly MemoryPool<byte> _memoryPool;

    public FfmpegVideoDecoderFactory(
        string executablePath,
        MemoryPool<byte>? memoryPool = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        _executablePath = executablePath;
        _memoryPool = memoryPool ?? MemoryPool<byte>.Shared;
    }

    public IVideoDecoder Create()
    {
        return new FfmpegVideoDecoder(_executablePath, _memoryPool);
    }
}
