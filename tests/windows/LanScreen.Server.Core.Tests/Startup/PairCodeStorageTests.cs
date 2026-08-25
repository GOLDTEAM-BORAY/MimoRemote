using LanScreen.Server.Core.Startup;

namespace LanScreen.Server.Core.Tests.Startup;

public sealed class PairCodeStorageTests
{
    [Fact]
    public void PrepareMigratesLegacyProtectedBytesWithoutDeletingSource()
    {
        using var directory = new TemporaryDirectory();
        var legacyPath = Path.Combine(directory.Path, "LanScreen", "pair-code.dat");
        Directory.CreateDirectory(Path.GetDirectoryName(legacyPath)!);
        var protectedBytes = new byte[] { 1, 3, 5, 7 };
        File.WriteAllBytes(legacyPath, protectedBytes);

        var result = PairCodeStorage.Prepare(directory.Path);

        Assert.Equal(
            Path.Combine(directory.Path, "BorayMstsc", "pair-code.dat"),
            result);
        Assert.Equal(protectedBytes, File.ReadAllBytes(result));
        Assert.True(File.Exists(legacyPath));
    }

    [Fact]
    public void PrepareReturnsCurrentPathWhenLegacyMigrationCannotCreateDirectory()
    {
        using var directory = new TemporaryDirectory();
        var legacyPath = Path.Combine(directory.Path, "LanScreen", "pair-code.dat");
        Directory.CreateDirectory(Path.GetDirectoryName(legacyPath)!);
        File.WriteAllBytes(legacyPath, [1, 2, 3]);
        File.WriteAllText(Path.Combine(directory.Path, "BorayMstsc"), "blocked");

        var result = PairCodeStorage.Prepare(directory.Path);

        Assert.Equal(
            Path.Combine(directory.Path, "BorayMstsc", "pair-code.dat"),
            result);
        Assert.True(File.Exists(legacyPath));
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            Directory.Delete(Path, recursive: true);
        }
    }
}
