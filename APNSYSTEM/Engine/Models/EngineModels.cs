namespace APNSYSTEM.Engine.Models;

public enum EngineBackendKind
{
    Blocked,
    ServerRdsMultiSession,
    HyperVVmSeats,
    ManagedKioskAppSeats
}

public sealed record PermissionItem(
    string Id,
    string Scope,
    string Reason,
    string Phase,
    bool Reversible);

public sealed class ConsentRecord
{
    public string ManifestVersion { get; set; } = string.Empty;
    public string ManifestSha256 { get; set; } = string.Empty;
    public bool Granted { get; set; }
    public string GrantedByUser { get; set; } = string.Empty;
    public DateTimeOffset Timestamp { get; set; }
    public List<string> ApprovedScopes { get; set; } = [];
}

public sealed record ServiceStateReport(
    string Name,
    bool Exists,
    string Status,
    string StartType,
    string? Error);

public sealed record SessionSnapshot(
    int SessionId,
    string StationName,
    string State,
    string UserName,
    string DomainName);

public sealed record DisplayPathInfo(
    uint AdapterLowPart,
    int AdapterHighPart,
    uint SourceId,
    uint TargetId,
    string FriendlyName,
    string SourceGdiName,
    string OutputTechnology,
    ushort EdidManufactureId,
    ushort EdidProductCodeId,
    uint RefreshNumerator,
    uint RefreshDenominator);

public sealed record BinaryFingerprint(
    string Name,
    string FullPath,
    bool Exists,
    string? FileVersion,
    long SizeBytes);

public sealed record TerminalServerPolicySnapshot(
    int? DenyTsConnections,
    int? SingleSessionPerUser,
    int? TsAppCompat,
    bool ChildSessionsEnabled);

public sealed record OsCapabilityReport(
    DateTimeOffset ScannedAt,
    string Caption,
    string Version,
    int BuildNumber,
    int UpdateBuildRevision,
    string DisplayVersion,
    string EditionId,
    string InstallationType,
    bool Is64BitOs,
    bool IsElevatedAdmin,
    bool HypervisorPresent,
    bool VirtualizationFirmwareEnabled,
    string CpuName,
    int PhysicalCores,
    int LogicalThreads,
    double TotalRamGb,
    IReadOnlyList<string> GpuNames,
    int RawKeyboardCount,
    int RawMouseCount,
    IReadOnlyList<DisplayPathInfo> ActiveDisplayPaths,
    IReadOnlyList<SessionSnapshot> Sessions,
    IReadOnlyList<ServiceStateReport> Services,
    TerminalServerPolicySnapshot TerminalServer,
    IReadOnlyList<BinaryFingerprint> SystemBinaries);

public sealed record EngineReadinessVerdict(
    EngineBackendKind RecommendedBackend,
    bool CanProceed,
    bool ConsentSatisfied,
    bool ElevationRequiredForApply,
    int EstimatedSafeSeats,
    string Summary,
    IReadOnlyList<string> Reasons,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> NextActions);

public sealed record EngineDiagnosticBundle(
    DateTimeOffset GeneratedAt,
    string EngineVersion,
    string ManifestVersion,
    OsCapabilityReport Capability,
    ConsentRecord? Consent,
    EngineReadinessVerdict Verdict);
