using LanScreen.Server.Core.Startup;

namespace LanScreen.Server.Core.Tests.Startup;

public sealed class LaunchOptionsTests
{
    [Theory]
    [InlineData(new string[0], false)]
    [InlineData(new[] { "--autostart" }, true)]
    [InlineData(new[] { "--AUTOSTART" }, true)]
    [InlineData(new[] { "--autostart=true" }, false)]
    [InlineData(new[] { " --autostart" }, false)]
    [InlineData(new[] { "/autostart" }, false)]
    public void ParseRecognizesOnlyAutostart(string[] arguments, bool expected)
    {
        Assert.Equal(expected, LaunchOptions.Parse(arguments).StartMinimized);
    }

    [Fact]
    public void ParseFindsAutostartAmongUnrelatedArguments()
    {
        var result = LaunchOptions.Parse(["--diagnostic", "--autostart"]);

        Assert.True(result.StartMinimized);
    }
}
