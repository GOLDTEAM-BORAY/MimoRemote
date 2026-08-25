using System.Threading.Channels;

namespace LanScreen.Server.Core.Viewer;

public sealed class LatestFrameQueue : IDecodedFrameSink, IAsyncDisposable
{
    private readonly object _gate = new();
    private readonly Channel<DecodedFrame> _channel = Channel.CreateBounded<DecodedFrame>(
        new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = true,
        });
    private bool _completed;

    public bool TryWrite(DecodedFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);

        lock (_gate)
        {
            if (_completed)
            {
                frame.Dispose();
                return false;
            }

            while (!_channel.Writer.TryWrite(frame))
            {
                if (_channel.Reader.TryRead(out var olderFrame))
                {
                    olderFrame.Dispose();
                }
            }

            return true;
        }
    }

    public ValueTask<DecodedFrame> ReadAsync(CancellationToken cancellationToken)
    {
        return _channel.Reader.ReadAsync(cancellationToken);
    }

    public ValueTask CompleteAsync()
    {
        lock (_gate)
        {
            if (!_completed)
            {
                _completed = true;
                _channel.Writer.TryComplete();
            }

            while (_channel.Reader.TryRead(out var frame))
            {
                frame.Dispose();
            }
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        return CompleteAsync();
    }
}
