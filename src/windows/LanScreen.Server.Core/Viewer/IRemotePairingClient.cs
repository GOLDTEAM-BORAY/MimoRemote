namespace LanScreen.Server.Core.Viewer;

public interface IRemotePairingClient
{
    Task<RemotePairingResult> PairAsync(
        RemoteConnectionSettings settings,
        CancellationToken cancellationToken);
}
