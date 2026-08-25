using System.Buffers;
using LanScreen.Server.Core.Viewer;

namespace LanScreen.Server.Core.Tests.Viewer;

public sealed class FfmpegVideoDecoderTests
{
    private static readonly StreamMetadata DefaultMetadata = new(1, 4, 2, 15, 1_000_000, "h264");

    [Fact]
    public async Task StopAsyncKillsAndDisposesOnlyItsOwnedProcess()
    {
        var process = new FakeDecoderProcess();
        await using var decoder = CreateDecoder(process);
        await decoder.StartAsync(DefaultMetadata, new DisposingSink(), CancellationToken.None);

        await decoder.StopAsync();

        Assert.True(process.KillCalled);
        Assert.True(process.DisposeCalled);
        Assert.True(decoder.Completion.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task CompletionFaultsWhenFfmpegExitsUnexpectedly()
    {
        var process = new FakeDecoderProcess();
        await using var decoder = CreateDecoder(process);
        await decoder.StartAsync(DefaultMetadata, new DisposingSink(), CancellationToken.None);

        process.Exit(exitCode: 1);

        await Assert.ThrowsAsync<IOException>(() => decoder.Completion);
    }

    [Fact]
    public async Task CompletionFaultsWhenRawOutputEndsMidFrame()
    {
        var process = new FakeDecoderProcess(standardOutput: new MemoryStream(new byte[31]));
        await using var decoder = CreateDecoder(process);
        await decoder.StartAsync(DefaultMetadata, new DisposingSink(), CancellationToken.None);

        await Assert.ThrowsAsync<EndOfStreamException>(() => decoder.Completion);

        Assert.True(process.KillCalled);
    }

    [Fact]
    public async Task StartAsyncCanOnlyStartOneProcess()
    {
        var process = new FakeDecoderProcess();
        var factory = new SingleProcessFactory(process);
        await using var decoder = CreateDecoder(factory);
        await decoder.StartAsync(DefaultMetadata, new DisposingSink(), CancellationToken.None);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => decoder.StartAsync(DefaultMetadata, new DisposingSink(), CancellationToken.None));

        Assert.Equal(1, factory.StartCount);
    }

    [Fact]
    public async Task PreCanceledStartDoesNotCreateProcess()
    {
        var process = new FakeDecoderProcess();
        var factory = new SingleProcessFactory(process);
        await using var decoder = CreateDecoder(factory);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => decoder.StartAsync(DefaultMetadata, new DisposingSink(), cancellation.Token));

        Assert.Equal(0, factory.StartCount);
    }

