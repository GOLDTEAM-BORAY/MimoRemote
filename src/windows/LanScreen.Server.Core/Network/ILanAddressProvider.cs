using System.Net;

namespace LanScreen.Server.Core.Network;

public interface ILanAddressProvider
{
    IReadOnlyList<IPAddress> GetCandidateAddresses();
}
