using System.Buffers;

namespace LanScreen.Server.Core.Viewer;

public sealed class FfmpegVideoDecoder : IVideoDecoder
{
    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(5);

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
    private Stream? _standardInput;
    private CancellationTokenSource? _readCancellation;
    private CancellationTokenSource? _writeCancellation;
    private Task _outputTask = Task.CompletedTask;
    private Task _stderrTask = Task.CompletedTask;
    private Task _monitorTask = Task.CompletedTask;
    private Task? _stopTask;
    private DecoderState _state = DecoderState.Created;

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
                ObjectDisposedException.ThrowIf(_state == DecoderState.Disposed, this);
                if (_state != DecoderState.Created)
                {
                    throw new InvalidOperationException("This decoder instance can only be started once.");
                }

                _state = DecoderState.Starting;
            }

            IFfmpegDecoderProcess? process = null;
            try
            {
                process = _processFactory.Start(_executablePath, FfmpegDecodeCommandBuilder.Build());
                var standardInput = process.StandardInput;
                var standardOutput = process.StandardOutput;
                var standardError = process.StandardError;
                var readCancellation = new CancellationTokenSource();
                var writeCancellation = new CancellationTokenSource();

                lock (_stateGate)
                {
                    _process = process;
                    _standardInput = standardInput;
                    _readCancellation = readCancellation;
                    _writeCancellation = writeCancellation;
                    _state = DecoderState.Running;
                }

                _stderrTask = DrainStandardErrorAsync(process, standardError, readCancellation.Token);
                _outputTask = ReadOutputAsync(process, standardOutput, metadata, sink, readCancellation.Token);
                _monitorTask = MonitorProcessAsync(process, _stderrTask);
                process = null;
            }
            catch (Exception exception)
            {
                lock (_stateGate)
                {
                    _state = DecoderState.Stopping;
                }

                if (process is not null)
                {
                    await TerminateAndDisposeAfterFailedStartAsync(process).ConfigureAwait(false);
                }

                lock (_stateGate)
                {
                    _state = DecoderState.Stopped;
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
        Stream standardInput;
        CancellationToken stopToken;
        lock (_stateGate)
        {
            if (_state != DecoderState.Running || _standardInput is null || _writeCancellation is null)
            {
                throw new InvalidOperationException("The decoder is not running.");
            }

            standardInput = _standardInput;
            stopToken = _writeCancellation.Token;
        }

        using var linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            stopToken);
        await _writeGate.WaitAsync(linkedCancellation.Token).ConfigureAwait(false);
        try
        {
            lock (_stateGate)
            {
                if (_state != DecoderState.Running)
                {
                    throw new OperationCanceledException(linkedCancellation.Token);
                }
            }

            await standardInput.WriteAsync(h264, linkedCancellation.Token).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        var stopTask = await BeginStopAsync(cancellationToken).ConfigureAwait(false);
        await stopTask.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        var stopTask = await BeginStopAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            await stopTask.ConfigureAwait(false);
        }
        finally
        {
            lock (_stateGate)
            {
                _state = DecoderState.Disposed;
            }
        }
    }

    private async Task<Task> BeginStopAsync(CancellationToken cancellationToken)
    {
        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_stateGate)
            {
                if (_state == DecoderState.Disposed)
                {
                    return _stopTask ?? Task.CompletedTask;
                }

                if (_stopTask is not null)
                {
                    return _stopTask;
                }

                _state = DecoderState.Stopping;
                _stopTask = StopCoreAsync(
                    _process,
                    _standardInput,
                    _readCancellation,
                    _writeCancellation);
                return _stopTask;
            }
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    private async Task StopCoreAsync(
        IFfmpegDecoderProcess? process,
        Stream? standardInput,
        CancellationTokenSource? readCancellation,
        CancellationTokenSource? writeCancellation)
    {
        if (process is null)
        {
            lock (_stateGate)
            {
                _state = DecoderState.Stopped;
            }

            _completion.TrySetResult();
            return;
        }

        var exitedBeforeStop = process.HasExited && !_completion.Task.IsCompleted;
        Exception? stopError = null;

        TryCancel(readCancellation, ref stopError);
        TryCancel(writeCancellation, ref stopError);
        TryClose(standardInput, ref stopError);
        TryKill(process, ref stopError);

        try
        {
            await process.WaitForExitAsync(CancellationToken.None)
                .WaitAsync(ShutdownTimeout).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            stopError ??= exception;
            TryKill(process, ref stopError);
        }

        try
        {
            await Task.WhenAll(_outputTask, _stderrTask, _monitorTask)
                .WaitAsync(ShutdownTimeout).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            stopError ??= exception;
        }

        var unexpectedExitError = exitedBeforeStop
            ? CreateUnexpectedExitException(process)
            : null;

        var writeGateAcquired = false;
        try
        {
            writeGateAcquired = await _writeGate.WaitAsync(ShutdownTimeout).ConfigureAwait(false);
            if (!writeGateAcquired)
            {
                stopError ??= new TimeoutException("A pending FFmpeg stdin write did not stop in time.");
            }
        }
        catch (Exception exception)
        {
            stopError ??= exception;
        }
        finally
        {
            if (writeGateAcquired)
            {
                _writeGate.Release();
            }
        }

        try
        {
            await process.DisposeAsync().AsTask()
                .WaitAsync(ShutdownTimeout).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            stopError ??= exception;
        }

        lock (_stateGate)
        {
            _process = null;
            _standardInput = null;
            _readCancellation = null;
            _writeCancellation = null;
            _state = DecoderState.Stopped;
        }

        readCancellation?.Dispose();
        writeCancellation?.Dispose();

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
        Stream standardOutput,
        StreamMetadata metadata,
        IDecodedFrameSink sink,
        CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                var frame = await RawFrameReader.ReadAsync(
                    standardOutput,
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
        TextReader standardError,
        CancellationToken cancellationToken)
    {
        try
        {
            while (await standardError.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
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
            if (!IsStoppingOrStopped())
            {
                SignalFailure(CreateUnexpectedExitException(process), process);
            }
        }
        catch (Exception exception)
        {
            if (!IsStoppingOrStopped())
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

    private bool IsStoppingOrStopped()
    {
        lock (_stateGate)
        {
            return _state is DecoderState.Stopping or DecoderState.Stopped or DecoderState.Disposed;
        }
    }

    private void SignalFailure(Exception exception, IFfmpegDecoderProcess process)
    {
        if (!_completion.TrySetException(exception))
        {
            return;
        }

        CancellationTokenSource? readCancellation;
        CancellationTokenSource? writeCancellation;
        Stream? standardInput;
        lock (_stateGate)
        {
            readCancellation = _readCancellation;
            writeCancellation = _writeCancellation;
            standardInput = _standardInput;
        }

        Exception? ignored = null;
        TryCancel(readCancellation, ref ignored);
        TryCancel(writeCancellation, ref ignored);
        TryClose(standardInput, ref ignored);
        TryKill(process, ref ignored);
    }

    private static async Task TerminateAndDisposeAfterFailedStartAsync(
        IFfmpegDecoderProcess process)
    {
        Exception? ignored = null;
        Stream? standardInput = null;
        try
        {
            standardInput = process.StandardInput;
        }
        catch (Exception)
        {
        }

        TryClose(standardInput, ref ignored);
        TryKill(process, ref ignored);

        try
        {
            await process.WaitForExitAsync(CancellationToken.None)
                .WaitAsync(ShutdownTimeout).ConfigureAwait(false);
        }
        catch (Exception)
        {
        }

        try
        {
            await process.DisposeAsync().AsTask()
                .WaitAsync(ShutdownTimeout).ConfigureAwait(false);
        }
        catch (Exception)
        {
        }
    }

    private static void TryCancel(
        CancellationTokenSource? cancellation,
        ref Exception? error)
    {
        try
        {
            cancellation?.Cancel();
        }
        catch (Exception exception)
        {
            error ??= exception;
        }
    }

    private static void TryClose(Stream? stream, ref Exception? error)
    {
        try
        {
            stream?.Close();
        }
        catch (Exception exception)
        {
            error ??= exception;
        }
    }

    private static void TryKill(IFfmpegDecoderProcess process, ref Exception? error)
    {
        try
        {
            if (!process.HasExited)
            {
                process.KillProcessTree();
            }
        }
        catch (Exception exception)
        {
            error ??= exception;
        }
    }

    private enum DecoderState
    {
        Created,
        Starting,
        Running,
        Stopping,
        Stopped,
        Disposed,
    }
}
