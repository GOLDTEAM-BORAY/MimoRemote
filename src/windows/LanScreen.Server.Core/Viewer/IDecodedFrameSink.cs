namespace LanScreen.Server.Core.Viewer;

public interface IDecodedFrameSink
{
    bool TryWrite(DecodedFrame frame);
}
