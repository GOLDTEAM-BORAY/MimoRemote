using LanScreen.Server.Core.Ui;

namespace LanScreen.Server.Core.Tests.Ui;

public sealed class RemoteViewerFormStateTests
{
    [Fact]
    public void ValidateRejectsInvalidIpv4()
    {
        var form = new RemoteViewerFormState
        {
            Host = "not-an-ip",
            Port = "51900",
            PairCode = "123456",
        };

        var result = form.Validate();

        Assert.False(result.IsValid);
        Assert.Contains("IPv4", result.ErrorMessage);
    }

    [Theory]
    [InlineData("0", "123456", "1 到 65535")]
    [InlineData("51900", "12345", "6 位数字")]
    public void ValidateDelegatesPortAndPairCodeRules(
        string port,
        string pairCode,
        string expectedError)
    {
        var form = new RemoteViewerFormState
        {
            Host = "192.168.43.20",
            Port = port,
            PairCode = pairCode,
        };

        var result = form.Validate();

        Assert.False(result.IsValid);
        Assert.Contains(expectedError, result.ErrorMessage);
    }

    [Fact]
    public void ValidateReturnsSettingsForValidForm()
    {
        var form = new RemoteViewerFormState
        {
            Host = "192.168.43.20",
            Port = "51900",
            PairCode = "123456",
        };

        var result = form.Validate();

        Assert.True(result.IsValid);
        Assert.Equal("192.168.43.20", result.Settings!.Address.ToString());
        Assert.Equal(51900, result.Settings.Port);
        Assert.Equal("123456", result.Settings.PairCode);
    }
}
