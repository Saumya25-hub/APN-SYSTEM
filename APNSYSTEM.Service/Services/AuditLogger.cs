using System.IO;
using System.Text;

namespace APNSYSTEM.Service.Services;

/// <summary>
/// Thread-safe, append-only, size-rotating structured audit logger for APNSYSTEM.Service.
/// </summary>
public sealed class AuditLogger
{
    private const long MaxFileBytes = 5 * 1024 * 1024; // 5 MiB per file
    private const int MaxBackups = 3;

    private readonly object _gate = new();
    private readonly string _logPath;

    public string LogPath => _logPath;

    public AuditLogger(string logPath)
    {
        _logPath = logPath;
        string? dir = Path.GetDirectoryName(_logPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }
    }

    public void Write(string severity, string eventCode, string caller, string detail)
    {
        string sanitizedDetail = detail.Replace('\r', ' ').Replace('\n', ' ');
        string line = $"{DateTimeOffset.Now:O} | {severity,-8} | {eventCode,-24} | caller={caller} | {sanitizedDetail}{Environment.NewLine}";

        lock (_gate)
        {
            try
            {
                RotateIfNeeded();
                File.AppendAllText(_logPath, line, Encoding.UTF8);
            }
            catch
            {
                // Logging must never crash the service loop
            }
        }
    }

    public IReadOnlyList<string> ReadTail(int maxLines)
    {
        int clamped = Math.Clamp(maxLines, 1, 200);
        lock (_gate)
        {
            if (!File.Exists(_logPath))
            {
                return [];
            }

            try
            {
                string[] allLines = File.ReadAllLines(_logPath, Encoding.UTF8);
                if (allLines.Length <= clamped)
                {
                    return allLines;
                }

                return allLines[^clamped..];
            }
            catch
            {
                return [];
            }
        }
    }

    private void RotateIfNeeded()
    {
        if (!File.Exists(_logPath))
        {
            return;
        }

        var fi = new FileInfo(_logPath);
        if (fi.Length < MaxFileBytes)
        {
            return;
        }

        for (int i = MaxBackups - 1; i >= 1; i--)
        {
            string src = $"{_logPath}.{i}";
            string dst = $"{_logPath}.{i + 1}";
            if (File.Exists(src))
            {
                File.Move(src, dst, overwrite: true);
            }
        }

        File.Move(_logPath, $"{_logPath}.1", overwrite: true);
    }
}
