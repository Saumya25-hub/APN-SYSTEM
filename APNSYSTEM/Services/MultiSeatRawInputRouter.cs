using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;

namespace APNSYSTEM.Services;

public sealed record SeatKeyEvent(int SeatNumber, ushort VirtualKey, ushort MakeCode, string Text, bool IsBackspace, bool IsEnter, bool IsTab);

public sealed record SeatMouseEvent(int SeatNumber, int DeltaX, int DeltaY, ushort ButtonDownFlags);

/// <summary>
/// Single-process central Win32 Raw Input router for Live Multi-Seat Workspace Mode.
/// Respects Microsoft's rule that only one HWND per raw input device class registers per process,
/// fanning exact hardware-origin keyboard and mouse events to their assigned SeatWorkspaceWindow.
/// </summary>
public sealed class MultiSeatRawInputRouter : IDisposable
{
    private const int WmInput = 0x00FF;
    private const int WmKeyDown = 0x0100;
    private const int WmSysKeyDown = 0x0104;
    private const uint RidInput = 0x10000003;
    private const uint RidiDeviceName = 0x20000007;
    private const uint RimTypeMouse = 0;
    private const uint RimTypeKeyboard = 1;
    private const uint RidevInputSink = 0x00000100;
    private const uint RidevRemove = 0x00000001;
    private const ushort HidUsagePageGeneric = 0x01;
    private const ushort HidUsageGenericMouse = 0x02;
    private const ushort HidUsageGenericKeyboard = 0x06;
    private const ushort RiKeyBreak = 0x01;
    private const ushort ButtonDownMask = 0x0001 | 0x0004 | 0x0010 | 0x0040 | 0x0100;

    private const int VkShift = 0x10;
    private const int VkLShift = 0xA0;
    private const int VkRShift = 0xA1;
    private const int VkCapital = 0x14;
    private const int VkBack = 0x08;
    private const int VkReturn = 0x0D;
    private const int VkTab = 0x09;

    private readonly Dictionary<string, int> _keyboardRoutes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _mouseRoutes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, bool> _shiftStateBySeat = [];
    private readonly Dictionary<int, bool> _capsStateBySeat = [];

    private HwndSource? _hwndSource;
    private IntPtr _hwnd;
    private bool _isActive;

    public event Action<SeatKeyEvent>? OnSeatKeyDown;
    public event Action<SeatMouseEvent>? OnSeatMouse;
    public event Action? OnExitHotkey;

    public bool IsActive => _isActive;

    public void ConfigureRoutes(IEnumerable<(int SeatNumber, string? KeyboardDeviceId, string? MouseDeviceId)> bindings)
    {
        _keyboardRoutes.Clear();
        _mouseRoutes.Clear();
        _shiftStateBySeat.Clear();
        _capsStateBySeat.Clear();

        foreach (var (seatNumber, kbId, mouId) in bindings)
        {
            if (!string.IsNullOrWhiteSpace(kbId)) _keyboardRoutes[kbId] = seatNumber;
            if (!string.IsNullOrWhiteSpace(mouId)) _mouseRoutes[mouId] = seatNumber;
            _shiftStateBySeat[seatNumber] = false;
            _capsStateBySeat[seatNumber] = false;
        }
    }

    public bool Start(Window hostWindow)
    {
        Stop();

        var helper = new WindowInteropHelper(hostWindow);
        _hwnd = helper.EnsureHandle();
        _hwndSource = HwndSource.FromHwnd(_hwnd);
        if (_hwndSource is null) return false;

        _hwndSource.AddHook(WndProc);

        var devices = new[]
        {
            new RawInputDevice
            {
                usUsagePage = HidUsagePageGeneric,
                usUsage = HidUsageGenericKeyboard,
                dwFlags = RidevInputSink,
                hwndTarget = _hwnd
            },
            new RawInputDevice
            {
                usUsagePage = HidUsagePageGeneric,
                usUsage = HidUsageGenericMouse,
                dwFlags = RidevInputSink,
                hwndTarget = _hwnd
            }
        };

        _isActive = RegisterRawInputDevices(devices, (uint)devices.Length, (uint)Marshal.SizeOf<RawInputDevice>());
        return _isActive;
    }

    public void Stop()
    {
        if (_isActive)
        {
            var remove = new[]
            {
                new RawInputDevice { usUsagePage = HidUsagePageGeneric, usUsage = HidUsageGenericKeyboard, dwFlags = RidevRemove, hwndTarget = IntPtr.Zero },
                new RawInputDevice { usUsagePage = HidUsagePageGeneric, usUsage = HidUsageGenericMouse, dwFlags = RidevRemove, hwndTarget = IntPtr.Zero }
            };
            RegisterRawInputDevices(remove, (uint)remove.Length, (uint)Marshal.SizeOf<RawInputDevice>());
            _isActive = false;
        }

        if (_hwndSource is not null)
        {
            _hwndSource.RemoveHook(WndProc);
            _hwndSource = null;
        }
    }

