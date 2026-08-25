using System.Buffers;

namespace LanScreen.Server.Core.Viewer;

public sealed class FfmpegVideoDecoder : IVideoDecoder
{
    private readonly string _executablePath;
    private readonly MemoryPool<byte> _memoryPool;
    private readonly IFfmpegDecoderProcessFactory _processFactory;
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly object _stateGate = new();
    private readonly object _diagnosticsGate = new();
    private readonly Queue<string> _diagnostics = new(40);
    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private IFfmpegDecoderProcess? _process;
    private CancellationTokenSource? _readCancellation;
    private Task _outputTask = Task.CompletedTask;
    private Task _stderrTask = Task.CompletedTask;
    private Task _monitorTask = Task.CompletedTask;
    private bool _started;
    private bool _stopRequested;
    private bool _processDisposed;
    private bool _disposed;

    public FfmpegVideoDecoder(
        string executablePath,
        MemoryPool<byte>? memoryPool = null,
        IFfmpegDecoderProcessFactory? processFactory = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        _executablePath = executablePath;
        _memoryPool = memoryPool ?? MemoryPool<byte>.Shared;
        _processFactory = processFactory ?? new SystemFfmpegDecoderProcessFactory();
    }

    public Task Completion => _completion.Task;

    public async Task StartAsync(
        StreamMetadata metadata,
        IDecodedFrameSink sink,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentNullException.ThrowIfNull(sink);
        cancellationToken.ThrowIfCancellationRequested();
        ValidateFrameSize(metadata);

        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_stateGate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_started)
                {
                    throw new InvalidOperationException("This decoder instance can only be started once.");
                }

