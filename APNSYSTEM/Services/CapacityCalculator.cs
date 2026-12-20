using APNSYSTEM.Models;

namespace APNSYSTEM.Services;

public sealed class CapacityCalculator
{
    public CapacityResult Calculate(double totalRamGb, int logicalThreads, int monitorCount, int extraUsbDisplayAdapters)
    {
        int safeExtraAdapters = Math.Max(0, extraUsbDisplayAdapters);
        int ramSeats = Math.Max(0, (int)Math.Floor((totalRamGb - 4.0) / 2.5));
        int cpuSeats = Math.Max(0, logicalThreads);
        int displaySeats = Math.Max(0, monitorCount + safeExtraAdapters);
        int safeSeats = Math.Min(ramSeats, Math.Min(cpuSeats, displaySeats));

        return new CapacityResult(
            RamSeats: ramSeats,
            CpuSeats: cpuSeats,
            DisplaySeats: displaySeats,
            SafeSeats: safeSeats,
            TotalRamGb: totalRamGb,
            LogicalThreads: logicalThreads,
            MonitorCount: monitorCount,
            ExtraUsbDisplayAdapters: safeExtraAdapters);
    }
}
