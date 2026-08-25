namespace LanScreen.Server.Core.Auth;

public enum PairingStatus
{
    Success,
    InvalidCode,
    RateLimited,
}

public sealed record PairingResult(
    PairingStatus Status,
    string? Token = null,
    DateTimeOffset? RetryAfter = null);
