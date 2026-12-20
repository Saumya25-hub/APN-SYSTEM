using System.IO;
using System.Text;

namespace APNSYSTEM.Engine.VMware;

/// <summary>
/// Production-grade VMware .vmx configuration parser and atomic editor.
/// Preserves comments/formatting, escapes values accurately, checks .lck locks
/// before writing, and uses atomic temp -> .bak -> replace writes.
/// </summary>
public sealed class VmxDocument
{
    private sealed record VmxLine(string Raw, string? Key, string? Value);

    private readonly List<VmxLine> _lines = [];
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public string FilePath { get; }

    private VmxDocument(string filePath)
    {
        FilePath = filePath;
    }

    public static bool IsVmLocked(string vmxPath)
    {
        string lockDir = vmxPath + ".lck";
        return Directory.Exists(lockDir) || File.Exists(lockDir);
    }

    public static VmxDocument Load(string vmxPath)
    {
        if (!File.Exists(vmxPath))
        {
            throw new FileNotFoundException($"VMX file not found: {vmxPath}", vmxPath);
        }

        var doc = new VmxDocument(vmxPath);
        foreach (string raw in File.ReadAllLines(vmxPath, Encoding.UTF8))
        {
            doc._lines.Add(ParseLine(raw));
        }
        return doc;
    }

    public string? Get(string key)
    {
        for (int i = _lines.Count - 1; i >= 0; i--)
        {
            if (string.Equals(_lines[i].Key, key, StringComparison.OrdinalIgnoreCase))
            {
                return _lines[i].Value;
            }
        }
        return null;
    }

    public IReadOnlyDictionary<string, string> GetAll()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (VmxLine line in _lines)
        {
            if (line.Key is not null && line.Value is not null)
            {
                map[line.Key] = line.Value;
            }
        }
        return map;
    }

    public void Set(string key, string value)
    {
        string formatted = $"{key} = \"{EscapeValue(value)}\"";
        for (int i = 0; i < _lines.Count; i++)
        {
            if (string.Equals(_lines[i].Key, key, StringComparison.OrdinalIgnoreCase))
            {
                _lines[i] = new VmxLine(formatted, key, value);
                return;
            }
        }

        _lines.Add(new VmxLine(formatted, key, value));
    }

    public void Remove(string key)
    {
        _lines.RemoveAll(l => string.Equals(l.Key, key, StringComparison.OrdinalIgnoreCase));
    }

    public int RemoveByPrefix(string keyPrefix)
    {
        return _lines.RemoveAll(l => l.Key is not null && l.Key.StartsWith(keyPrefix, StringComparison.OrdinalIgnoreCase));
    }

    public void SaveAtomic(bool createBackup = true)
    {
        if (IsVmLocked(FilePath))
        {
            throw new IOException($"Cannot modify '{Path.GetFileName(FilePath)}' while VM appears locked/running ({FilePath}.lck exists). Power off the VM first.");
        }

        string tempPath = FilePath + ".tmp";
        string backupPath = FilePath + ".bak";

        string content = string.Join(Environment.NewLine, _lines.Select(l => l.Raw)) + Environment.NewLine;
        File.WriteAllText(tempPath, content, Utf8NoBom);

        if (createBackup && File.Exists(FilePath))
        {
            File.Copy(FilePath, backupPath, overwrite: true);
        }

        File.Move(tempPath, FilePath, overwrite: true);
    }

    private static VmxLine ParseLine(string raw)
    {
        string trimmed = raw.Trim();
        if (trimmed.Length == 0 || trimmed.StartsWith('#'))
        {
            return new VmxLine(raw, null, null);
        }

        int eq = raw.IndexOf('=');
        if (eq <= 0)
        {
            return new VmxLine(raw, null, null);
        }

        string key = raw[..eq].Trim();
        string rawValue = raw[(eq + 1)..].Trim();
        if (rawValue.Length >= 2 && rawValue[0] == '"' && rawValue[^1] == '"')
        {
            rawValue = rawValue[1..^1];
        }

        return new VmxLine(raw, key, UnescapeValue(rawValue));
    }

    private static string EscapeValue(string value)
        => value.Replace("\\", "\\\\").Replace("\"", "\\\"");

    private static string UnescapeValue(string value)
        => value.Replace("\\\"", "\"").Replace("\\\\", "\\");
}
