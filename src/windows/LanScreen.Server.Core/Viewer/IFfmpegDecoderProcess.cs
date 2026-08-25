namespace LanScreen.Server.Core.Viewer;

public interface IFfmpegDecoderProcess : IAsyncDisposable
{
    Stream StandardInput { get; }

    Stream StandardOutput { get; }

    TextReader StandardError { get; }

    bool HasExited { get; }

    int ExitCode { get; }

    Task WaitForExitAsync(CancellationToken cancellationToken);

    void KillProcessTree();
}

public interface IFfmpegDecoderProcessFactory
{
    IFfmpegDecoderProcess Start(
        string executablePath,
        IReadOnlyList<string> arguments);
}