                _started = true;
            }

            IFfmpegDecoderProcess? process = null;
            try
            {
                process = _processFactory.Start(_executablePath, FfmpegDecodeCommandBuilder.Build());
                var readCancellation = new CancellationTokenSource();
                lock (_stateGate)
                {
                    _process = process;
                    _readCancellation = readCancellation;
                }

                _stderrTask = DrainStandardErrorAsync(process, readCancellation.Token);
                _outputTask = ReadOutputAsync(process, metadata, sink, readCancellation.Token);
                _monitorTask = MonitorProcessAsync(process, _stderrTask);
                process = null;
            }
            catch (Exception exception)
            {
                if (process is not null)
                {
                    await TerminateAndDisposeAfterFailedStartAsync(process).ConfigureAwait(false);
                }

                _completion.TrySetException(exception);
                throw;
            }
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public async ValueTask WriteAsync(
        ReadOnlyMemory<byte> h264,
        CancellationToken cancellationToken)
    {
        await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            IFfmpegDecoderProcess process;
            lock (_stateGate)
            {
                if (!_started || _process is null)
                {
                    throw new InvalidOperationException("The decoder has not been started.");
                }

                if (_stopRequested || _processDisposed)
                {
                    throw new InvalidOperationException("The decoder has already stopped.");
                }

                process = _process;
            }

            await process.StandardInput.WriteAsync(h264, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            IFfmpegDecoderProcess? process;
            CancellationTokenSource? readCancellation;
            bool exitedBeforeStop;
            lock (_stateGate)
            {
                if (_processDisposed)
                {
                    return;
                }

                process = _process;
                readCancellation = _readCancellation;
                if (process is null)
                {
                    _stopRequested = true;
                    _completion.TrySetResult();
                    return;
                }

                exitedBeforeStop = process.HasExited && !_completion.Task.IsCompleted;
                _stopRequested = true;
            }

            readCancellation?.Cancel();

            Exception? stopError = null;
            await _writeGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                process.StandardInput.Close();
            }
            catch (Exception exception)
            {
                stopError = exception;
            }
            finally
            {
                _writeGate.Release();
            }

            try
            {
                if (!process.HasExited)
                {
                    process.KillProcessTree();
                }

                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                stopError ??= exception;
            }

            await Task.WhenAll(_outputTask, _stderrTask, _monitorTask).ConfigureAwait(false);
            var unexpectedExitError = exitedBeforeStop
                ? CreateUnexpectedExitException(process)
                : null;

            try
            {
                await process.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                stopError ??= exception;
            }

            lock (_stateGate)
            {
                _processDisposed = true;
                _process = null;
                _readCancellation = null;
            }

            readCancellation?.Dispose();

            if (unexpectedExitError is not null)
            {
                _completion.TrySetException(unexpectedExitError);
            }
            else if (stopError is not null)
            {
                _completion.TrySetException(stopError);
                throw stopError;
            }
            else
            {
                _completion.TrySetResult();
            }
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        lock (_stateGate)
        {
            if (_disposed)
            {
                return;
            }
        }

        await StopAsync(CancellationToken.None).ConfigureAwait(false);
        lock (_stateGate)
        {
            _disposed = true;
        }

        _writeGate.Dispose();
        _lifecycleGate.Dispose();
    }

    private static void ValidateFrameSize(StreamMetadata metadata)
    {
        if (metadata.Width <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(metadata), "Width must be positive.");
        }

        if (metadata.Height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(metadata), "Height must be positive.");
        }

        _ = checked(metadata.Width * metadata.Height * 4);
    }

    private async Task ReadOutputAsync(
        IFfmpegDecoderProcess process,
        StreamMetadata metadata,
        IDecodedFrameSink sink,
        CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                var frame = await RawFrameReader.ReadAsync(
                    process.StandardOutput,
                    metadata.Width,
                    metadata.Height,
                    _memoryPool,
                    cancellationToken).ConfigureAwait(false);
                if (frame is null)
                {
                    return;
                }

                try
                {
                    if (!sink.TryWrite(frame))
                    {
                        frame.Dispose();
                    }
                }
                catch
                {
                    frame.Dispose();
                    throw;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            SignalFailure(exception, process);
        }
    }

    private async Task DrainStandardErrorAsync(
        IFfmpegDecoderProcess process,
        CancellationToken cancellationToken)
    {
        try
        {
            while (await process.StandardError.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
            {
                lock (_diagnosticsGate)
                {
                    if (_diagnostics.Count == 40)
                    {
                        _diagnostics.Dequeue();
                    }

                    _diagnostics.Enqueue(line);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            SignalFailure(new IOException("Failed to read FFmpeg diagnostics.", exception), process);
        }
    }

    private async Task MonitorProcessAsync(
        IFfmpegDecoderProcess process,
        Task stderrTask)
    {
        try
        {
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            await stderrTask.ConfigureAwait(false);
            if (!IsStopRequested())
            {
                SignalFailure(CreateUnexpectedExitException(process), process);
            }
        }
        catch (Exception exception)
        {
            if (!IsStopRequested())
            {
                SignalFailure(new IOException("Failed while monitoring the FFmpeg decoder process.", exception), process);
            }
        }
    }

    private IOException CreateUnexpectedExitException(IFfmpegDecoderProcess process)
    {
        string diagnostics;
        lock (_diagnosticsGate)
        {
            diagnostics = string.Join(Environment.NewLine, _diagnostics);
        }

        var message = $"FFmpeg decoder exited unexpectedly with code {process.ExitCode}.";
        if (diagnostics.Length != 0)
        {
            message += Environment.NewLine + diagnostics;
        }

        return new IOException(message);
    }

    private bool IsStopRequested()
    {
        lock (_stateGate)
        {
            return _stopRequested;
        }
    }

    private void SignalFailure(Exception exception, IFfmpegDecoderProcess process)
    {
        if (!_completion.TrySetException(exception))
        {
            return;
        }

        CancellationTokenSource? readCancellation;
        lock (_stateGate)
        {
            readCancellation = _readCancellation;
        }

        readCancellation?.Cancel();
        try
        {
            process.StandardInput.Close();
        }
        catch (Exception)
        {
        }

        try
        {
            if (!process.HasExited)
            {
                process.KillProcessTree();
            }
        }
        catch (Exception)
        {
        }
    }

    private static async Task TerminateAndDisposeAfterFailedStartAsync(
        IFfmpegDecoderProcess process)
    {
        try
        {
            process.StandardInput.Close();
            if (!process.HasExited)
            {
                process.KillProcessTree();
            }

            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            await process.DisposeAsync().ConfigureAwait(false);
        }
    }
}
