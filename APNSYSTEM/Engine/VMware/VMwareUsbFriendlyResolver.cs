using System.Management;
using System.Text.RegularExpressions;
using APNSYSTEM.Engine.Services;

namespace APNSYSTEM.Engine.VMware;

public sealed record UsbFriendlyMatch(
    string VendorId,
    string ProductId,
    string FriendlyName);

/// <summary>
/// Resolves human-readable USB product names (e.g. "SiGma Micro Usb Mouse",
/// "China Resource Semico USB Keyboard") for Raw Input VID_xxxx&PID_xxxx identifiers
/// using Windows PnP / WMI metadata, so both the UI and VMware automation display
/// clear device names instead of opaque HID paths.
/// </summary>
public sealed partial class VMwareUsbFriendlyResolver
{
    private readonly Dictionary<string, string> _cache = new(StringComparer.OrdinalIgnoreCase);

    public string ResolveDisplayName(string? rawDeviceId, string fallbackLabel)
    {
        if (!VMwareSeatService.TryParseVidPid(rawDeviceId, out string vid, out string pid))
        {
            return fallbackLabel;
        }

        string key = $"{vid}:{pid}";
        if (_cache.TryGetValue(key, out string? cached) && !string.IsNullOrWhiteSpace(cached))
        {
            return $"{cached} ({vid}:{pid})";
        }

        string? resolved = QueryUsbFriendlyName(vid, pid);
        if (!string.IsNullOrWhiteSpace(resolved))
        {
            _cache[key] = resolved;
            return $"{resolved} ({vid}:{pid})";
        }

        return $"{fallbackLabel} ({vid}:{pid})";
    }

    public string? GetRawFriendlyName(string? rawDeviceId)
    {
        if (!VMwareSeatService.TryParseVidPid(rawDeviceId, out string vid, out string pid))
        {
            return null;
        }

        string key = $"{vid}:{pid}";
        if (_cache.TryGetValue(key, out string? cached))
        {
            return cached;
        }

        string? resolved = QueryUsbFriendlyName(vid, pid);
        if (!string.IsNullOrWhiteSpace(resolved))
        {
            _cache[key] = resolved;
        }
        return resolved;
    }

    private static string? QueryUsbFriendlyName(string vid, string pid)
    {
        try
        {
            string pattern = $"%VID_{vid}&PID_{pid}%";
            using var searcher = new ManagementObjectSearcher(
                $"SELECT Name, Description, Manufacturer, PNPDeviceID FROM Win32_PnPEntity WHERE PNPDeviceID LIKE '{pattern}'");

            string? best = null;
            foreach (ManagementObject obj in searcher.Get())
            {
                using (obj)
                {
                    string name = (obj["Name"]?.ToString() ?? string.Empty).Trim();
                    string desc = (obj["Description"]?.ToString() ?? string.Empty).Trim();
                    string candidate = !string.IsNullOrEmpty(name) ? name : desc;

                    if (string.IsNullOrEmpty(candidate)) continue;

                    // Prefer specific vendor product names over generic "USB Input Device"
                    if (!IsGenericUsbName(candidate))
                    {
                        return candidate;
                    }

                    best ??= candidate;
                }
            }

            return best;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsGenericUsbName(string name)
        => name.Equals("USB Input Device", StringComparison.OrdinalIgnoreCase)
        || name.Equals("USB Composite Device", StringComparison.OrdinalIgnoreCase)
        || name.Equals("HID Keyboard Device", StringComparison.OrdinalIgnoreCase)
        || name.Equals("HID-compliant mouse", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("HID-compliant ", StringComparison.OrdinalIgnoreCase);
}