    public void Dispose() => Stop();

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmInput && _isActive)
        {
            ProcessRawInput(lParam);
        }

        return IntPtr.Zero;
    }

    private void ProcessRawInput(IntPtr hRawInput)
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
            if (GetRawInputData(hRawInput, RidInput, buffer, ref size, headerSize) != size)
            {
                return;
            }

            RawInputHeader header = Marshal.PtrToStructure<RawInputHeader>(buffer);
            if (header.hDevice == IntPtr.Zero) return;

            string? deviceName = GetDeviceName(header.hDevice);
            if (string.IsNullOrWhiteSpace(deviceName)) return;

            IntPtr dataPtr = IntPtr.Add(buffer, (int)headerSize);

            if (header.dwType == RimTypeKeyboard)
            {
                HandleKeyboard(deviceName, Marshal.PtrToStructure<RawKeyboard>(dataPtr));
            }
            else if (header.dwType == RimTypeMouse)
            {
                HandleMouse(deviceName, Marshal.PtrToStructure<RawMouse>(dataPtr));
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private void HandleKeyboard(string deviceName, RawKeyboard kb)
    {
        bool isKeyUp = (kb.Flags & RiKeyBreak) != 0;

        // Global F12 panic/exit key from ANY keyboard
        if (!isKeyUp && kb.VKey == 0x7B) // VK_F12
        {
            OnExitHotkey?.Invoke();
            return;
        }

        if (!_keyboardRoutes.TryGetValue(deviceName, out int seatNumber))
        {
            return;
        }

        // Track per-seat Shift independently so Seat 1 holding Shift never affects Seat 2!
        if (kb.VKey is VkShift or VkLShift or VkRShift)
        {
            _shiftStateBySeat[seatNumber] = !isKeyUp;
            return;
        }

        if (isKeyUp || (kb.Message != WmKeyDown && kb.Message != WmSysKeyDown))
        {
            return;
        }

        if (kb.VKey == VkCapital)
        {
            _capsStateBySeat[seatNumber] = !_capsStateBySeat.GetValueOrDefault(seatNumber);
            return;
        }

        if (kb.VKey == VkBack)
        {
            OnSeatKeyDown?.Invoke(new SeatKeyEvent(seatNumber, kb.VKey, kb.MakeCode, string.Empty, true, false, false));
            return;
        }
        if (kb.VKey == VkReturn)
        {
            OnSeatKeyDown?.Invoke(new SeatKeyEvent(seatNumber, kb.VKey, kb.MakeCode, Environment.NewLine, false, true, false));
            return;
        }
        if (kb.VKey == VkTab)
        {
            OnSeatKeyDown?.Invoke(new SeatKeyEvent(seatNumber, kb.VKey, kb.MakeCode, "    ", false, false, true));
            return;
        }

        string text = TranslateVirtualKey(
            kb.VKey,
            kb.MakeCode,
            _shiftStateBySeat.GetValueOrDefault(seatNumber),
            _capsStateBySeat.GetValueOrDefault(seatNumber));

        if (!string.IsNullOrEmpty(text))
        {
            OnSeatKeyDown?.Invoke(new SeatKeyEvent(seatNumber, kb.VKey, kb.MakeCode, text, false, false, false));
        }
    }

    private void HandleMouse(string deviceName, RawMouse mouse)
    {
        if (!_mouseRoutes.TryGetValue(deviceName, out int seatNumber))
        {
            return;
        }

        int dx = (mouse.usFlags & 0x01) == 0 ? mouse.lLastX : 0;
        int dy = (mouse.usFlags & 0x01) == 0 ? mouse.lLastY : 0;
        ushort buttonDown = (ushort)(mouse.usButtonFlags & ButtonDownMask);

        if (dx != 0 || dy != 0 || buttonDown != 0)
        {
            OnSeatMouse?.Invoke(new SeatMouseEvent(seatNumber, dx, dy, buttonDown));
        }
    }

    private static string TranslateVirtualKey(ushort vKey, ushort scanCode, bool shift, bool caps)
    {
        var keyState = new byte[256];
        if (shift)
        {
            keyState[VkShift] = 0x80;
            keyState[VkLShift] = 0x80;
        }
        if (caps)
        {
            keyState[VkCapital] = 0x01;
        }

        var sb = new StringBuilder(8);
        int result = ToUnicode(vKey, scanCode, keyState, sb, sb.Capacity, 0);
        if (result > 0)
        {
            string s = sb.ToString(0, result);
            // Ignore non-printable control characters
            return s.Any(c => c >= 32) ? s : string.Empty;
        }

        return string.Empty;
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

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterRawInputDevices(RawInputDevice[] pRawInputDevices, uint uiNumDevices, uint cbSize);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputData(IntPtr hRawInput, uint uiCommand, IntPtr pData, ref uint pcbSize, uint cbSizeHeader);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetRawInputDeviceInfoW(IntPtr hDevice, uint uiCommand, IntPtr pData, ref uint pcbSize);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetRawInputDeviceInfoW(IntPtr hDevice, uint uiCommand, StringBuilder pData, ref uint pcbSize);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ToUnicode(uint wVirtKey, uint wScanCode, byte[] lpKeyState, StringBuilder pwszBuff, int cchBuff, uint wFlags);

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

    [StructLayout(LayoutKind.Sequential)]
    private struct RawKeyboard
    {
        public ushort MakeCode;
        public ushort Flags;
        public ushort Reserved;
        public ushort VKey;
        public uint Message;
        public uint ExtraInformation;
    }

    // Exact x64 RAWMOUSE layout from winuser.h (24 bytes total)
    [StructLayout(LayoutKind.Explicit)]
    private struct RawMouse
    {
        [FieldOffset(0)] public ushort usFlags;
        [FieldOffset(4)] public uint ulButtons;
        [FieldOffset(4)] public ushort usButtonFlags;
        [FieldOffset(6)] public ushort usButtonData;
        [FieldOffset(8)] public uint ulRawButtons;
        [FieldOffset(12)] public int lLastX;
        [FieldOffset(16)] public int lLastY;
        [FieldOffset(20)] public uint ulExtraInformation;
    }
}
