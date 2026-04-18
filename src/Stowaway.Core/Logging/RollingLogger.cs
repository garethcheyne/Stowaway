using System.Collections.Concurrent;

namespace Stowaway.Core.Logging;

public enum LogLevel { Debug, Info, Warn, Error }

public sealed record LogEntry(DateTime Timestamp, LogLevel Level, string Category, string Message);

/// <summary>
/// Thread-safe, rotating file logger. Also exposes a recent-entries buffer
/// and an event for the UI to hook.
/// </summary>
public sealed class RollingLogger
{
    private readonly string _dir;
    private readonly long _maxBytes;
    private readonly int _maxFiles;
    private readonly object _gate = new();
    private readonly ConcurrentQueue<LogEntry> _recent = new();
    private const int RecentCap = 500;

    public event Action<LogEntry>? Written;

    public RollingLogger(string directory, int maxSizeMB, int maxFiles)
    {
        _dir = directory;
        _maxBytes = (long)maxSizeMB * 1024 * 1024;
        _maxFiles = Math.Max(1, maxFiles);
        Directory.CreateDirectory(_dir);
    }

    public IReadOnlyCollection<LogEntry> RecentSnapshot() => _recent.ToArray();

    public void Log(LogLevel level, string category, string message)
    {
        var entry = new LogEntry(DateTime.Now, level, category, message);
        _recent.Enqueue(entry);
        while (_recent.Count > RecentCap && _recent.TryDequeue(out _)) { }

        var line = $"[{entry.Timestamp:yyyy-MM-dd HH:mm:ss}] [{level,-5}] [{category}] {message}";
        var file = Path.Combine(_dir, $"stowaway_{DateTime.Now:yyyyMMdd}.log");
        lock (_gate)
        {
            try
            {
                if (File.Exists(file) && new FileInfo(file).Length > _maxBytes)
                {
                    Rotate(file);
                }
                File.AppendAllText(file, line + Environment.NewLine);
            }
            catch
            {
                // Never let logging crash the service.
            }
        }

        Written?.Invoke(entry);
    }

    public void Debug(string category, string msg) => Log(LogLevel.Debug, category, msg);
    public void Info(string category, string msg)  => Log(LogLevel.Info, category, msg);
    public void Warn(string category, string msg)  => Log(LogLevel.Warn, category, msg);
    public void Error(string category, string msg) => Log(LogLevel.Error, category, msg);

    private void Rotate(string currentFile)
    {
        // currentFile -> currentFile.1, .1 -> .2, etc. Oldest beyond _maxFiles is dropped.
        for (int i = _maxFiles - 1; i >= 1; i--)
        {
            var src = currentFile + "." + i;
            var dst = currentFile + "." + (i + 1);
            if (File.Exists(src))
            {
                if (File.Exists(dst)) File.Delete(dst);
                File.Move(src, dst);
            }
        }
        var firstRoll = currentFile + ".1";
        if (File.Exists(firstRoll)) File.Delete(firstRoll);
        File.Move(currentFile, firstRoll);
    }
}
