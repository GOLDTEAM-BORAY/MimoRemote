using System.Threading.Channels;

namespace LanScreen.Server.Core.Video;

public sealed class RecoverableAccessUnitQueue
{
    private readonly Channel<H264AccessUnit> _channel;
    private bool _droppingUntilRecovery;

    public RecoverableAccessUnitQueue(int capacity)
    {
        if (capacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity));
        }

        _channel = Channel.CreateBounded<H264AccessUnit>(new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = false,
            SingleWriter = true,
        });
    }

    public bool TryWrite(H264AccessUnit accessUnit)
    {
        ArgumentNullException.ThrowIfNull(accessUnit);

        if (_droppingUntilRecovery)
        {
            if (!IsRecoveryFrame(accessUnit))
            {
                return false;
            }

            _droppingUntilRecovery = false;
            return _channel.Writer.TryWrite(accessUnit);
        }

        if (_channel.Writer.TryWrite(accessUnit))
        {
            return true;
        }

        while (_channel.Reader.TryRead(out _))
        {
        }

        _droppingUntilRecovery = true;
        if (!IsRecoveryFrame(accessUnit))
        {
            return false;
        }

        _droppingUntilRecovery = false;
        return _channel.Writer.TryWrite(accessUnit);
    }

    public bool TryRead(out H264AccessUnit? accessUnit)
    {
        return _channel.Reader.TryRead(out accessUnit);
    }

    public IAsyncEnumerable<H264AccessUnit> ReadAllAsync(
        CancellationToken cancellationToken = default)
    {
        return _channel.Reader.ReadAllAsync(cancellationToken);
    }

    public void Complete(Exception? error = null)
    {
        _channel.Writer.TryComplete(error);
    }

    private static bool IsRecoveryFrame(H264AccessUnit accessUnit)
    {
        return accessUnit.IsKeyFrame && accessUnit.ContainsCodecConfig;
    }
}
