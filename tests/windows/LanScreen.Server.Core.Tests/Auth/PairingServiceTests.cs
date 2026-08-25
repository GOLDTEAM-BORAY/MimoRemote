using LanScreen.Server.Core.Auth;

namespace LanScreen.Server.Core.Tests.Auth;

public sealed class PairingServiceTests
{
    [Fact]
    public void ValidCodeReturnsUsableMemoryToken()
    {
        var service = new PairingService("123456", new TestTimeProvider());

        var result = service.Pair("192.168.43.1", "123456");

        Assert.Equal(PairingStatus.Success, result.Status);
        Assert.NotNull(result.Token);
        Assert.True(service.ValidateToken(result.Token));
    }

    [Fact]
    public void FifthBadCodeBlocksSourceForSixtySeconds()
    {
        var clock = new TestTimeProvider();
        var service = new PairingService("123456", clock);
        for (var index = 0; index < 5; index++)
        {
            Assert.Equal(PairingStatus.InvalidCode, service.Pair("192.168.43.1", "000000").Status);
        }

        Assert.Equal(PairingStatus.RateLimited, service.Pair("192.168.43.1", "123456").Status);
        clock.Advance(TimeSpan.FromSeconds(60));
        Assert.Equal(PairingStatus.Success, service.Pair("192.168.43.1", "123456").Status);
    }

    [Fact]
    public void RateLimitIsIndependentForEachSource()
    {
        var service = new PairingService("123456", new TestTimeProvider());
        for (var index = 0; index < 5; index++)
        {
            service.Pair("192.168.43.1", "000000");
        }

        Assert.Equal(PairingStatus.Success, service.Pair("192.168.43.2", "123456").Status);
    }

    [Theory]
    [InlineData("")]
    [InlineData("12345")]
    [InlineData("1234567")]
    [InlineData("abcdef")]
    public void ConstructorRejectsInvalidPairCode(string code)
    {
        Assert.Throws<ArgumentException>(() => new PairingService(code, new TestTimeProvider()));
    }

    private sealed class TestTimeProvider : TimeProvider
    {
        private DateTimeOffset _utcNow = new(2026, 8, 25, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void Advance(TimeSpan duration) => _utcNow += duration;
    }
}
