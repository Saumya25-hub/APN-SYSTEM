using System.Management;
using APNSYSTEM.Models;

namespace APNSYSTEM.Services;

public sealed class SystemInfoService
{
    public SystemSpecs GetSystemSpecs()
    {
        var (cpuName, physicalCores, logicalThreads) = QueryCpu();
        double totalRamGb = QueryTotalRamGb();
        IReadOnlyList<string> gpuNames = QueryGpus();

        return new SystemSpecs(cpuName, physicalCores, logicalThreads, totalRamGb, gpuNames);
    }

    private static (string Name, int PhysicalCores, int LogicalThreads) QueryCpu()
    {
        var names = new List<string>();
        int cores = 0;
        int threads = 0;

        using var searcher = new ManagementObjectSearcher(
            "SELECT Name, NumberOfCores, NumberOfLogicalProcessors FROM Win32_Processor");

        foreach (ManagementObject obj in searcher.Get())
        {
            using (obj)
            {
                string? name = obj["Name"]?.ToString()?.Trim();
                if (!string.IsNullOrEmpty(name) && !names.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    names.Add(name);
                }

                cores += Convert.ToInt32(obj["NumberOfCores"] ?? 0);
                threads += Convert.ToInt32(obj["NumberOfLogicalProcessors"] ?? 0);
            }
        }

        string cpuName = names.Count > 0 ? string.Join(" / ", names) : "Unknown CPU";
        if (threads <= 0)
        {
            threads = Environment.ProcessorCount;
        }

        return (cpuName, cores, threads);
    }

    private static double QueryTotalRamGb()
    {
        using var searcher = new ManagementObjectSearcher(
            "SELECT TotalPhysicalMemory FROM Win32_ComputerSystem");

        foreach (ManagementObject obj in searcher.Get())
        {
            using (obj)
            {
                if (obj["TotalPhysicalMemory"] is ulong bytes && bytes > 0)
                {
                    return Math.Round(bytes / (1024.0 * 1024.0 * 1024.0), 2);
                }
            }
        }

        return 0;
    }

    private static IReadOnlyList<string> QueryGpus()
    {
        var gpus = new List<string>();

        using var searcher = new ManagementObjectSearcher(
            "SELECT Name FROM Win32_VideoController");

        foreach (ManagementObject obj in searcher.Get())
        {
            using (obj)
            {
                string? name = obj["Name"]?.ToString()?.Trim();
                if (!string.IsNullOrEmpty(name) && !gpus.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    gpus.Add(name);
                }
            }
        }

        if (gpus.Count == 0)
        {
            gpus.Add("Unknown GPU");
        }

        return gpus;
    }
}
