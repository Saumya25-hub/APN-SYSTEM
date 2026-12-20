using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using APNSYSTEM.Engine.Models;

namespace APNSYSTEM.Engine.Services;

/// <summary>
/// Enforces explicit user consent BEFORE any privileged or persistent engine action runs.
/// Running as Administrator alone does NOT bypass this gate.
/// </summary>
public sealed class PermissionConsentService
{
    public const string CurrentManifestVersion = "1.0.0";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public string StorageDirectory { get; }
    public string ConsentFilePath { get; }
    public string AuditLogPath { get; }

    public IReadOnlyList<PermissionItem> Manifest { get; } =
    [
        new("read.os_specs", "Read Windows OS & Hardware Specs", "Check Win10/11 build, edition, CPU, RAM, GPU, and virtualization support.", "E0", true),
        new("read.devices", "Enumerate Displays, Keyboards & Mice", "Inspect monitor topology (CCD) and USB Raw Input device paths for seat assignment.", "E0", true),
        new("read.sessions", "Inspect Windows Sessions & Services", "Read active session list (WTS) and SCM states (TermService, Hyper-V, etc.).", "E0", true),
        new("write.appdata", "Store Local Config & Audit Logs", "Write config.json, consent.json, engine-scan.json, and audit log under %ProgramData%\\APNSYSTEM.", "E0", true),
        new("service.control", "Install/Control Engine Service (UAC required)", "Manage APNSYSTEM.Service in Session 0 over a DACL-restricted Named Pipe.", "E1", true),
        new("display.topology", "Validate & Apply Monitor Layouts (UAC required)", "Use CCD SetDisplayConfig with SDC_VALIDATE and 15s auto-revert safety.", "E3", true),
        new("seat.isolation", "Manage Seat Isolation & Policies (UAC required)", "Configure Hyper-V VM seats or student folder ACLs and Windows policies.", "E4-E5", true)
    ];

    public PermissionConsentService(string? customDirectory = null)
    {
        StorageDirectory = customDirectory ?? ResolveStorageDirectory();
        ConsentFilePath = Path.Combine(StorageDirectory, "consent.json");
        AuditLogPath = Path.Combine(StorageDirectory, "engine-audit.log");
    }

    public string ComputeManifestHash()
    {
        string canonical = string.Join("\n", Manifest.Select(m => $"{m.Id}|{m.Phase}|{m.Reversible}|{m.Scope}|{m.Reason}"));
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{CurrentManifestVersion}\n{canonical}"));
        return Convert.ToHexString(hash);
    }

    public ConsentRecord? LoadConsent()
    {
        if (!File.Exists(ConsentFilePath))
        {
            return null;
        }

        try
        {
            string json = File.ReadAllText(ConsentFilePath);
            return JsonSerializer.Deserialize<ConsentRecord>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    public bool IsConsentValid(ConsentRecord? record = null)
    {
        record ??= LoadConsent();
        if (record is null || !record.Granted)
        {
            return false;
        }

        return string.Equals(record.ManifestVersion, CurrentManifestVersion, StringComparison.Ordinal)
            && string.Equals(record.ManifestSha256, ComputeManifestHash(), StringComparison.OrdinalIgnoreCase);
    }

    public ConsentRecord GrantConsent(IEnumerable<string>? approvedScopes = null)
    {
        var scopes = (approvedScopes ?? Manifest.Select(m => m.Id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var record = new ConsentRecord
        {
            ManifestVersion = CurrentManifestVersion,
            ManifestSha256 = ComputeManifestHash(),
            Granted = true,
            GrantedByUser = $"{Environment.UserDomainName}\\{Environment.UserName}",
            Timestamp = DateTimeOffset.Now,
            ApprovedScopes = scopes
        };

        Directory.CreateDirectory(StorageDirectory);
        string tempPath = ConsentFilePath + ".tmp";
        File.WriteAllText(tempPath, JsonSerializer.Serialize(record, JsonOptions));
        File.Move(tempPath, ConsentFilePath, overwrite: true);

        AppendAudit($"CONSENT_GRANTED user={record.GrantedByUser} manifest={record.ManifestVersion} scopes={scopes.Count}");
        return record;
    }

    public void RevokeConsent()
    {
        var record = new ConsentRecord
        {
            ManifestVersion = CurrentManifestVersion,
            ManifestSha256 = ComputeManifestHash(),
            Granted = false,
            GrantedByUser = $"{Environment.UserDomainName}\\{Environment.UserName}",
            Timestamp = DateTimeOffset.Now,
            ApprovedScopes = []
        };

        Directory.CreateDirectory(StorageDirectory);
        File.WriteAllText(ConsentFilePath, JsonSerializer.Serialize(record, JsonOptions));
        AppendAudit($"CONSENT_REVOKED user={record.GrantedByUser} manifest={record.ManifestVersion}");
    }

    public void AppendAudit(string message)
    {
        try
        {
            Directory.CreateDirectory(StorageDirectory);
            string line = $"{DateTimeOffset.Now:O} | {message}{Environment.NewLine}";
            File.AppendAllText(AuditLogPath, line, Encoding.UTF8);
        }
        catch
        {
            // Never crash diagnostic flow due to read-only log target
        }
    }

    private static string ResolveStorageDirectory()
    {
        string programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        string candidate = Path.Combine(programData, "APNSYSTEM");

        try
        {
            Directory.CreateDirectory(candidate);
            string probe = Path.Combine(candidate, ".probe");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return candidate;
        }
        catch
        {
            string fallback = Path.Combine(AppContext.BaseDirectory, "engine-data");
            Directory.CreateDirectory(fallback);
            return fallback;
        }
    }
}
