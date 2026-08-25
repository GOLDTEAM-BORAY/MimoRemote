using System.Globalization;
using System.Net;
using System.Net.Sockets;
using LanScreen.Server.Core.Network;

namespace LanScreen.Server.Core.Viewer;

public sealed record RemoteConnectionSettings(IPAddress Address, int Port, string PairCode)
{
    public Uri PairUri => new($"http://{Address}:{Port}/api/pair", UriKind.Absolute);

    public Uri StreamUri => new($"ws://{Address}:{Port}/stream", UriKind.Absolute);

    public static RemoteConnectionValidation Validate(string host, string port, string pairCode)
    {
        if (!IPAddress.TryParse(host, out var address)
            || address.AddressFamily != AddressFamily.InterNetwork
            || !LanAddressProvider.IsUsable(address))
        {
            return new RemoteConnectionValidation(null, "请输入上游电脑 IPv4");
        }

        if (!int.TryParse(port, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedPort)
            || parsedPort is < 1 or > 65535)
        {
            return new RemoteConnectionValidation(null, "端口必须在 1 到 65535 之间");
        }

        if (pairCode is not { Length: 6 } || !pairCode.All(character => character is >= '0' and <= '9'))
        {
            return new RemoteConnectionValidation(null, "配对码必须是 6 位数字");
        }

        return new RemoteConnectionValidation(new RemoteConnectionSettings(address, parsedPort, pairCode), null);
    }
}

public sealed record RemoteConnectionValidation(
    RemoteConnectionSettings? Settings,
    string? ErrorMessage)
{
    public bool IsValid => Settings is not null;
}
