namespace QuickShot.Core;

/// <summary>Minimal thread-safe daily file logger (%AppData%\QuickShot\logs).</summary>
public static class Log
{
    private static readonly object Gate = new();

    public static void Info(string message) => Write("INFO", message, null);
    public static void Warn(string message, Exception? ex = null) => Write("WARN", message, ex);
    public static void Error(string message, Exception? ex = null) => Write("ERROR", message, ex);

    private static void Write(string level, string message, Exception? ex)
    {
        try
        {
            var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}" +
                       (ex is null ? string.Empty : Environment.NewLine + ex) + Environment.NewLine;
            lock (Gate)
                File.AppendAllText(Path.Combine(AppPaths.LogDir, $"quickshot-{DateTime.Now:yyyyMMdd}.log"), line);
        }
        catch
        {
            // Logging must never crash the app.
        }
    }
}
