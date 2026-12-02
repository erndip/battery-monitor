namespace BatteryMonitor.Core;

public static class AppPaths
{
    /// <summary>%LOCALAPPDATA%\BatteryMonitor unless overridden with --data-dir (used for testing).</summary>
    public static string DataDir { get; private set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BatteryMonitor");

    public static string Database => Path.Combine(DataDir, "history.db");
    public static string Settings => Path.Combine(DataDir, "settings.json");
    public static string LogFile => Path.Combine(DataDir, "app.log");

    public static void UseDataDir(string dir)
    {
        DataDir = Path.GetFullPath(dir);
    }

    public static void EnsureCreated() => Directory.CreateDirectory(DataDir);
}

/// <summary>Tiny append-only log; rolls over to app.old.log at 1 MB.</summary>
public static class Log
{
    private const long MaxBytes = 1024 * 1024;
    private static readonly object Gate = new();

    public static void Info(string message) => Write("INFO", message);

    public static void Error(Exception ex, string message) => Write("ERROR", $"{message}: {ex}");

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                var path = AppPaths.LogFile;
                var file = new FileInfo(path);
                if (file.Exists && file.Length > MaxBytes)
                    File.Move(path, Path.ChangeExtension(path, ".old.log"), overwrite: true);
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {level} {message}{Environment.NewLine}");
            }
        }
        catch
        {
            // Logging must never take the app down.
        }
    }
}
