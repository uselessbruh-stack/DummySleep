using System.IO;
using DeadMode.Configuration;

namespace DeadMode.Core;

/// <summary>
/// Simple file logger. Writes timestamped entries to a local log file.
/// Never logs keystrokes, passwords, user content, or screenshots.
/// Rotates the log file when it exceeds 1 MB.
/// </summary>
public static class Logger
{
    private static readonly object _lock = new();
    private static readonly string _logPath = AppSettings.LogFilePath;
    private const long MaxLogSizeBytes = 1_048_576; // 1 MB

    public static void Info(string message) => Write("INFO", message);
    public static void Error(string message) => Write("ERROR", message);
    public static void Error(string message, Exception ex) => Write("ERROR", $"{message}: {ex.Message}");

    private static void Write(string level, string message)
    {
        try
        {
            lock (_lock)
            {
                string dir = Path.GetDirectoryName(_logPath)!;
                Directory.CreateDirectory(dir);

                // Rotate if too large
                if (File.Exists(_logPath))
                {
                    var info = new FileInfo(_logPath);
                    if (info.Length > MaxLogSizeBytes)
                    {
                        string bakPath = _logPath + ".bak";
                        try { File.Delete(bakPath); } catch { }
                        try { File.Move(_logPath, bakPath); } catch { }
                    }
                }

                string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] {message}";
                File.AppendAllText(_logPath, line + Environment.NewLine);
            }
        }
        catch
        {
            // Logging should never crash the application
        }
    }
}
