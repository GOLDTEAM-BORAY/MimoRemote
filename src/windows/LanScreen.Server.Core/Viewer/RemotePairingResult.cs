namespace LanScreen.Server.Core.Viewer;

public enum RemotePairingStatus
{
    Success,
    InvalidCode,
    RateLimited,
    ConnectionFailed,
    InvalidResponse,
}

public sealed record RemotePairingResult(
    RemotePairingStatus Status,
    string? Token = null,
    DateTimeOffset? RetryAfter = null,
    string? Diagnostic = null);
