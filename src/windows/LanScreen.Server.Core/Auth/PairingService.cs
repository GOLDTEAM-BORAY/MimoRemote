using System.Security.Cryptography;
using System.Text;

namespace LanScreen.Server.Core.Auth;

public sealed class PairingService
{
    private const int MaximumFailures = 5;
    private static readonly TimeSpan BlockDuration = TimeSpan.FromSeconds(60);

    private readonly object _gate = new();
    private readonly string _pairCode;
    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<string, AttemptState> _attempts = new(StringComparer.Ordinal);
    private readonly HashSet<string> _validTokens = new(StringComparer.Ordinal);

    public PairingService(string pairCode, TimeProvider timeProvider)
    {
        if (!IsSixAsciiDigits(pairCode))
        {
            throw new ArgumentException("Pair code must contain exactly six digits.", nameof(pairCode));
        }

        _pairCode = pairCode;
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public PairingResult Pair(string sourceAddress, string submittedCode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceAddress);
        submittedCode ??= string.Empty;

        lock (_gate)
        {
            var now = _timeProvider.GetUtcNow();
            var state = GetAttemptState(sourceAddress);
            if (state.BlockedUntil is { } blockedUntil && blockedUntil > now)
            {
                return new PairingResult(PairingStatus.RateLimited, RetryAfter: blockedUntil);
            }

            if (state.BlockedUntil is not null)
            {
                state.Clear();
            }

            if (!CodesMatch(_pairCode, submittedCode))
            {
                state.FailureCount++;
                if (state.FailureCount >= MaximumFailures)
                {
                    state.BlockedUntil = now + BlockDuration;
                }

                return new PairingResult(PairingStatus.InvalidCode);
            }

            state.Clear();
            var token = CreateToken();
            _validTokens.Add(token);
            return new PairingResult(PairingStatus.Success, token);
        }
    }

    public bool ValidateToken(string? token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        lock (_gate)
        {
            return _validTokens.Contains(token);
        }
    }

    private AttemptState GetAttemptState(string sourceAddress)
    {
        if (!_attempts.TryGetValue(sourceAddress, out var state))
        {
            state = new AttemptState();
            _attempts.Add(sourceAddress, state);
        }

        return state;
    }

    private static bool IsSixAsciiDigits(string? value) =>
        value is { Length: 6 } && value.All(character => character is >= '0' and <= '9');

    private static bool CodesMatch(string expected, string actual)
    {
        if (!IsSixAsciiDigits(actual))
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(expected),
            Encoding.ASCII.GetBytes(actual));
    }

    private static string CreateToken()
    {
        return Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    private sealed class AttemptState
    {
        public int FailureCount { get; set; }

        public DateTimeOffset? BlockedUntil { get; set; }

        public void Clear()
        {
            FailureCount = 0;
            BlockedUntil = null;
        }
    }
}
