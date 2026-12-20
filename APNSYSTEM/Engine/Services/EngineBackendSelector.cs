using APNSYSTEM.Engine.Models;
using APNSYSTEM.Services;

namespace APNSYSTEM.Engine.Services;

/// <summary>
/// Selects the legitimate, Windows-supported multiseat engine backend for any Win 10/11/Server PC.
/// Never recommends OS DLL patching, Secure Boot bypass, or licensing circumvention.
/// </summary>
public sealed class EngineBackendSelector
{
    private const int MinSupportedBuild = 19044; // Windows 10 21H2

    private readonly CapacityCalculator _capacityCalculator = new();

    public EngineReadinessVerdict Evaluate(OsCapabilityReport cap, bool consentSatisfied, int extraUsbAdapters = 0)
    {
        var reasons = new List<string>();
        var warnings = new List<string>();
        var nextActions = new List<string>();

        int monitorCount = Math.Max(cap.ActiveDisplayPaths.Count, 1);
        var capacity = _capacityCalculator.Calculate(cap.TotalRamGb, cap.LogicalThreads, monitorCount, extraUsbAdapters);

        if (cap.BuildNumber < MinSupportedBuild)
        {
            reasons.Add($"OS build {cap.BuildNumber} is older than supported minimum Windows 10 21H2 ({MinSupportedBuild}).");
            nextActions.Add("Update PC to Windows 10 22H2 or Windows 11 23H2/24H2/26H2.");
            return new EngineReadinessVerdict(
                EngineBackendKind.Blocked,
                CanProceed: false,
                ConsentSatisfied: consentSatisfied,
                ElevationRequiredForApply: true,
                EstimatedSafeSeats: 0,
                Summary: "Blocked: Unsupported Windows build.",
                Reasons: reasons,
                Warnings: warnings,
                NextActions: nextActions);
        }

        bool isServer = string.Equals(cap.InstallationType, "Server", StringComparison.OrdinalIgnoreCase);
        bool isHome = cap.EditionId.Contains("Core", StringComparison.OrdinalIgnoreCase)
                   || cap.Caption.Contains("Home", StringComparison.OrdinalIgnoreCase);

        if (!consentSatisfied)
        {
            warnings.Add("Explicit user consent (Permission Manifest v1.0) has NOT been granted yet. Engine remains in read-only scan mode.");
            nextActions.Add("Review Permission Manifest and grant explicit consent before enabling any Engine backend.");
        }

        if (!cap.IsElevatedAdmin)
        {
            warnings.Add("Current process is running as standard user (asInvoker). UAC elevation will be requested only for Engine service install / Apply.");
        }

        bool asterRunning = cap.Services.Any(s =>
            (s.Name.Equals("MUTENX_SERVICE", StringComparison.OrdinalIgnoreCase) ||
             s.Name.Equals("MUTESV_SERVICE", StringComparison.OrdinalIgnoreCase)) &&
            s.Status.Equals("Running", StringComparison.OrdinalIgnoreCase));
        if (asterRunning)
        {
            warnings.Add("CRITICAL CONFLICT: ASTER kernel driver (MUTENX_SERVICE / mutenx.sys) is RUNNING! It hijacks physical USB keyboards/mice and renames them to #MUTENX_DEVICE#0000, breaking Raw Input Identify and VMware USB passthrough. Click 'Disable the ASTER services' in ASTER and reboot PC.");
            nextActions.Insert(0, "Open ASTER -> General settings -> 'Disable the ASTER services' -> Restart PC so real USB HID keyboards/mice appear.");
        }

        if (isServer)
        {
            reasons.Add($"Windows Server detected ({cap.Caption}, build {cap.BuildNumber}.{cap.UpdateBuildRevision}).");
            reasons.Add("Supports official Remote Desktop Session Host (RDSH) with RDS CALs and WTS session APIs.");
            var termSvc = cap.Services.FirstOrDefault(s => s.Name.Equals("TermService", StringComparison.OrdinalIgnoreCase));
            if (termSvc?.Status != "Running")
                warnings.Add($"TermService is currently {termSvc?.Status ?? "Unknown"}.");
            nextActions.Add("Verify RDSH role and valid RDS CAL licensing before multi-user launch.");

            return new EngineReadinessVerdict(
                EngineBackendKind.ServerRdsMultiSession,
                CanProceed: consentSatisfied,
                ConsentSatisfied: consentSatisfied,
                ElevationRequiredForApply: true,
                EstimatedSafeSeats: capacity.SafeSeats,
                Summary: $"Backend: ServerRdsMultiSession (est. {capacity.SafeSeats} seats)",
                Reasons: reasons,
                Warnings: warnings,
                NextActions: nextActions);
        }

        if (!isHome && cap.VirtualizationFirmwareEnabled && cap.TotalRamGb >= 12.0)
        {
            int vmSeats = Math.Min(capacity.SafeSeats, Math.Max(1, (int)Math.Floor((cap.TotalRamGb - 4.0) / 4.0)));
            reasons.Add($"Client Pro/Edu/Ent OS detected ({cap.Caption}, build {cap.BuildNumber}.{cap.UpdateBuildRevision}).");
            reasons.Add($"Hardware virtualization active (HypervisorPresent={cap.HypervisorPresent}, FirmwareVirt={cap.VirtualizationFirmwareEnabled}) with {cap.TotalRamGb:0.##} GB RAM.");
            reasons.Add("Hyper-V VM Seats provides legally compliant, fully isolated desktops per student without patching termsrv.dll or disabling Secure Boot.");

            var vmms = cap.Services.FirstOrDefault(s => s.Name.Equals("vmms", StringComparison.OrdinalIgnoreCase));
            if (vmms is null || !vmms.Exists)
            {
                warnings.Add("Hyper-V Management Service (vmms) is not installed yet.");
                nextActions.Add("Enable Windows Feature 'Microsoft-Hyper-V-All' (requires admin + reboot) to run VM seats.");
            }
            else if (vmms.Status != "Running")
            {
                warnings.Add($"Hyper-V Management Service (vmms) is {vmms.Status}.");
            }

            if (cap.ActiveDisplayPaths.Count < 2)
            {
                warnings.Add($"Only {cap.ActiveDisplayPaths.Count} active monitor detected. Connect additional monitors or USB display adapters for multi-seat display output.");
            }

            if (cap.RawKeyboardCount < 2 || cap.RawMouseCount < 2)
            {
                warnings.Add($"Detected {cap.RawKeyboardCount} keyboard(s) and {cap.RawMouseCount} mouse/mice via Raw Input. Connect one pair per seat for physical isolation.");
            }

            warnings.Add("Standard Windows 10/11 client EULA enforces 1 concurrent interactive user on the host OS; each Windows guest VM requires its own valid license (or Linux guest VMs for zero-cost coding seats).");

            return new EngineReadinessVerdict(
                EngineBackendKind.HyperVVmSeats,
                CanProceed: consentSatisfied,
                ConsentSatisfied: consentSatisfied,
                ElevationRequiredForApply: true,
                EstimatedSafeSeats: Math.Max(vmSeats, 1),
                Summary: $"Backend: HyperVVmSeats (est. {vmSeats} isolated VM seats; RAM/HW allows {capacity.RamSeats} light seats)",
                Reasons: reasons,
                Warnings: warnings,
                NextActions: nextActions);
        }

        // Home edition or low RAM / no virtualization
        reasons.Add($"Detected {cap.Caption} ({cap.EditionId}, {cap.TotalRamGb:0.##} GB RAM, FirmwareVirt={cap.VirtualizationFirmwareEnabled}).");
        if (isHome)
            reasons.Add("Windows Home edition does not include Hyper-V or RDP hosting.");
        if (cap.TotalRamGb < 12.0)
            reasons.Add("RAM is below 12 GB recommended for multi-VM seats.");
        reasons.Add("Sanctioned fallback is ManagedKioskAppSeats (single licensed host OS with Raw Input routing for cooperative seat apps).");
        warnings.Add("Single-OS multi-user Windows login is NOT natively supported on Windows Home/low-RAM PCs without a licensed Windows Server RDSH host or EV-signed kernel driver.");
        nextActions.Add("Upgrade to Windows Pro + enable VT-x/SVM + add RAM (>=16 GB) to unlock HyperVVmSeats.");

        return new EngineReadinessVerdict(
            EngineBackendKind.ManagedKioskAppSeats,
            CanProceed: consentSatisfied,
            ConsentSatisfied: consentSatisfied,
            ElevationRequiredForApply: true,
            EstimatedSafeSeats: capacity.SafeSeats,
            Summary: $"Backend: ManagedKioskAppSeats (fallback; est. {capacity.SafeSeats} cooperative seats)",
            Reasons: reasons,
            Warnings: warnings,
            NextActions: nextActions);
    }
}
