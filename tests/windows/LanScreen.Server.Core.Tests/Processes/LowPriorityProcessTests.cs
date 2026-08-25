using System.Diagnostics;
using LanScreen.Server.Core.Processes;

namespace LanScreen.Server.Core.Tests.Processes;

public sealed class LowPriorityProcessTests
{
    [Fact]
    public void StartRunsChildAtIdlePriority()
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "ping.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        startInfo.ArgumentList.Add("127.0.0.1");
        startInfo.ArgumentList.Add("-n");
        startInfo.ArgumentList.Add("10");

        using var process = LowPriorityProcess.Start(startInfo);
        try
        {
            Assert.Equal(ProcessPriorityClass.Idle, process.PriorityClass);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit();
            }
        }
    }
}
