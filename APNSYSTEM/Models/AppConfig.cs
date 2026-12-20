namespace APNSYSTEM.Models;

public sealed class AppConfig
{
    public int SchemaVersion { get; set; } = 1;
    public DateTimeOffset LastModified { get; set; } = DateTimeOffset.Now;
    public AppSettings Settings { get; set; } = new();
    public List<SeatConfig> Seats { get; set; } = [];
    public List<StudentProfile> Students { get; set; } = [];
}

public sealed class AppSettings
{
    public int ExtraUsbDisplayAdapters { get; set; } = 0;
    public bool AutoStartWithWindows { get; set; } = false;
    public bool AutoApplyOnBoot { get; set; } = false;
    public bool LogDiagnostics { get; set; } = true;
}

public sealed class SeatConfig
{
    public int SeatNumber { get; set; }
    public string Name { get; set; } = string.Empty;
    public bool IsEnabled { get; set; } = true;

    public string? MonitorDeviceName { get; set; }
    public string? MonitorResolution { get; set; }

    public string? KeyboardDeviceId { get; set; }
    public string? MouseDeviceId { get; set; }

    public string? AssignedStudentId { get; set; }

    // Phase V1-V4 — Optional VMware Workstation seat binding (backward-compatible)
    public string SeatMode { get; set; } = "Host"; // "Host" or "VMware"
    public string? VmwareVmxPath { get; set; }
    public string BaselineSnapshotName { get; set; } = "CleanBaseline";
    public bool UsbPassthroughEnabled { get; set; } = true;
    public bool VmAutoFullScreen { get; set; } = true;
    public bool HardenVmForStudent { get; set; } = true;
}

public sealed class StudentProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Username { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string HomeFolderPath { get; set; } = string.Empty;
    public string DefaultTemplatePath { get; set; } = string.Empty;

    // Restriction policy flags saved for Phase 4 (Windows policies / Teacher controls)
    public bool LockSoftwareInstall { get; set; } = true;
    public bool HideOtherDrives { get; set; } = true;
    public bool DisableTaskManager { get; set; } = true;
    public bool DisableControlPanel { get; set; } = true;
}
