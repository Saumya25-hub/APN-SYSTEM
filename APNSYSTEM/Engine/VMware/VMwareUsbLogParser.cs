using System.IO;
using System.Text.RegularExpressions;

namespace APNSYSTEM.Engine.VMware;

public sealed record VmwareLoggedUsbDevice(
    string Name,
    string? VendorId,
    string? ProductId,
    string PortPath,
    string? InstanceId);

/// <summary>
/// Parses VMware's own vmware.log USB enumeration lines to extract exact
/// display names, VID:PID, and physical port paths (path:1/0/4, path:1/0/2/3, etc.)
/// so APNSYSTEM knows the exact VMware Removable Devices menu entry for every seat.
/// </summary>
public static partial class VMwareUsbLogParser
{
    public static IReadOnlyList<VmwareLoggedUsbDevice> ReadLatestFromVmx(string vmxPath)
    {
        string? dir = Path.GetDirectoryName(vmxPath);
        if (string.IsNullOrEmpty(dir)) return [];

        string logPath = Path.Combine(dir, "vmware.log");
        if (!File.Exists(logPath)) return [];

        var byPath = new Dictionary<string, VmwareLoggedUsbDevice>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var fs = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(fs);
            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                if (!line.Contains("USB: Found device [", StringComparison.Ordinal))
                {
                    continue;
                }

                Match nameMatch = NameRegex().Match(line);
                Match pathMatch = PathRegex().Match(line);
                if (!nameMatch.Success || !pathMatch.Success) continue;

                Match vidMatch = VidRegex().Match(line);
                Match pidMatch = PidRegex().Match(line);
                Match instMatch = InstanceRegex().Match(line);

                string name = nameMatch.Groups[1].Value.Replace(@"\ ", " ").Trim();
                string portPath = pathMatch.Groups[1].Value.Trim();
                string? vid = vidMatch.Success ? vidMatch.Groups[1].Value.ToUpperInvariant() : "0000";
                string? pid = pidMatch.Success ? pidMatch.Groups[1].Value.ToUpperInvariant() : null;
                string? inst = instMatch.Success ? instMatch.Groups[1].Value.Replace(@"\\", @"\") : null;

                byPath[portPath] = new VmwareLoggedUsbDevice(name, vid, pid, portPath, inst);
            }
        }
        catch
        {
            return [];
        }

        return byPath.Values.OrderBy(d => d.PortPath, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static VmwareLoggedUsbDevice? FindMatch(
        IReadOnlyList<VmwareLoggedUsbDevice> devices,
        string vendorId,
        string productId)
    {
        return devices.FirstOrDefault(d =>
            string.Equals(d.VendorId, vendorId, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(d.ProductId, productId, StringComparison.OrdinalIgnoreCase));
    }

    [GeneratedRegex(@"name:(.+?)\s+(?:vid:|pid:|path:)", RegexOptions.Compiled)]
    private static partial Regex NameRegex();

    [GeneratedRegex(@"vid:([0-9a-fA-F]{4})", RegexOptions.Compiled)]
    private static partial Regex VidRegex();

    [GeneratedRegex(@"pid:([0-9a-fA-F]{4})", RegexOptions.Compiled)]
    private static partial Regex PidRegex();

    [GeneratedRegex(@"path:([0-9/]+)", RegexOptions.Compiled)]
    private static partial Regex PathRegex();

    [GeneratedRegex(@"instanceId:([^\s\]]+)", RegexOptions.Compiled)]
    private static partial Regex InstanceRegex();
}
