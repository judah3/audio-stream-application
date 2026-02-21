using System.Diagnostics;
using System.IO;
using System.Text;

namespace AudioStreamingApp.Services.Logging;

public sealed class FileLogger : IAppLogger
{
    private readonly string _logPath;
    private readonly object _sync = new();

    public FileLogger(string baseDirectory)
    {
        var logDir = Path.Combine(baseDirectory, "logs");
        Directory.CreateDirectory(logDir);
        _logPath = Path.Combine(logDir, "app.log");
    }

    public void Info(string message) => Write("INFO", message);

    public void Warn(string message) => Write("WARN", message);

    public void Error(string message) => Write("ERROR", message);

    public void Error(Exception exception, string message)
    {
        Write("ERROR", $"{message}{Environment.NewLine}{exception}");
    }

    private void Write(string level, string message)
    {
        var line = $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz}] [{level}] {message}";

        lock (_sync)
        {
            File.AppendAllText(_logPath, line + Environment.NewLine, Encoding.UTF8);
        }

        Debug.WriteLine(line);
    }
}
