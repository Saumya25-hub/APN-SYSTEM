using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using APNSYSTEM.Services;

namespace APNSYSTEM.Engine.VMware;

/// <summary>
/// Locates a running VMware Workstation GUI window for a specific VM and snaps it
/// accurately onto the seat's assigned physical monitor bounds.
/// </summary>
public sealed class VMwareWindowPlacer
{
    private const int SwRestore = 9;
    private const int SwMaximize = 3;
    private const uint SwpShowWindow = 0x0040;
    private const uint SwpNoZOrder = 0x0004;

    public bool PlaceProcessWindowOnMonitor(int processId, MonitorBounds targetMonitor, int timeoutMs = 15000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            IntPtr hwnd = FindWindowByPid(processId);
            if (hwnd != IntPtr.Zero)
            {
                ShowWindow(hwnd, SwRestore);
                SetWindowPos(
                    hwnd,
                    IntPtr.Zero,
                    targetMonitor.Left,
                    targetMonitor.Top,
                    targetMonitor.Width,
                    targetMonitor.Height,
                    SwpShowWindow | SwpNoZOrder);
                ShowWindow(hwnd, SwMaximize);
                SetForegroundWindow(hwnd);
                return true;
            }

            Thread.Sleep(250);
        }

        return false;
    }

    private static IntPtr FindWindowByPid(int targetPid)
    {
        IntPtr match = IntPtr.Zero;

        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd))
            {
                return true;
            }

            int len = GetWindowTextLengthW(hwnd);
            if (len <= 0)
            {
                return true;
            }

            GetWindowThreadProcessId(hwnd, out uint pid);
            if ((int)pid != targetPid)
            {
                return true;
            }

            match = hwnd;
            return false;
        }, IntPtr.Zero);

        return match;
    }

    public bool PlaceVmWindowOnMonitor(string vmxDisplayName, MonitorBounds targetMonitor, int timeoutMs = 10000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            IntPtr hwnd = FindVmWindow(vmxDisplayName);
            if (hwnd != IntPtr.Zero)
            {
                ShowWindow(hwnd, SwRestore);
                SetWindowPos(
                    hwnd,
                    IntPtr.Zero,
                    targetMonitor.Left,
                    targetMonitor.Top,
                    targetMonitor.Width,
                    targetMonitor.Height,
                    SwpShowWindow | SwpNoZOrder);
                ShowWindow(hwnd, SwMaximize);
                SetForegroundWindow(hwnd);
                return true;
            }

            Thread.Sleep(250);
        }

        return false;
    }

    private static IntPtr FindVmWindow(string vmxDisplayName)
    {
        IntPtr match = IntPtr.Zero;
        string needle = vmxDisplayName.Trim();

        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd))
            {
                return true;
            }

            int len = GetWindowTextLengthW(hwnd);
            if (len <= 0)
            {
                return true;
            }

            var sb = new StringBuilder(len + 1);
            GetWindowTextW(hwnd, sb, sb.Capacity);
            string title = sb.ToString();

            if (!title.Contains("VMware", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (!string.IsNullOrEmpty(needle) && !title.Contains(needle, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            // Confirm window belongs to vmware.exe
            GetWindowThreadProcessId(hwnd, out uint pid);
            try
            {
                using Process proc = Process.GetProcessById((int)pid);
                if (proc.ProcessName.Equals("vmware", StringComparison.OrdinalIgnoreCase) ||
                    proc.ProcessName.Equals("vmplayer", StringComparison.OrdinalIgnoreCase))
                {
                    match = hwnd;
                    return false;
                }
            }
            catch
            {
                // Process exited mid-enumeration
            }

            return true;
        }, IntPtr.Zero);

        return match;
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLengthW(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
}
