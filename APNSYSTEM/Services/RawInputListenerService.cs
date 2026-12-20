using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;

namespace APNSYSTEM.Services;

public enum IdentifyDeviceKind
{
    None,
    Keyboard,
    Mouse
}

public sealed class RawInputListenerService : IDisposable
{
    private const int WmInput = 0x00FF;
    private const uint RidInput = 0x10000003;
    private const uint RidiDeviceName = 0x20000007;
    private const uint RimTypeMouse = 0;
    private const uint RimTypeKeyboard = 1;
    private const uint RidevInputSink = 0x00000100;
    private const uint RidevRemove = 0x00000001;
    private const ushort HidUsagePageGeneric = 0x01;
    private const ushort HidUsageGenericMouse = 0x02;
    private const ushort HidUsageGenericKeyboard = 0x06;

    private static readonly string[] VirtualTokens =
    [
        "RDP_KBD",
        "RDP_MOU",
        "TS_USB",
        "TERMINPUT",
        "TERMDD",
        "ROOT#RDP",
        "VID_0000&PID_0000",
        "MUTENX_DEVICE"
    ];

    private HwndSource? _hwndSource;
    private IntPtr _hwnd;
    private bool _isRegistered;
    private IdentifyDeviceKind _targetKind = IdentifyDeviceKind.None;
    private Action<IdentifyDeviceKind, string>? _onIdentified;

    public bool IsListening => _targetKind != IdentifyDeviceKind.None;

