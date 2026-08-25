using LanScreen.Server.Core.Auth;
using LanScreen.Server.Core.Video;

namespace LanScreen.Server.Core.Hosting;

public sealed class ScreenCastHostFactory : IScreenCastHostFactory
{
    private readonly string _ffmpegPath;
    private readonly TimeProvider _timeProvider;

    public ScreenCastHostFactory(string ffmpegPath, TimeProvider timeProvider)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ffmpegPath);
        _ffmpegPath = ffmpegPath;
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public IScreenCastHost Create(string pairCode)
    {
        var pairing = new PairingService(pairCode, _timeProvider);
        var encoder = new FfmpegVideoEncoder(_ffmpegPath);
        var broadcaster = new StreamBroadcaster(encoder, StreamSettings.Default, _timeProvider);
        return new ScreenCastHost(pairing, broadcaster);
    }
}
