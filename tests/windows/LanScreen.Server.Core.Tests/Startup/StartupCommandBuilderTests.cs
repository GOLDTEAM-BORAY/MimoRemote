using LanScreen.Server.Core.Startup;

namespace LanScreen.Server.Core.Tests.Startup;

public sealed class StartupCommandBuilderTests
{
    [Fact]
    public void BuildQuotesExecutableAndAddsAutostartArgument()
    {
        Assert.Equal(
            "\"C:\\Program Files\\BorayMstsc\\BorayMstsc.exe\" --autostart",
            StartupCommandBuilder.Build("C:\\Program Files\\BorayMstsc\\BorayMstsc.exe"));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("C:\\Apps\\Boray\"Mstsc.exe")]
    public void BuildRejectsPathsThatCannotBeSafelyQuoted(string executablePath)
    {
        Assert.Throws<ArgumentException>(() => StartupCommandBuilder.Build(executablePath));
    }
}
