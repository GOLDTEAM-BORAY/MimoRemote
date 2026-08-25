namespace LanScreen.Server.Core.Startup;

public sealed record LaunchOptions(bool StartMinimized)
{
    public static LaunchOptions Parse(IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        return new LaunchOptions(arguments.Any(argument =>
            string.Equals(argument, "--autostart", StringComparison.OrdinalIgnoreCase)));
    }
}