    [Fact]
    public async Task UnexpectedExitIncludesOnlyLastFortyStderrLines()
    {
        var stderr = string.Join(Environment.NewLine, Enumerable.Range(0, 41).Select(index => $"line-{index}"));
        var process = new FakeDecoderProcess(standardError: new StringReader(stderr));
        await using var decoder = CreateDecoder(process);
        await decoder.StartAsync(DefaultMetadata, new DisposingSink(), CancellationToken.None);

        process.Exit(exitCode: 2);

        var error = await Assert.ThrowsAsync<IOException>(() => decoder.Completion);
        Assert.DoesNotContain("line-0", error.Message, StringComparison.Ordinal);
        Assert.Contains("line-1", error.Message, StringComparison.Ordinal);
        Assert.Contains("line-40", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StopAsyncPreservesExitFailureBeforeDisposingProcess()
    {
        var process = new FakeDecoderProcess(
            delayFirstWaitUntilSecond: true,
            throwIfExitCodeReadAfterDispose: true);
        await using var decoder = CreateDecoder(process);
        await decoder.StartAsync(DefaultMetadata, new DisposingSink(), CancellationToken.None);
        process.Exit(exitCode: 3);

        await decoder.StopAsync();

        var error = await Assert.ThrowsAsync<IOException>(() => decoder.Completion);
        Assert.Contains("code 3", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WriteAsyncSerializesDirectStandardInputWrites()
    {
        var input = new BlockingWriteStream();
        var process = new FakeDecoderProcess(standardInput: input);
        await using var decoder = CreateDecoder(process);
        await decoder.StartAsync(DefaultMetadata, new DisposingSink(), CancellationToken.None);

        var firstWrite = decoder.WriteAsync(new byte[] { 1 }, CancellationToken.None).AsTask();
        await input.FirstWriteStarted;
        var secondWrite = decoder.WriteAsync(new byte[] { 2 }, CancellationToken.None).AsTask();

        try
        {
            var observed = await Task.WhenAny(input.SecondWriteStarted, Task.Delay(TimeSpan.FromMilliseconds(100)));
            Assert.NotSame(input.SecondWriteStarted, observed);
        }
        finally
        {
            input.ReleaseFirstWrite();
            await Task.WhenAll(firstWrite, secondWrite);
        }
    }

    private static FfmpegVideoDecoder CreateDecoder(FakeDecoderProcess process)
    {
        return CreateDecoder(new SingleProcessFactory(process));
    }

    private static FfmpegVideoDecoder CreateDecoder(IFfmpegDecoderProcessFactory processFactory)
    {
        return new FfmpegVideoDecoder(
            "C:\\tools\\ffmpeg.exe",
            MemoryPool<byte>.Shared,
            processFactory);
    }

    private sealed class DisposingSink : IDecodedFrameSink
    {
        public bool TryWrite(DecodedFrame frame)
        {
            frame.Dispose();
            return true;
        }
    }

    private sealed class SingleProcessFactory : IFfmpegDecoderProcessFactory
    {
        private readonly FakeDecoderProcess _process;

        public SingleProcessFactory(FakeDecoderProcess process)
        {
            _process = process;
        }

        public int StartCount { get; private set; }

        public IFfmpegDecoderProcess Start(
            string executablePath,
            IReadOnlyList<string> arguments)
        {
            StartCount++;
            return _process;
        }
    }

    private sealed class FakeDecoderProcess : IFfmpegDecoderProcess
    {
        private readonly TaskCompletionSource _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly bool _delayFirstWaitUntilSecond;
        private readonly bool _throwIfExitCodeReadAfterDispose;
        private bool _hasExited;
        private int _exitCode;
        private int _waitCount;

        public FakeDecoderProcess(
            Stream? standardInput = null,
            Stream? standardOutput = null,
            TextReader? standardError = null,
            bool delayFirstWaitUntilSecond = false,
            bool throwIfExitCodeReadAfterDispose = false)
        {
            StandardInput = standardInput ?? new MemoryStream();
            StandardOutput = standardOutput ?? new CancellationBlockingStream();
            StandardError = standardError ?? TextReader.Null;
            _delayFirstWaitUntilSecond = delayFirstWaitUntilSecond;
            _throwIfExitCodeReadAfterDispose = throwIfExitCodeReadAfterDispose;
        }

        public Stream StandardInput { get; }

        public Stream StandardOutput { get; }

        public TextReader StandardError { get; }

        public bool HasExited => _hasExited;

        public int ExitCode => DisposeCalled && _throwIfExitCodeReadAfterDispose
            ? throw new ObjectDisposedException(nameof(FakeDecoderProcess))
            : _exitCode;

        public bool KillCalled { get; private set; }

        public bool DisposeCalled { get; private set; }

        public Task WaitForExitAsync(CancellationToken cancellationToken)
        {
            _waitCount++;
            if (_delayFirstWaitUntilSecond && _waitCount == 2)
            {
                _exit.TrySetResult();
            }

            return _exit.Task.WaitAsync(cancellationToken);
        }

        public void KillProcessTree()
        {
            KillCalled = true;
            Exit(-1);
        }

        public void Exit(int exitCode)
        {
            _exitCode = exitCode;
            _hasExited = true;
            if (!_delayFirstWaitUntilSecond)
            {
                _exit.TrySetResult();
            }
        }

        public async ValueTask DisposeAsync()
        {
            DisposeCalled = true;
            await StandardInput.DisposeAsync();
            await StandardOutput.DisposeAsync();
            StandardError.Dispose();
        }
    }

    private sealed class BlockingWriteStream : MemoryStream
    {
        private readonly TaskCompletionSource _firstWriteStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _secondWriteStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _releaseFirstWrite = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _writeCount;

        public Task FirstWriteStarted => _firstWriteStarted.Task;

        public Task SecondWriteStarted => _secondWriteStarted.Task;

        public void ReleaseFirstWrite()
        {
            _releaseFirstWrite.TrySetResult();
        }

        public override async ValueTask WriteAsync(
            ReadOnlyMemory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            var writeCount = Interlocked.Increment(ref _writeCount);
            if (writeCount == 1)
            {
                _firstWriteStarted.TrySetResult();
                await _releaseFirstWrite.Task.WaitAsync(cancellationToken);
            }
            else
            {
                _secondWriteStarted.TrySetResult();
            }

            await base.WriteAsync(buffer, cancellationToken);
        }
    }

    private sealed class CancellationBlockingStream : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
        }
    }
}
