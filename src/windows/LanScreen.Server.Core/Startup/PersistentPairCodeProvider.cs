using System.Security.Cryptography;
using System.Text;

namespace LanScreen.Server.Core.Startup;

public sealed record PairCodeLoadResult(
    string PairCode,
    bool Persisted,
    bool Regenerated,
    string? Warning);

public sealed class PersistentPairCodeProvider
{
    private const string RegeneratedWarning =
        "The stored pairing code could not be used and was regenerated.";
    private const string PersistenceWarning =
        "The pairing code could not be saved and will be regenerated after restart.";

    private readonly string _filePath;
    private readonly ISecretProtector _protector;
    private readonly Func<string> _pairCodeFactory;

    public PersistentPairCodeProvider(
        string filePath,
        ISecretProtector protector,
        Func<string> pairCodeFactory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(protector);
        ArgumentNullException.ThrowIfNull(pairCodeFactory);

        _filePath = Path.GetFullPath(filePath);
        _protector = protector;
        _pairCodeFactory = pairCodeFactory;
    }

    public PairCodeLoadResult GetOrCreate()
    {
        var hadStoredData = File.Exists(_filePath);
        if (hadStoredData && TryLoad(out var storedPairCode))
        {
            return new PairCodeLoadResult(storedPairCode!, true, false, null);
        }

        var pairCode = _pairCodeFactory();
        if (!IsValidPairCode(pairCode))
        {
            throw new InvalidOperationException("The pair-code factory returned an invalid value.");
        }

        if (!TryPersist(pairCode))
        {
            return new PairCodeLoadResult(pairCode, false, true, PersistenceWarning);
        }

        return new PairCodeLoadResult(
            pairCode,
            true,
            true,
            hadStoredData ? RegeneratedWarning : null);
    }

    private bool TryLoad(out string? pairCode)
    {
        pairCode = null;

        try
        {
            var protectedData = File.ReadAllBytes(_filePath);
            var plaintext = _protector.Unprotect(protectedData);
            try
            {
                var candidate = Encoding.UTF8.GetString(plaintext);
                if (!IsValidPairCode(candidate))
                {
                    return false;
                }

                pairCode = candidate;
                return true;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plaintext);
            }
        }
        catch (Exception)
        {
            return false;
        }
    }

    private bool TryPersist(string pairCode)
    {
        var directoryPath = Path.GetDirectoryName(_filePath)!;
        var temporaryPath = Path.Combine(
            directoryPath,
            $"{Path.GetFileName(_filePath)}.{Guid.NewGuid():N}.tmp");
        byte[]? plaintext = null;

        try
        {
            Directory.CreateDirectory(directoryPath);
            plaintext = Encoding.UTF8.GetBytes(pairCode);
            var protectedData = _protector.Protect(plaintext);
            File.WriteAllBytes(temporaryPath, protectedData);
            File.Move(temporaryPath, _filePath, overwrite: true);
            return true;
        }
        catch (Exception)
        {
            TryDeleteTemporaryFile(temporaryPath);
            return false;
        }
        finally
        {
            if (plaintext is not null)
            {
                CryptographicOperations.ZeroMemory(plaintext);
            }
        }
    }

    private static bool IsValidPairCode(string? pairCode)
    {
        return pairCode is { Length: 6 }
            && pairCode.All(character => character is >= '0' and <= '9');
    }

    private static void TryDeleteTemporaryFile(string temporaryPath)
    {
        try
        {
            File.Delete(temporaryPath);
        }
        catch (Exception)
        {
            // The original persistence error is intentionally reduced to a fixed warning.
        }
    }
}
