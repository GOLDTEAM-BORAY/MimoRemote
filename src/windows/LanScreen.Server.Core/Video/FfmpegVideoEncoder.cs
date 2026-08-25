using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using LanScreen.Server.Core.Processes;

namespace LanScreen.Server.Core.Video;

public sealed class FfmpegVideoEncoder : IVideoEncoder
{
    private readonly string _executablePath;

    public FfmpegVideoEncoder(string executablePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        _executablePath = executablePath;
    }

    public async IAsyncEnumerable<H264AccessUnit> EncodeAsync(
        StreamSettings settings,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (!File.Exists(_executablePath))
        {
            throw new FileNotFoundException("FFmpeg executable was not found. Run scripts/bootstrap-ffmpeg.ps1.", _executablePath);
        }

        var channel = Channel.CreateBounded<H264AccessUnit>(new BoundedChannelOptions(8)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = true,
        });

        using var producerCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var producer = ProduceAsync(channel.Writer, settings, producerCancellation.Token);
        try
        {
            await foreach (var accessUnit in channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                yield return accessUnit;
            }
        }
        finally
        {
            producerCancellation.Cancel();
            try
            {
                await producer.ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (producerCancellation.IsCancellationRequested)
            {
            }
        }
    }

    private async Task ProduceAsync(
        ChannelWriter<H264AccessUnit> writer,
        StreamSettings settings,
        CancellationToken cancellationToken)
    {
        Exception? error = null;
        try
        {
            if (!settings.UseHardwareEncoding)
            {
                await RunProcessAsync(writer, settings, cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
                try
                {
                    await RunProcessAsync(writer, settings, cancellationToken).ConfigureAwait(false);
                }
                catch (FfmpegProcessException exception) when (!exception.ProducedVideo)
                {
                    await RunProcessAsync(writer, settings with { UseHardwareEncoding = false }, cancellationToken)
                        .ConfigureAwait(false);
                }
            }
        }
        catch (Exception exception)
        {
            error = exception;
            throw;
        }
        finally
        {
            writer.TryComplete(error);
        }
    }

    private async Task RunProcessAsync(
        ChannelWriter<H264AccessUnit> writer,
        StreamSettings settings,
        CancellationToken cancellationToken)
    {
        using var process = LowPriorityProcess.Start(CreateProcessStartInfo(settings));

        var diagnostics = new Queue<string>(40);
        var stderrTask = DrainStandardErrorAsync(process, diagnostics, cancellationToken);
        var producedVideo = false;
        try
        {
            var parser = new H264AnnexBParser();
            var buffer = new byte[64 * 1024];
            while (true)
            {
                var read = await process.StandardOutput.BaseStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                foreach (var accessUnit in parser.Feed(buffer.AsSpan(0, read)))
                {
                    producedVideo = true;
                    await writer.WriteAsync(accessUnit, cancellationToken).ConfigureAwait(false);
                }
            }

            foreach (var accessUnit in parser.Complete())
            {
                producedVideo = true;
                await writer.WriteAsync(accessUnit, cancellationToken).ConfigureAwait(false);
            }

            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            await stderrTask.ConfigureAwait(false);
            if (process.ExitCode != 0)
            {
                throw new FfmpegProcessException(process.ExitCode, producedVideo, string.Join(Environment.NewLine, diagnostics));
            }
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    private ProcessStartInfo CreateProcessStartInfo(StreamSettings settings)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = _executablePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        foreach (var argument in FfmpegCommandBuilder.Build(settings, "pipe:1"))
        {
            startInfo.ArgumentList.Add(argument);
        }

        return startInfo;
    }

    private static async Task DrainStandardErrorAsync(
        Process process,
        Queue<string> diagnostics,
        CancellationToken cancellationToken)
    {
        while (await process.StandardError.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            if (diagnostics.Count == 40)
            {
                diagnostics.Dequeue();
            }

            diagnostics.Enqueue(line);
        }
    }

    private sealed class FfmpegProcessException : Exception
    {
        public FfmpegProcessException(int exitCode, bool producedVideo, string diagnostics)
            : base($"FFmpeg exited with code {exitCode}.{Environment.NewLine}{diagnostics}")
        {
            ProducedVideo = producedVideo;
        }

        public bool ProducedVideo { get; }
    }
}
