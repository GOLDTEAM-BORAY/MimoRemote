using System.Text;
using LanScreen.Server;

namespace LanScreen.Server.Core.Tests.Startup;

public sealed class WindowsDpapiSecretProtectorTests
{
    [Fact]
    public void ProtectAndUnprotectRoundTripsForCurrentUserWithoutPlaintextStorage()
    {
        var plaintext = Encoding.UTF8.GetBytes("current-user-secret");
        var protector = new WindowsDpapiSecretProtector();

        var protectedData = protector.Protect(plaintext);
        var unprotected = protector.Unprotect(protectedData);

        Assert.False(protectedData.SequenceEqual(plaintext));
        Assert.Equal(plaintext, unprotected);
    }
}
