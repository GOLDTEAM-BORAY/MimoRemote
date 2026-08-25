using System.Diagnostics;
using LanScreen.Server.Core.Processes;

namespace LanScreen.Server.Core.Viewer;

public sealed class SystemFfmpegDecoderProcessFactory : IFfmpegDecoderProcessFactory
{
    public IFfmpegDecoderProcess Start(
        string executablePath,
        IReadOnlyList<string> arguments)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        ArgumentNullException.ThrowIfNull(arguments);

        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        Process? process = null;
        try
        {
            process = LowPriorityProcess.Start(startInfo);
            return new SystemFfmpegDecoderProcess(process);
        }
        catch
        {
            process?.Dispose();
            throw;
        }
    }

    private sealed class SystemFfmpegDecoderProcess : IFfmpegDecoderProcess
    {
        private readonly Process _process;

        public SystemFfmpegDecoderProcess(Process process)
        {
            _process = process;
        }

        public Stream StandardInput => _process.StandardInput.BaseStream;

        public Stream StandardOutput => _process.StandardOutput.BaseStream;

        public TextReader StandardError => _process.StandardError;

        public bool HasExited => _process.HasExited;

        public int ExitCode => _process.ExitCode;

        public Task WaitForExitAsync(CancellationToken cancellationToken)
        {
            return _process.WaitForExitAsync(cancellationToken);
        }

        public void KillProcessTree()
        {
            _process.Kill(entireProcessTree: true);
        }

        public ValueTask DisposeAsync()
        {
            _process.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
