using System.Globalization;
using System.Security.Cryptography;

namespace LanScreen.Server.Core.Ui;

public static class PairCodeGenerator
{
    public static string Create()
    {
        return RandomNumberGenerator.GetInt32(1_000_000).ToString("D6", CultureInfo.InvariantCulture);
    }
}
