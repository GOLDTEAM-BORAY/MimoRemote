namespace LanScreen.Server.Core.Viewer;

public enum RemoteStreamFailure
{
    AuthenticationRejected,
    ViewerBusy,
    ConnectionFailed,
    ProtocolMismatch,
    InvalidMetadata,
    InvalidPacket,
    UnexpectedClose,
}

public sealed class RemoteStreamException : Exception
{
    public RemoteStreamException(
        RemoteStreamFailure failure,
        string message,
        Exception? innerException = null)
        : base(message, innerException)
    {
        Failure = failure;
    }

    public RemoteStreamFailure Failure { get; }
}
