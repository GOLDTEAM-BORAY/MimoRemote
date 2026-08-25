using LanScreen.Server.Core.Viewer;

namespace LanScreen.Server.Core.Tests.Viewer;

public sealed class RemoteConnectionSettingsTests
{
    [Theory]
    [InlineData("", "51900", "123456", "请输入上游电脑 IPv4")]
    [InlineData("192.168.43.20", "0", "123456", "端口必须在 1 到 65535 之间")]
    [InlineData("192.168.43.20", "51900", "12345", "配对码必须是 6 位数字")]
    public void ValidateRejectsInvalidInput(
        string host,
        string port,
        string code,
        string expectedMessage)
    {
        var result = RemoteConnectionSettings.Validate(host, port, code);

        Assert.False(result.IsValid);
        Assert.Equal(expectedMessage, result.ErrorMessage);
    }

    [Fact]
    public void ValidateBuildsHttpAndWebSocketUris()
    {
        var result = RemoteConnectionSettings.Validate("192.168.43.20", "51900", "123456");

        Assert.Equal("http://192.168.43.20:51900/api/pair", result.Settings!.PairUri.AbsoluteUri);
        Assert.Equal("ws://192.168.43.20:51900/stream", result.Settings.StreamUri.AbsoluteUri);
    }
}
