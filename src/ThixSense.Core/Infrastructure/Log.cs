using System.Text;

namespace ThixSense.Core.Infrastructure;

/// <summary>
/// A small daily log file in the data folder. Never write passwords or tokens into it: the log is
/// what a user sends along with a problem.
/// </summary>
public static class Log
{
    private static readonly object Gate = new();

    /// <summary>How long a daily log file is kept (the files are pruned when a day's first line is written).</summary>
    private static readonly TimeSpan KeepFor = TimeSpan.FromDays(14);

    private static string? _currentFile;

    public static void Info(string message) => Write("INFO ", message);

    public static void Warning(string message) => Write("WARN ", message);

    public static void Error(string message, Exception? exception = null) =>
        Write("ERROR", exception is null ? message : $"{message}: {exception}");

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(AppPaths.LogDirectory);
                var path = Path.Combine(AppPaths.LogDirectory, $"thixsense-{DateTime.Now:yyyyMMdd}.log");
                if (path != _currentFile)
                {
                    _currentFile = path;
                    DeleteOldFiles();
                }

                File.AppendAllText(path, $"{DateTime.Now:HH:mm:ss.fff} {level} {message}{Environment.NewLine}", Encoding.UTF8);
            }
        }
        catch (IOException)
        {
            // logging must never break the application
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Deletes the daily files older than <see cref="KeepFor"/> (the logs of the app and of the sensor service never grow without end).</summary>
    private static void DeleteOldFiles()
    {
        foreach (var file in Directory.EnumerateFiles(AppPaths.LogDirectory, "thixsense-*.log"))
        {
            try
            {
                if (File.GetLastWriteTimeUtc(file) < DateTime.UtcNow - KeepFor)
                {
                    File.Delete(file);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // a file in use stays until the next day
            }
        }
    }
}
