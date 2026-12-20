namespace APNSYSTEM.Models;

public sealed record SystemSpecs(
    string CpuName,
    int PhysicalCores,
    int LogicalThreads,
    double TotalRamGb,
    IReadOnlyList<string> GpuNames);

public sealed record MonitorInfo(
    string DeviceName,
    int Width,
    int Height,
    bool IsPrimary)
{
    public string Resolution => $"{Width} x {Height}";
    public string DisplayLabel => IsPrimary ? $"{DeviceName} (Primary)" : DeviceName;
}

public sealed record RawInputDeviceItem(
    int Index,
    string DeviceType,
    string DeviceName);

public sealed record CapacityResult(
    int RamSeats,
    int CpuSeats,
    int DisplaySeats,
    int SafeSeats,
    double TotalRamGb,
    int LogicalThreads,
    int MonitorCount,
    int ExtraUsbDisplayAdapters);

public sealed record SystemReport(
    DateTimeOffset GeneratedAt,
    SystemSpecs Specs,
    IReadOnlyList<MonitorInfo> Monitors,
    IReadOnlyList<RawInputDeviceItem> Keyboards,
    IReadOnlyList<RawInputDeviceItem> Mice,
    CapacityResult Capacity);
