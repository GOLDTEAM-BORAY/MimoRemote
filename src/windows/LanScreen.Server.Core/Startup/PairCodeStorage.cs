namespace LanScreen.Server.Core.Startup;

public static class PairCodeStorage
{
    public static string Prepare(string localApplicationData)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(localApplicationData);

        var currentPath = Path.Combine(
            localApplicationData,
            "BorayMstsc",
            "pair-code.dat");
        if (File.Exists(currentPath))
        {
            return currentPath;
        }

        var legacyPath = Path.Combine(
            localApplicationData,
            "LanScreen",
            "pair-code.dat");
        if (!File.Exists(legacyPath))
        {
            return currentPath;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(currentPath)!);
            File.Copy(legacyPath, currentPath, overwrite: false);
        }
        catch (IOException) when (File.Exists(currentPath))
        {
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return currentPath;
    }
}