    public void Attach(Window window)
    {
        var helper = new WindowInteropHelper(window);
        _hwnd = helper.EnsureHandle();
        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProc);
    }

    public bool StartIdentify(IdentifyDeviceKind kind, Action<IdentifyDeviceKind, string> onIdentified)
    {
        if (kind == IdentifyDeviceKind.None || _hwnd == IntPtr.Zero)
        {
            return false;
        }

        _targetKind = kind;
        _onIdentified = onIdentified;

        return RegisterDevices(_hwnd, kind);
    }

    public void StopIdentify()
    {
        if (_isRegistered && _targetKind != IdentifyDeviceKind.None)
        {
            UnregisterDevices(_targetKind);
        }

        _targetKind = IdentifyDeviceKind.None;
        _onIdentified = null;
        _isRegistered = false;
    }

    public void Dispose()
    {
        StopIdentify();
        if (_hwndSource is not null)
        {
            _hwndSource.RemoveHook(WndProc);
            _hwndSource = null;
        }
    }

    private bool RegisterDevices(IntPtr hwnd, IdentifyDeviceKind kind)
    {
        UnregisterDevices(IdentifyDeviceKind.Keyboard);
        UnregisterDevices(IdentifyDeviceKind.Mouse);

        ushort usage = kind == IdentifyDeviceKind.Keyboard ? HidUsageGenericKeyboard : HidUsageGenericMouse;

        var devices = new[]
        {
            new RawInputDevice
            {
                usUsagePage = HidUsagePageGeneric,
                usUsage = usage,
                dwFlags = RidevInputSink,
                hwndTarget = hwnd
            }
        };

        _isRegistered = RegisterRawInputDevices(devices, (uint)devices.Length, (uint)Marshal.SizeOf<RawInputDevice>());
        return _isRegistered;
    }

    private static void UnregisterDevices(IdentifyDeviceKind kind)
    {
        ushort usage = kind == IdentifyDeviceKind.Keyboard ? HidUsageGenericKeyboard : HidUsageGenericMouse;
        var devices = new[]
        {
            new RawInputDevice
            {
                usUsagePage = HidUsagePageGeneric,
                usUsage = usage,
                dwFlags = RidevRemove,
                hwndTarget = IntPtr.Zero
            }
        };

        RegisterRawInputDevices(devices, (uint)devices.Length, (uint)Marshal.SizeOf<RawInputDevice>());
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmInput && _targetKind != IdentifyDeviceKind.None && _onIdentified is not null)
        {
            HandleRawInput(lParam);
        }

        return IntPtr.Zero;
    }

    private void HandleRawInput(IntPtr hRawInput)
    {
        uint size = 0;
        uint headerSize = (uint)Marshal.SizeOf<RawInputHeader>();

        if (GetRawInputData(hRawInput, RidInput, IntPtr.Zero, ref size, headerSize) != 0 || size == 0)
        {
            return;
        }

        IntPtr buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            uint read = GetRawInputData(hRawInput, RidInput, buffer, ref size, headerSize);
            if (read != size)
            {
                return;
            }

            RawInputHeader header = Marshal.PtrToStructure<RawInputHeader>(buffer);

            bool matchesKind = (_targetKind == IdentifyDeviceKind.Keyboard && header.dwType == RimTypeKeyboard)
                            || (_targetKind == IdentifyDeviceKind.Mouse && header.dwType == RimTypeMouse);

            if (!matchesKind || header.hDevice == IntPtr.Zero)
            {
                return;
            }

            // For mouse, match BUTTON_DOWN only (bitmask 0x0155) so releasing the click
            // that pressed the "Identify" button or cursor drift never mis-identifies a mouse.
            if (_targetKind == IdentifyDeviceKind.Mouse)
            {
                IntPtr dataPtr = IntPtr.Add(buffer, (int)headerSize);
                RawMouse mouse = Marshal.PtrToStructure<RawMouse>(dataPtr);
                const ushort buttonDownMask = 0x0001 | 0x0004 | 0x0010 | 0x0040 | 0x0100;
                if ((mouse.usButtonFlags & buttonDownMask) == 0)
                {
                    return;
                }
            }

            string? deviceName = GetDeviceName(header.hDevice);
            if (string.IsNullOrWhiteSpace(deviceName) || IsVirtualDevice(deviceName))
            {
                return;
            }

            IdentifyDeviceKind capturedKind = _targetKind;
            Action<IdentifyDeviceKind, string>? callback = _onIdentified;
            StopIdentify();
            callback?.Invoke(capturedKind, deviceName);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static string? GetDeviceName(IntPtr hDevice)
    {
        uint charCount = 0;
        if (GetRawInputDeviceInfoW(hDevice, RidiDeviceName, IntPtr.Zero, ref charCount) == uint.MaxValue || charCount == 0)
        {
            return null;
        }

        var sb = new StringBuilder((int)charCount + 1);
        if (GetRawInputDeviceInfoW(hDevice, RidiDeviceName, sb, ref charCount) == uint.MaxValue)
        {
            return null;
        }

        return sb.ToString().TrimEnd('\0').Trim();
    }

    private static bool IsVirtualDevice(string deviceName)
    {
        string upper = deviceName.ToUpperInvariant();
        foreach (string token in VirtualTokens)
        {
            if (upper.Contains(token, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterRawInputDevices(RawInputDevice[] pRawInputDevices, uint uiNumDevices, uint cbSize);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputData(IntPtr hRawInput, uint uiCommand, IntPtr pData, ref uint pcbSize, uint cbSizeHeader);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetRawInputDeviceInfoW(IntPtr hDevice, uint uiCommand, IntPtr pData, ref uint pcbSize);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetRawInputDeviceInfoW(IntPtr hDevice, uint uiCommand, StringBuilder pData, ref uint pcbSize);

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputDevice
    {
        public ushort usUsagePage;
        public ushort usUsage;
        public uint dwFlags;
        public IntPtr hwndTarget;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputHeader
    {
        public uint dwType;
        public uint dwSize;
        public IntPtr hDevice;
        public IntPtr wParam;
    }

    // RAWMOUSE uses a C union at offset 4 (ulButtons overlaps usButtonFlags + usButtonData)
    [StructLayout(LayoutKind.Explicit)]
    private struct RawMouse
    {
        [FieldOffset(0)] public ushort usFlags;
        [FieldOffset(4)] public uint ulButtons;
        [FieldOffset(4)] public ushort usButtonFlags;
        [FieldOffset(6)] public ushort usButtonData;
    }
}
