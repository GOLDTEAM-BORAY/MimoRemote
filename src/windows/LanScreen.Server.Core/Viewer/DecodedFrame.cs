using System.Buffers;

namespace LanScreen.Server.Core.Viewer;

public sealed class DecodedFrame : IDisposable
{
    private IMemoryOwner<byte>? _owner;

    public DecodedFrame(IMemoryOwner<byte> owner, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (width <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width));
        }

        if (height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(height));
        }

        var length = checked(width * height * 4);
        if (owner.Memory.Length < length)
        {
            throw new ArgumentException("The memory owner is smaller than the decoded frame.", nameof(owner));
        }

        _owner = owner;
        Width = width;
        Height = height;
        Pixels = owner.Memory[..length];
    }

    public int Width { get; }

    public int Height { get; }

    public int Stride => checked(Width * 4);

    public ReadOnlyMemory<byte> Pixels { get; }

    public void Dispose()
    {
        Interlocked.Exchange(ref _owner, null)?.Dispose();
    }
}
