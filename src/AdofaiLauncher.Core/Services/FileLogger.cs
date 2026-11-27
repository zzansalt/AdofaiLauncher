using AdofaiLauncher.Core.Storage;

namespace AdofaiLauncher.Core.Services;

public sealed class FileLogger
{
    private readonly LauncherPaths _paths;
    private readonly Lock _lock = new();

    public FileLogger(LauncherPaths paths)
    {
        _paths = paths;
        _paths.EnsureBaseDirectories();
    }

    public event Action<string>? LogWritten;

    public string CurrentLogFilePath =>
        Path.Combine(_paths.LogsDirectory, $"launcher-{DateTime.Now:yyyyMMdd}.log");

    public void Info(string category, string message) => Write("INFO", category, message);
    public void Warn(string category, string message) => Write("WARN", category, message);
    public void Error(string category, string message, Exception? ex = null)
    {
        var full = ex is null ? message : $"{message} | {ex.GetType().Name}: {ex.Message}";
        Write("ERROR", category, full);
    }

    private void Write(string level, string category, string message)
    {
        var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [{level}] [{category}] {message}";
        lock (_lock)
        {
            Directory.CreateDirectory(_paths.LogsDirectory);
            File.AppendAllText(CurrentLogFilePath, line + Environment.NewLine);
        }

        LogWritten?.Invoke(line);
    }

    public IReadOnlyList<string> ReadRecentLines(int maxLines = 200)
    {
        lock (_lock)
        {
            if (!File.Exists(CurrentLogFilePath))
                return [];

            var lines = File.ReadAllLines(CurrentLogFilePath);
            return lines.Length <= maxLines ? lines : lines[^maxLines..];
        }
    }
}
