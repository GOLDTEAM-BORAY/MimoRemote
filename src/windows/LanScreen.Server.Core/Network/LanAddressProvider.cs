using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace LanScreen.Server.Core.Network;

public sealed class LanAddressProvider : ILanAddressProvider
{
    private static readonly string[] VirtualInterfaceMarkers =
    [
        "virtual",
        "vmware",
        "hyper-v",
        "vpn",
        "wsl",
        "docker",
    ];

    public IReadOnlyList<IPAddress> GetCandidateAddresses()
    {
        return NetworkInterface.GetAllNetworkInterfaces()
            .Where(IsCandidateInterface)
            .SelectMany(networkInterface => networkInterface.GetIPProperties().UnicastAddresses)
            .Select(address => address.Address)
            .Where(IsUsable)
            .Distinct()
            .OrderBy(address => address.ToString(), StringComparer.Ordinal)
            .ToArray();
    }

    public static bool IsUsable(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(address))
        {
            return false;
        }

        var bytes = address.GetAddressBytes();
        return bytes[0] == 10
            || (bytes[0] == 172 && bytes[1] is >= 16 and <= 31)
            || (bytes[0] == 192 && bytes[1] == 168);
    }

    private static bool IsCandidateInterface(NetworkInterface networkInterface)
    {
        if (networkInterface.OperationalStatus != OperationalStatus.Up
            || networkInterface.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
        {
            return false;
        }

        var identity = $"{networkInterface.Name} {networkInterface.Description}";
        if (VirtualInterfaceMarkers.Any(marker => identity.Contains(marker, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        return networkInterface.GetIPProperties().GatewayAddresses.Any(
            gateway => gateway.Address.AddressFamily == AddressFamily.InterNetwork
                       && !gateway.Address.Equals(IPAddress.Any));
    }
}
