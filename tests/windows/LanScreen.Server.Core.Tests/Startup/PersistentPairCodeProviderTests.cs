using System.Text;
using LanScreen.Server.Core.Startup;

namespace LanScreen.Server.Core.Tests.Startup;

public sealed class PersistentPairCodeProviderTests
{
    [Fact]
    public void GetOrCreateReusesProtectedValidPairCode()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "pair-code.dat");
        var protector = new ReversibleTestProtector();
        var first = new PersistentPairCodeProvider(path, protector, () => "123456").GetOrCreate();
        var second = new PersistentPairCodeProvider(path, protector, () => "654321").GetOrCreate();

        Assert.Equal("123456", first.PairCode);
        Assert.Equal("123456", second.PairCode);
        Assert.True(first.Persisted);
        Assert.True(first.Regenerated);
        Assert.True(second.Persisted);
        Assert.False(second.Regenerated);
        Assert.False(File.ReadAllBytes(path).SequenceEqual(Encoding.UTF8.GetBytes("123456")));
    }

    [Fact]
    public void GetOrCreateReplacesCorruptProtectedDataWithoutLoggingPlaintext()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "pair-code.dat");
        File.WriteAllBytes(path, [1, 2, 3]);

        var result = new PersistentPairCodeProvider(
            path,
            new ReversibleTestProtector { RejectUnprotect = true },
            () => "246810").GetOrCreate();

        Assert.Equal("246810", result.PairCode);
        Assert.True(result.Persisted);
        Assert.True(result.Regenerated);
        Assert.DoesNotContain("246810", result.Warning ?? string.Empty);
    }

    [Theory]
    [InlineData("12345")]
    [InlineData("1234567")]
    [InlineData("12345a")]
    [InlineData("\uFF11\uFF12\uFF13\uFF14\uFF15\uFF16")]
    public void GetOrCreateRejectsInvalidFactoryPairCode(string invalidCode)
    {
        using var directory = new TemporaryDirectory();
        var provider = new PersistentPairCodeProvider(
            Path.Combine(directory.Path, "pair-code.dat"),
            new ReversibleTestProtector(),
            () => invalidCode);

        Assert.Throws<InvalidOperationException>(() => provider.GetOrCreate());
        Assert.Empty(Directory.EnumerateFiles(directory.Path));
    }

    [Theory]
    [InlineData("12345")]
    [InlineData("1234567")]
    [InlineData("12345a")]
    [InlineData("\uFF11\uFF12\uFF13\uFF14\uFF15\uFF16")]
    public void GetOrCreateReplacesProtectedInvalidPairCode(string invalidCode)
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "pair-code.dat");
        var protector = new ReversibleTestProtector();
        File.WriteAllBytes(path, protector.Protect(Encoding.UTF8.GetBytes(invalidCode)));

        var result = new PersistentPairCodeProvider(path, protector, () => "135790").GetOrCreate();

        Assert.Equal("135790", result.PairCode);
        Assert.True(result.Persisted);
        Assert.True(result.Regenerated);
        Assert.DoesNotContain("135790", result.Warning ?? string.Empty);
    }

    [Fact]
    public void GetOrCreateReturnsInMemoryCodeAndCleansOnlyOwnTemporaryFileWhenPersistenceFails()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "pair-code.dat");
        var unrelatedPath = Path.Combine(directory.Path, "unrelated.tmp");
        File.WriteAllText(unrelatedPath, "keep");
        var protector = new ReversibleTestProtector { RejectProtect = true };

        var result = new PersistentPairCodeProvider(path, protector, () => "975310").GetOrCreate();

        Assert.Equal("975310", result.PairCode);
        Assert.False(result.Persisted);
        Assert.True(result.Regenerated);
        Assert.DoesNotContain("975310", result.Warning ?? string.Empty);
        Assert.Equal("keep", File.ReadAllText(unrelatedPath));
        Assert.Equal([unrelatedPath], Directory.EnumerateFiles(directory.Path));
    }

    private sealed class ReversibleTestProtector : ISecretProtector
    {
        private const byte Prefix = 0xA5;

        public bool RejectProtect { get; init; }

        public bool RejectUnprotect { get; init; }

        public byte[] Protect(byte[] plaintext)
        {
            if (RejectProtect)
            {
                throw new InvalidOperationException("Test protection failure.");
            }

            return [Prefix, .. plaintext.AsEnumerable().Reverse()];
        }

        public byte[] Unprotect(byte[] protectedData)
        {
            if (RejectUnprotect || protectedData.Length == 0 || protectedData[0] != Prefix)
            {
                throw new InvalidOperationException("Test unprotection failure.");
            }

            return protectedData[1..].AsEnumerable().Reverse().ToArray();
        }
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                $"BorayMstsc-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
    }
}
