using System.IO;
using System.Text;

namespace LanScreen.Server;

public static class DiagnosticLog
{
    private static readonly object Gate = new();

    public static void Write(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        try
        {
            var logDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LanScreen",
                "logs");
            Directory.CreateDirectory(logDirectory);
            var logPath = Path.Combine(logDirectory, "LanScreen.log");
            var entry = string.Join(
                Environment.NewLine,
                $"[{DateTimeOffset.Now:O}] {exception.GetType().FullName}: {exception.Message}",
                exception.StackTrace ?? string.Empty,
                string.Empty);
            lock (Gate)
            {
                File.AppendAllText(logPath, entry, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }
        }
        catch
        {
            // Logging must never terminate the screen-casting process.
        }
    }
}
