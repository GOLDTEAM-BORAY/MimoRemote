namespace LanScreen.Server.Core.Startup;

public static class StartupCommandBuilder
{
    public static string Build(string executablePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        if (executablePath.Contains('"', StringComparison.Ordinal))
        {
            throw new ArgumentException("The executable path cannot contain a quote.", nameof(executablePath));
        }

        return $"\"{executablePath}\" --autostart";
    }
}
