using LanScreen.Server.Core.Startup;
using Microsoft.Win32;

namespace LanScreen.Server;

public sealed record StartupRegistrationResult(bool Registered, string? Warning);

public sealed class CurrentUserStartupRegistration
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "BorayMstsc";
    private const string RegistrationWarning =
        "Automatic startup could not be registered for the current user.";

    public StartupRegistrationResult EnsureRegistered(string executablePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);

        try
        {
            using var runKey = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (runKey is null)
            {
                return new StartupRegistrationResult(false, RegistrationWarning);
            }

            runKey.SetValue(
                ValueName,
                StartupCommandBuilder.Build(Environment.ProcessPath!),
                RegistryValueKind.String);
            return new StartupRegistrationResult(true, null);
        }
        catch (Exception)
        {
            return new StartupRegistrationResult(false, RegistrationWarning);
        }
    }
}
