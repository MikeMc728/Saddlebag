using System.IO;
using Saddlebag.Core;

namespace Saddlebag.Services;

/// <summary>Plain text log in the data folder's logs\ (one file per month).</summary>
public static class Log
{
    private static readonly object Lock = new();

    public static void Info(string message) => Write("INFO", message);

    public static void Error(string message, Exception? ex = null) =>
        Write("ERROR", ex is null ? message : $"{message}: {ex}");

    private static void Write(string level, string message)
    {
        try
        {
            var path = Path.Combine(AppPaths.LogsDir, $"saddlebag-{DateTime.Now:yyyy-MM}.log");
            lock (Lock) File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {level} {message}{Environment.NewLine}");
        }
        catch (IOException)
        {
        }
    }
}
