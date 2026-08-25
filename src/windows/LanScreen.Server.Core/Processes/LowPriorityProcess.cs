using System.Diagnostics;

namespace LanScreen.Server.Core.Processes;

public static class LowPriorityProcess
{
    public static Process Start(ProcessStartInfo startInfo)
    {
        ArgumentNullException.ThrowIfNull(startInfo);

        var process = new Process { StartInfo = startInfo };
        var started = false;
        try
        {
            started = process.Start();
            if (!started)
            {
                throw new InvalidOperationException("The low-priority process could not be started.");
            }

            process.PriorityClass = ProcessPriorityClass.Idle;
            return process;
        }
        catch
        {
            if (started)
            {
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                        process.WaitForExit();
                    }
                }
                catch
                {
                }
            }

            process.Dispose();
            throw;
        }
    }
}
