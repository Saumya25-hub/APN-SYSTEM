using System.Runtime.InteropServices;
using System.Text;
using APNSYSTEM.Models;

namespace APNSYSTEM.Services;

public sealed record MonitorBounds(
    string DeviceName,
    int Left,
    int Top,
    int Width,
    int Height,
    bool IsPrimary);

public sealed class DeviceService
{
    private const uint RimTypeMouse = 0;
    private const uint RimTypeKeyboard = 1;
    private const uint RidiDeviceName = 0x20000007;
    private const uint MonitorInfoFPrimary = 0x00000001;

    private static readonly string[] VirtualDeviceTokens =
    [
        "RDP_KBD",
        "RDP_MOU",
        "TS_USB",
        "TERMINPUT",
        "TERMDD",
        "ROOT#RDP",
        "VID_0000&PID_0000"
    ];

    public IReadOnlyList<MonitorInfo> GetMonitors()
    {
        var monitors = new List<MonitorInfo>();

        bool Callback(IntPtr hMonitor, IntPtr hdcMonitor, ref Rect lprcMonitor, IntPtr dwData)
        {
            var info = new MonitorInfoEx
            {
                cbSize = Marshal.SizeOf<MonitorInfoEx>()
            };

            if (GetMonitorInfoW(hMonitor, ref info))
            {
                int width = info.rcMonitor.Right - info.rcMonitor.Left;
                int height = info.rcMonitor.Bottom - info.rcMonitor.Top;
                bool isPrimary = (info.dwFlags & MonitorInfoFPrimary) != 0;
                string deviceName = string.IsNullOrWhiteSpace(info.szDevice)
                    ? $"Monitor {monitors.Count + 1}"
                    : info.szDevice;

                monitors.Add(new MonitorInfo(deviceName, width, height, isPrimary));
            }

            return true;
        }

        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, Callback, IntPtr.Zero);

        return monitors
            .OrderByDescending(m => m.IsPrimary)
            .ThenBy(m => m.DeviceName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public IReadOnlyList<MonitorBounds> GetMonitorBounds()
    {
        var results = new List<MonitorBounds>();

        bool Callback(IntPtr hMonitor, IntPtr hdcMonitor, ref Rect lprcMonitor, IntPtr dwData)
        {
            var info = new MonitorInfoEx
            {
                cbSize = Marshal.SizeOf<MonitorInfoEx>()
            };

            if (GetMonitorInfoW(hMonitor, ref info))
            {
                int width = info.rcMonitor.Right - info.rcMonitor.Left;
                int height = info.rcMonitor.Bottom - info.rcMonitor.Top;
                bool isPrimary = (info.dwFlags & MonitorInfoFPrimary) != 0;
                string deviceName = string.IsNullOrWhiteSpace(info.szDevice)
                    ? $"Monitor {results.Count + 1}"
                    : info.szDevice;

                results.Add(new MonitorBounds(deviceName, info.rcMonitor.Left, info.rcMonitor.Top, width, height, isPrimary));
            }

            return true;
        }

        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, Callback, IntPtr.Zero);

        return results
            .OrderByDescending(m => m.IsPrimary)
            .ThenBy(m => m.DeviceName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public (IReadOnlyList<RawInputDeviceItem> Keyboards, IReadOnlyList<RawInputDeviceItem> Mice) GetRawInputDevices()
    {
        var keyboards = new List<RawInputDeviceItem>();
        var mice = new List<RawInputDeviceItem>();

        uint deviceCount = 0;
        uint structSize = (uint)Marshal.SizeOf<RawInputDeviceList>();

        if (GetRawInputDeviceList(null, ref deviceCount, structSize) != 0 || deviceCount == 0)
        {
            return (keyboards, mice);
        }

        var devices = new RawInputDeviceList[deviceCount];
        uint retrieved = GetRawInputDeviceList(devices, ref deviceCount, structSize);
        if (retrieved == uint.MaxValue)
        {
            return (keyboards, mice);
        }

        int kbIndex = 1;
        int mouseIndex = 1;

        for (int i = 0; i < retrieved; i++)
        {
            uint type = devices[i].dwType;
            if (type != RimTypeKeyboard && type != RimTypeMouse)
            {
                continue;
            }

            string? deviceName = GetRawInputDeviceName(devices[i].hDevice);
            if (string.IsNullOrWhiteSpace(deviceName) || IsVirtualOrRdpDevice(deviceName))
            {
                continue;
            }

            if (type == RimTypeKeyboard)
            {
                keyboards.Add(new RawInputDeviceItem(kbIndex++, "Keyboard", deviceName));
            }
            else if (type == RimTypeMouse)
            {
                mice.Add(new RawInputDeviceItem(mouseIndex++, "Mouse", deviceName));
            }
        }

        return (keyboards, mice);
    }

    private static string? GetRawInputDeviceName(IntPtr hDevice)
    {
        uint charCount = 0;
        uint firstResult = GetRawInputDeviceInfoW(hDevice, RidiDeviceName, IntPtr.Zero, ref charCount);
        if (firstResult == uint.MaxValue || charCount == 0)
        {
            return null;
        }

        var buffer = new StringBuilder((int)charCount + 1);
        uint secondResult = GetRawInputDeviceInfoW(hDevice, RidiDeviceName, buffer, ref charCount);
        if (secondResult == uint.MaxValue)
        {
            return null;
        }

        return buffer.ToString().TrimEnd('\0').Trim();
    }

    private static bool IsVirtualOrRdpDevice(string deviceName)
    {
        string upper = deviceName.ToUpperInvariant();
        foreach (string token in VirtualDeviceTokens)
        {
            if (upper.Contains(token, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref Rect lprcMonitor, IntPtr dwData);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MonitorInfoEx lpmi);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputDeviceList(
        [In, Out] RawInputDeviceList[]? pRawInputDeviceList,
        ref uint puiNumDevices,
        uint cbSize);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetRawInputDeviceInfoW(
        IntPtr hDevice,
        uint uiCommand,
        IntPtr pData,
        ref uint pcbSize);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetRawInputDeviceInfoW(
        IntPtr hDevice,
        uint uiCommand,
        StringBuilder pData,
        ref uint pcbSize);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfoEx
    {
        public int cbSize;
        public Rect rcMonitor;
        public Rect rcWork;
        public uint dwFlags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputDeviceList
    {
        public IntPtr hDevice;
        public uint dwType;
    }
}
