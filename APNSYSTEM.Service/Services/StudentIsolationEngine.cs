using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using APNSYSTEM.Engine.Ipc;

namespace APNSYSTEM.Service.Services;

/// <summary>
/// Phase E5 — Student Lock, NTFS ACL Isolation, Safe-Mode Boot Guard, and Emergency Restore.
/// Protects school PCs against accidental lockouts, folder wiping, and cross-student snooping.
/// </summary>
public sealed class StudentIsolationEngine
{
    public const int MaxUncleanBootsBeforeBypass = 2;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private sealed class BootStateFile
    {
        public bool SafeBypassMode { get; set; }
        public int ConsecutiveUncleanBoots { get; set; }
        public bool IsCurrentlyRunning { get; set; }
        public DateTimeOffset? LastCleanShutdownAt { get; set; }
        public DateTimeOffset? LastEmergencyRestoreAt { get; set; }
    }

    private readonly AuditLogger _auditLogger;
    private readonly string _bootStatePath;
    private readonly object _lock = new();
    private BootStateFile _state;

    public bool IsSafeBypassActive
    {
        get { lock (_lock) { return _state.SafeBypassMode; } }
    }

    public StudentIsolationEngine(AuditLogger auditLogger, string storageDirectory)
    {
        _auditLogger = auditLogger;
        _bootStatePath = Path.Combine(storageDirectory, "engine-boot-state.json");
        _state = LoadBootState();
    }

    public void RecordStartup()
    {
        lock (_lock)
        {
            if (_state.IsCurrentlyRunning)
            {
                _state.ConsecutiveUncleanBoots++;
                if (_state.ConsecutiveUncleanBoots >= MaxUncleanBootsBeforeBypass)
                {
                    _state.SafeBypassMode = true;
                    _auditLogger.Write("SECURITY", "SAFE_BYPASS_ACTIVATED", "SYSTEM", $"uncleanBoots={_state.ConsecutiveUncleanBoots}");
                }
                else
                {
                    _auditLogger.Write("WARN", "UNCLEAN_BOOT_DETECTED", "SYSTEM", $"uncleanBoots={_state.ConsecutiveUncleanBoots}");
                }
            }

            _state.IsCurrentlyRunning = true;
            SaveBootState();
        }
    }

    public void RecordCleanShutdown()
    {
        lock (_lock)
        {
            _state.IsCurrentlyRunning = false;
            _state.ConsecutiveUncleanBoots = 0;
            _state.LastCleanShutdownAt = DateTimeOffset.Now;
            SaveBootState();
        }
    }

    public SafetyStateResponse GetSafetyState()
    {
        lock (_lock)
        {
            return new SafetyStateResponse(
                _state.SafeBypassMode,
                _state.ConsecutiveUncleanBoots,
                MaxUncleanBootsBeforeBypass,
                _state.LastCleanShutdownAt,
                _state.LastEmergencyRestoreAt,
                _bootStatePath);
        }
    }

    public void ClearSafeBypass(string caller)
    {
        lock (_lock)
        {
            _state.SafeBypassMode = false;
            _state.ConsecutiveUncleanBoots = 0;
            SaveBootState();
            _auditLogger.Write("SECURITY", "SAFE_BYPASS_CLEARED", caller, "Admin cleared Safe Bypass mode.");
        }
    }

    public void MarkEmergencyRestore(string caller)
    {
        lock (_lock)
        {
            _state.SafeBypassMode = true;
            _state.ConsecutiveUncleanBoots = 0;
            _state.LastEmergencyRestoreAt = DateTimeOffset.Now;
            SaveBootState();
            _auditLogger.Write("SECURITY", "EMERGENCY_RESTORE_EXECUTED", caller, "System placed in Safe Bypass mode for clean single-user recovery.");
        }
    }

    /// <summary>
    /// Creates a student workspace folder and replaces inherited ACLs with least-privilege DACL:
    /// SYSTEM (FullControl), Administrators (FullControl), optional student user (Modify).
    /// Blocks protected OS directories and drive roots.
    /// </summary>
    public FolderActionResponse ProvisionStudentFolder(ProvisionStudentFolderRequest request, string caller)
    {
        var (safe, normalizedPath, error) = ValidateSafeFolderPath(request.FolderPath);
        if (!safe)
        {
            _auditLogger.Write("WARN", "FOLDER_PROVISION_BLOCKED", caller, $"path=\"{request.FolderPath}\" reason=\"{error}\"");
            return new FolderActionResponse(false, request.FolderPath, error);
        }

        try
        {
            DirectoryInfo dir = Directory.CreateDirectory(normalizedPath);
            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);

            var inheritFlags = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            var localSystem = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);

