using System.Buffers;
using LanScreen.Server.Core.Viewer;

namespace LanScreen.Server.Core.Tests.Viewer;

public sealed class RawFrameReaderTests
{
    [Fact]
    public async Task ReadAsyncCombinesFragmentedReadsIntoOneFrame()
    {
        var bytes = Enumerable.Range(0, 32).Select(value => (byte)value).ToArray();
        await using var stream = new FragmentingReadStream(bytes, maximumRead: 3);

        using var frame = await RawFrameReader.ReadAsync(
            stream,
            width: 4,
            height: 2,
            MemoryPool<byte>.Shared,
            CancellationToken.None);

        Assert.Equal(bytes, frame!.Pixels.ToArray());
    }

    [Fact]
    public async Task ReadAsyncReturnsNullOnlyForCleanEndOfStream()
    {
        await using var stream = new MemoryStream();

        var frame = await RawFrameReader.ReadAsync(
            stream,
            4,
            2,
            MemoryPool<byte>.Shared,
            CancellationToken.None);

        Assert.Null(frame);
    }

    [Fact]
    public async Task ReadAsyncThrowsAndDisposesOwnerForPartialFrame()
    {
        await using var stream = new MemoryStream(new byte[31]);
        using var pool = new TrackingMemoryPool();

        await Assert.ThrowsAsync<EndOfStreamException>(
            () => RawFrameReader.ReadAsync(
                stream,
                4,
                2,
                pool,
                CancellationToken.None).AsTask());

        Assert.Equal(32, pool.LastRequestedSize);
        Assert.True(pool.LastOwner!.IsDisposed);
    }

    private sealed class FragmentingReadStream : Stream
    {
        private readonly byte[] _bytes;
        private readonly int _maximumRead;
        private int _position;

        public FragmentingReadStream(byte[] bytes, int maximumRead)
        {
            _bytes = bytes;
            _maximumRead = maximumRead;
        }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => _bytes.Length;

        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
        }

        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var remaining = _bytes.Length - _position;
            var count = Math.Min(Math.Min(buffer.Length, _maximumRead), remaining);
            _bytes.AsMemory(_position, count).CopyTo(buffer);
            _position += count;
            return ValueTask.FromResult(count);
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
        }
    }

    private sealed class TrackingMemoryPool : MemoryPool<byte>
    {
        public override int MaxBufferSize => int.MaxValue;

        public int LastRequestedSize { get; private set; }

        public TrackingMemoryOwner? LastOwner { get; private set; }

        public override IMemoryOwner<byte> Rent(int minBufferSize = -1)
        {
            LastRequestedSize = minBufferSize;
            LastOwner = new TrackingMemoryOwner(minBufferSize);
            return LastOwner;
        }

        protected override void Dispose(bool disposing)
        {
        }
    }

    private sealed class TrackingMemoryOwner : IMemoryOwner<byte>
    {
        private readonly byte[] _buffer;

        public TrackingMemoryOwner(int size)
        {
            _buffer = new byte[size];
        }

        public bool IsDisposed { get; private set; }

        public Memory<byte> Memory => _buffer;

        public void Dispose()
        {
            IsDisposed = true;
        }
    }
}
