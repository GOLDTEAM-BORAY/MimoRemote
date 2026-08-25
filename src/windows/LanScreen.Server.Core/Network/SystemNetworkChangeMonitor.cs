using System.Net.NetworkInformation;

namespace LanScreen.Server.Core.Network;

public sealed class SystemNetworkChangeMonitor : INetworkChangeMonitor
{
    private int _disposed;

    public SystemNetworkChangeMonitor()
    {
        NetworkChange.NetworkAddressChanged += NetworkChange_NetworkAddressChanged;
    }

    public event EventHandler? AddressChanged;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        NetworkChange.NetworkAddressChanged -= NetworkChange_NetworkAddressChanged;
        AddressChanged = null;
    }

    private void NetworkChange_NetworkAddressChanged(object? sender, EventArgs e)
    {
        AddressChanged?.Invoke(this, EventArgs.Empty);
    }
}