            security.AddAccessRule(new FileSystemAccessRule(localSystem, FileSystemRights.FullControl, inheritFlags, PropagationFlags.None, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(admins, FileSystemRights.FullControl, inheritFlags, PropagationFlags.None, AccessControlType.Allow));

            string studentNote = "Admin+SYSTEM only";
            if (!string.IsNullOrWhiteSpace(request.WindowsUsername))
            {
                try
                {
                    var account = new NTAccount(request.WindowsUsername);
                    var sid = (SecurityIdentifier)account.Translate(typeof(SecurityIdentifier));
                    security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.Modify, inheritFlags, PropagationFlags.None, AccessControlType.Allow));
                    studentNote = $"student={request.WindowsUsername} (Modify)";
                }
                catch (IdentityNotMappedException)
                {
                    studentNote = $"student '{request.WindowsUsername}' not created yet (ACL locked to Admin+SYSTEM)";
                }
            }

            dir.SetAccessControl(security);
            _auditLogger.Write("SECURITY", "STUDENT_FOLDER_PROVISIONED", caller, $"path=\"{normalizedPath}\" acl=\"{studentNote}\"");
            return new FolderActionResponse(true, normalizedPath, $"Folder isolated cleanly ({studentNote}).");
        }
        catch (Exception ex)
        {
            _auditLogger.Write("ERROR", "STUDENT_FOLDER_ERROR", caller, $"path=\"{normalizedPath}\" err={ex.Message}");
            return new FolderActionResponse(false, normalizedPath, $"Failed to apply NTFS ACL: {ex.Message}");
        }
    }

    /// <summary>
    /// Safely clears student folder contents and re-copies default template files.
    /// Preserves the folder's hardened NTFS ACL and refuses dangerous/system paths.
    /// </summary>
    public FolderActionResponse ResetStudentFolder(ResetStudentFolderRequest request, string caller)
    {
        var (studentOk, studentPath, studentErr) = ValidateSafeFolderPath(request.StudentFolderPath);
        if (!studentOk)
        {
            return new FolderActionResponse(false, request.StudentFolderPath, $"Student path rejected: {studentErr}");
        }

        var (tplOk, tplPath, tplErr) = ValidateSafeFolderPath(request.TemplateFolderPath);
        if (!tplOk)
        {
            return new FolderActionResponse(false, request.TemplateFolderPath, $"Template path rejected: {tplErr}");
        }

        if (string.Equals(studentPath, tplPath, StringComparison.OrdinalIgnoreCase))
        {
            return new FolderActionResponse(false, studentPath, "Student folder and template folder must be different.");
        }

        if (!Directory.Exists(tplPath))
        {
            return new FolderActionResponse(false, tplPath, $"Template folder does not exist: {tplPath}");
        }

        try
        {
            Directory.CreateDirectory(studentPath);

            // Clear contents ONLY (keeps root folder & its NTFS ACL intact)
            foreach (string file in Directory.GetFiles(studentPath))
            {
                File.SetAttributes(file, FileAttributes.Normal);
                File.Delete(file);
            }
            foreach (string sub in Directory.GetDirectories(studentPath))
            {
                Directory.Delete(sub, recursive: true);
            }

            CopyDirectoryRecursive(tplPath, studentPath);
            _auditLogger.Write("INFO", "STUDENT_FOLDER_RESET", caller, $"student=\"{studentPath}\" template=\"{tplPath}\"");
            return new FolderActionResponse(true, studentPath, "Student folder reset from template successfully (NTFS ACL preserved).");
        }
        catch (Exception ex)
        {
            _auditLogger.Write("ERROR", "STUDENT_FOLDER_RESET_ERROR", caller, ex.Message);
            return new FolderActionResponse(false, studentPath, $"Reset failed: {ex.Message}");
        }
    }

    private static (bool Safe, string Normalized, string Error) ValidateSafeFolderPath(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath) || !Path.IsPathRooted(rawPath))
        {
            return (false, string.Empty, "Path must be a rooted absolute path.");
        }

        string normalized;
        try
        {
            normalized = Path.GetFullPath(rawPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch
        {
            return (false, string.Empty, "Path format is invalid.");
        }

        string root = Path.GetPathRoot(normalized)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) ?? string.Empty;
        if (string.Equals(normalized, root, StringComparison.OrdinalIgnoreCase))
        {
            return (false, string.Empty, "Drive root is forbidden.");
        }

        string[] protectedPaths =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) ?? string.Empty
        ];

        foreach (string p in protectedPaths)
        {
            if (string.IsNullOrWhiteSpace(p)) continue;
            string cleanProtected = Path.GetFullPath(p).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(normalized, cleanProtected, StringComparison.OrdinalIgnoreCase) ||
                normalized.StartsWith(cleanProtected + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                return (false, string.Empty, $"Protected OS path is forbidden: {cleanProtected}");
            }
        }

        return (true, normalized, string.Empty);
    }

    private static void CopyDirectoryRecursive(string sourceDir, string destinationDir)
    {
        Directory.CreateDirectory(destinationDir);
        foreach (string file in Directory.GetFiles(sourceDir))
        {
            string target = Path.Combine(destinationDir, Path.GetFileName(file));
            File.Copy(file, target, overwrite: true);
        }
        foreach (string sub in Directory.GetDirectories(sourceDir))
        {
            string targetSub = Path.Combine(destinationDir, Path.GetFileName(sub));
            CopyDirectoryRecursive(sub, targetSub);
        }
    }

    private BootStateFile LoadBootState()
    {
        if (!File.Exists(_bootStatePath))
        {
            return new BootStateFile();
        }

        try
        {
            string json = File.ReadAllText(_bootStatePath);
            return JsonSerializer.Deserialize<BootStateFile>(json) ?? new BootStateFile();
        }
        catch
        {
            return new BootStateFile();
        }
    }

    private void SaveBootState()
    {
        try
        {
            string? dir = Path.GetDirectoryName(_bootStatePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string temp = _bootStatePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_state, JsonOptions));
            File.Move(temp, _bootStatePath, overwrite: true);
        }
        catch
        {
            // Never crash on state persistence error
        }
    }
}
