namespace LanScreen.Server.Core.Viewer;

public interface IScreenWebSocketClient
{
    Task RunAsync(
        Uri streamUri,
        string token,
        IScreenStreamSink sink,
        CancellationToken cancellationToken);
}
