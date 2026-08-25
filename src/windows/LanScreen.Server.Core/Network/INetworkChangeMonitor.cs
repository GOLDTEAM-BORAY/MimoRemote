namespace LanScreen.Server.Core.Network;

public interface INetworkChangeMonitor : IDisposable
{
    event EventHandler? AddressChanged;
}
