using System.Diagnostics;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Principal;
using APNSYSTEM.Engine.Models;
using APNSYSTEM.Services;
using Microsoft.Win32;

namespace APNSYSTEM.Engine.Services;

/// <summary>
/// Read-only deep OS, NT session, SCM service, CCD display, and hardware capability scanner.
/// Uses only official documented Windows APIs (WTSAPI32, CCD/USER32, ADVAPI32 SCM, CIM/WMI).
/// Never modifies system files, registry keys, or licensing policy.
/// </summary>
public sealed class OsCapabilityScanner
{
    private const uint ScManagerConnect = 0x0001;
    private const uint ServiceQueryConfig = 0x0001;
    private const uint ServiceQueryStatus = 0x0004;
    private const int ScStatusProcessInfo = 0;

    private const uint QdcOnlyActivePaths = 0x00000002;
    private const uint QdcVirtualModeAware = 0x00000010;
    private const int DisplayConfigDeviceInfoGetSourceName = 1;
    private const int DisplayConfigDeviceInfoGetTargetName = 2;

    private const int WtsUserName = 5;
    private const int WtsDomainName = 7;

    private static readonly string[] InspectedServices =
    [
        "TermService",
        "UmRdpService",
        "SessionEnv",
        "Wms",
        "vmms",
        "HvHost",
        "Audiosrv",
        "MUTENX_SERVICE",
        "MUTESV_SERVICE"
    ];

    private static readonly string[] InspectedBinaries =
    [
        "termsrv.dll",
        "winlogon.exe",
        "user32.dll",
        "wtsapi32.dll",
        "winsta.dll",
        @"drivers\kbdclass.sys",
        @"drivers\mouclass.sys"
    ];

    private readonly SystemInfoService _systemInfoService = new();
    private readonly DeviceService _deviceService = new();

    public static bool IsProcessElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }

    public OsCapabilityReport Scan()
    {
        var specs = _systemInfoService.GetSystemSpecs();
        var (keyboards, mice) = _deviceService.GetRawInputDevices();

        var (caption, version, build, ubr, displayVersion, editionId, installType) = ReadOsIdentity();
        var (hypervisorPresent, virtFirmware) = ReadVirtualizationState();
        var services = InspectedServices.Select(QueryServiceState).ToList();
        var sessions = EnumerateWtsSessions();
        var tsPolicy = ReadTerminalServerPolicy();
        var displayPaths = QueryActiveDisplayPaths();
        var binaries = ReadBinaryFingerprints();

        return new OsCapabilityReport(
            ScannedAt: DateTimeOffset.Now,
            Caption: caption,
            Version: version,
            BuildNumber: build,
            UpdateBuildRevision: ubr,
            DisplayVersion: displayVersion,
            EditionId: editionId,
            InstallationType: installType,
            Is64BitOs: Environment.Is64BitOperatingSystem,
            IsElevatedAdmin: IsProcessElevated(),
            HypervisorPresent: hypervisorPresent,
            VirtualizationFirmwareEnabled: virtFirmware,
            CpuName: specs.CpuName,
            PhysicalCores: specs.PhysicalCores,
            LogicalThreads: specs.LogicalThreads,
            TotalRamGb: specs.TotalRamGb,
            GpuNames: specs.GpuNames,
            RawKeyboardCount: keyboards.Count,
            RawMouseCount: mice.Count,
            ActiveDisplayPaths: displayPaths,
            Sessions: sessions,
            Services: services,
            TerminalServer: tsPolicy,
            SystemBinaries: binaries);
    }

    private static (string Caption, string Version, int Build, int Ubr, string DisplayVersion, string EditionId, string InstallType) ReadOsIdentity()
    {
        string caption = "Windows";
        string version = Environment.OSVersion.Version.ToString();
        int build = Environment.OSVersion.Version.Build;
        int ubr = 0;
        string displayVersion = string.Empty;
        string editionId = "Unknown";
        string installType = "Client";

        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Caption, Version FROM Win32_OperatingSystem");
            foreach (ManagementObject obj in searcher.Get())
            {
                using (obj)
                {
                    caption = obj["Caption"]?.ToString()?.Trim() ?? caption;
                    version = obj["Version"]?.ToString()?.Trim() ?? version;
                }
            }
        }
        catch
        {
            // Keep Environment fallback values
        }

        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            if (key is not null)
            {
                if (int.TryParse(key.GetValue("CurrentBuild")?.ToString(), out int regBuild))
                    build = regBuild;
                if (key.GetValue("UBR") is int regUbr)
                    ubr = regUbr;
                displayVersion = key.GetValue("DisplayVersion")?.ToString() ?? string.Empty;
                editionId = key.GetValue("EditionID")?.ToString() ?? editionId;
                installType = key.GetValue("InstallationType")?.ToString() ?? installType;
            }
        }
        catch
        {
            // Read-only fallback
        }

        return (caption, version, build, ubr, displayVersion, editionId, installType);
    }

    private static (bool HypervisorPresent, bool VirtualizationFirmwareEnabled) ReadVirtualizationState()
    {
        bool hypervisor = false;
        bool firmwareVirt = false;

        try
        {
            using var csSearcher = new ManagementObjectSearcher("SELECT HypervisorPresent FROM Win32_ComputerSystem");
            foreach (ManagementObject obj in csSearcher.Get())
            {
                using (obj)
                {
                    if (obj["HypervisorPresent"] is bool b) hypervisor = b;
                }
            }
        }
        catch { }

        try
        {
            using var cpuSearcher = new ManagementObjectSearcher("SELECT VirtualizationFirmwareEnabled FROM Win32_Processor");
            foreach (ManagementObject obj in cpuSearcher.Get())
            {
                using (obj)
                {
                    if (obj["VirtualizationFirmwareEnabled"] is bool b && b) firmwareVirt = true;
                }
            }
        }
        catch { }

        return (hypervisor, firmwareVirt || hypervisor);
    }

    private static TerminalServerPolicySnapshot ReadTerminalServerPolicy()
    {
        int? denyTs = null;
        int? singleSession = null;
        int? appCompat = null;
        bool childEnabled = false;

        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Terminal Server");
            if (key is not null)
            {
                denyTs = key.GetValue("fDenyTSConnections") is int d ? d : null;
                singleSession = key.GetValue("fSingleSessionPerUser") is int s ? s : null;
                appCompat = key.GetValue("TSAppCompat") is int a ? a : null;
            }
        }
        catch { }

        try
        {
            if (WTSIsChildSessionsEnabled(out bool enabled))
            {
                childEnabled = enabled;
            }
        }
        catch { }

        return new TerminalServerPolicySnapshot(denyTs, singleSession, appCompat, childEnabled);
    }

    private static IReadOnlyList<BinaryFingerprint> ReadBinaryFingerprints()
    {
        string sys32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
        var list = new List<BinaryFingerprint>(InspectedBinaries.Length);

        foreach (string rel in InspectedBinaries)
        {
            string full = Path.Combine(sys32, rel);
            if (!File.Exists(full))
            {
                list.Add(new BinaryFingerprint(rel, full, false, null, 0));
                continue;
            }

            try
            {
                var fi = new FileInfo(full);
                var vi = FileVersionInfo.GetVersionInfo(full);
                list.Add(new BinaryFingerprint(rel, full, true, vi.FileVersion, fi.Length));
            }
            catch
            {
                list.Add(new BinaryFingerprint(rel, full, true, null, 0));
            }
        }

        return list;
    }

    private static ServiceStateReport QueryServiceState(string serviceName)
    {
        IntPtr scm = OpenSCManagerW(null, null, ScManagerConnect);
        if (scm == IntPtr.Zero)
        {
            return new ServiceStateReport(serviceName, false, "Unknown", "Unknown", $"SCM open error {Marshal.GetLastWin32Error()}");
        }

        try
        {
            IntPtr svc = OpenServiceW(scm, serviceName, ServiceQueryStatus | ServiceQueryConfig);
            if (svc == IntPtr.Zero)
            {
                int err = Marshal.GetLastWin32Error();
                if (err == 1060) // ERROR_SERVICE_DOES_NOT_EXIST
                {
                    return new ServiceStateReport(serviceName, false, "NotInstalled", "None", null);
                }

                return new ServiceStateReport(serviceName, false, "AccessDenied", "Unknown", $"OpenService error {err}");
            }

            try
            {
                string status = "Unknown";
                var ssp = new ServiceStatusProcess();
                if (QueryServiceStatusEx(svc, ScStatusProcessInfo, ref ssp, (uint)Marshal.SizeOf<ServiceStatusProcess>(), out _))
                {
                    status = ssp.dwCurrentState switch
                    {
                        1 => "Stopped",
                        2 => "StartPending",
                        3 => "StopPending",
                        4 => "Running",
                        5 => "ContinuePending",
                        6 => "PausePending",
                        7 => "Paused",
                        _ => $"State({ssp.dwCurrentState})"
                    };
                }

                string startType = QueryStartType(svc);
                return new ServiceStateReport(serviceName, true, status, startType, null);
            }
            finally
            {
                CloseServiceHandle(svc);
            }
        }
        finally
        {
            CloseServiceHandle(scm);
        }
    }

    private static string QueryStartType(IntPtr svc)
    {
        QueryServiceConfigW(svc, IntPtr.Zero, 0, out uint needed);
        if (needed == 0) return "Unknown";

        IntPtr buf = Marshal.AllocHGlobal((int)needed);
        try
        {
            if (!QueryServiceConfigW(svc, buf, needed, out _)) return "Unknown";
            uint rawStartType = (uint)Marshal.ReadInt32(buf, 4); // dwStartType offset in QUERY_SERVICE_CONFIGW
            return rawStartType switch
            {
                0 => "Boot",
                1 => "System",
                2 => "Automatic",
                3 => "Manual",
                4 => "Disabled",
                _ => $"Type({rawStartType})"
            };
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    private static IReadOnlyList<SessionSnapshot> EnumerateWtsSessions()
    {
        var results = new List<SessionSnapshot>();
        if (!WTSEnumerateSessionsW(IntPtr.Zero, 0, 1, out IntPtr pInfo, out int count) || pInfo == IntPtr.Zero)
        {
            return results;
        }

        try
        {
            int structSize = Marshal.SizeOf<WtsSessionInfo>();
            for (int i = 0; i < count; i++)
            {
                IntPtr current = IntPtr.Add(pInfo, i * structSize);
                WtsSessionInfo info = Marshal.PtrToStructure<WtsSessionInfo>(current);
                string state = info.State switch
                {
                    0 => "Active",
                    1 => "Connected",
                    2 => "ConnectQuery",
                    3 => "Shadow",
                    4 => "Disconnected",
                    5 => "Idle",
                    6 => "Listen",
                    7 => "Reset",
                    8 => "Down",
                    9 => "Init",
                    _ => $"State({info.State})"
                };

                string user = QueryWtsString(info.SessionId, WtsUserName);
                string domain = QueryWtsString(info.SessionId, WtsDomainName);
                results.Add(new SessionSnapshot(info.SessionId, info.pWinStationName ?? string.Empty, state, user, domain));
            }
        }
        finally
        {
            WTSFreeMemory(pInfo);
        }

        return results;
    }

    private static string QueryWtsString(int sessionId, int infoClass)
    {
        if (!WTSQuerySessionInformationW(IntPtr.Zero, sessionId, infoClass, out IntPtr buffer, out _))
        {
            return string.Empty;
        }

        try
        {
            return buffer != IntPtr.Zero ? (Marshal.PtrToStringUni(buffer) ?? string.Empty) : string.Empty;
        }
        finally
        {
            if (buffer != IntPtr.Zero)
            {
                WTSFreeMemory(buffer);
            }
        }
    }

    private static IReadOnlyList<DisplayPathInfo> QueryActiveDisplayPaths()
    {
        var list = new List<DisplayPathInfo>();
        uint flags = QdcOnlyActivePaths | QdcVirtualModeAware;

        int err = GetDisplayConfigBufferSizes(flags, out uint pathCount, out uint modeCount);
        if (err != 0 || pathCount == 0)
        {
            return list;
        }

        var paths = new DisplayConfigPathInfo[pathCount];
        var modes = new DisplayConfigModeInfo[modeCount];
        err = QueryDisplayConfig(flags, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero);
        if (err != 0)
        {
            return list;
        }

        for (int i = 0; i < pathCount; i++)
        {
            var p = paths[i];
            var targetName = new DisplayConfigTargetDeviceName
            {
                header = new DisplayConfigDeviceInfoHeader
                {
                    type = DisplayConfigDeviceInfoGetTargetName,
                    size = (uint)Marshal.SizeOf<DisplayConfigTargetDeviceName>(),
                    adapterId = p.targetInfo.adapterId,
                    id = p.targetInfo.id
                }
            };

            var sourceName = new DisplayConfigSourceDeviceName
            {
                header = new DisplayConfigDeviceInfoHeader
                {
                    type = DisplayConfigDeviceInfoGetSourceName,
                    size = (uint)Marshal.SizeOf<DisplayConfigSourceDeviceName>(),
                    adapterId = p.sourceInfo.adapterId,
                    id = p.sourceInfo.id
                }
            };

            string friendly = DisplayConfigGetDeviceInfo(ref targetName) == 0 && !string.IsNullOrWhiteSpace(targetName.monitorFriendlyDeviceName)
                ? targetName.monitorFriendlyDeviceName
                : "Display Target";
            string gdiName = DisplayConfigGetDeviceInfo(ref sourceName) == 0 && !string.IsNullOrWhiteSpace(sourceName.viewGdiDeviceName)
                ? sourceName.viewGdiDeviceName
                : $"Source {p.sourceInfo.id}";

            string tech = p.targetInfo.outputTechnology switch
            {
                0 => "HD15/VGA",
                4 => "DVI",
                5 => "HDMI",
                10 => "DisplayPort",
                11 => "DisplayPortEmbedded",
                15 => "Miracast",
                16 => "IndirectWired",
                17 => "IndirectVirtual",
                0x80000000 => "Internal",
                _ => $"Tech({p.targetInfo.outputTechnology})"
            };

            list.Add(new DisplayPathInfo(
                p.targetInfo.adapterId.LowPart,
                p.targetInfo.adapterId.HighPart,
                p.sourceInfo.id,
                p.targetInfo.id,
                friendly,
                gdiName,
                tech,
                targetName.edidManufactureId,
                targetName.edidProductCodeId,
                p.targetInfo.refreshRate.Numerator,
                p.targetInfo.refreshRate.Denominator));
        }

        return list;
    }

    // --- SCM P/Invoke ---
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenSCManagerW(string? lpMachineName, string? lpDatabaseName, uint dwDesiredAccess);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenServiceW(IntPtr hSCManager, string lpServiceName, uint dwDesiredAccess);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool CloseServiceHandle(IntPtr hSCObject);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool QueryServiceStatusEx(IntPtr hService, int infoLevel, ref ServiceStatusProcess lpBuffer, uint cbBufSize, out uint pcbBytesNeeded);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryServiceConfigW(IntPtr hService, IntPtr lpServiceConfig, uint cbBufSize, out uint pcbBytesNeeded);

    // --- WTSAPI32 P/Invoke ---
    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool WTSEnumerateSessionsW(IntPtr hServer, int reserved, int version, out IntPtr ppSessionInfo, out int pCount);

    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool WTSQuerySessionInformationW(IntPtr hServer, int sessionId, int wtsInfoClass, out IntPtr ppBuffer, out uint pBytesReturned);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr pMemory);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSIsChildSessionsEnabled(out bool pbEnabled);

    // --- CCD (USER32) P/Invoke ---
    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPathArrayElements, out uint numModeInfoArrayElements);

    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(uint flags, ref uint numPathArrayElements, [Out] DisplayConfigPathInfo[] pathArray, ref uint numModeInfoArrayElements, [Out] DisplayConfigModeInfo[] modeInfoArray, IntPtr currentTopologyId);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref DisplayConfigTargetDeviceName requestPacket);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref DisplayConfigSourceDeviceName requestPacket);

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatusProcess
    {
        public uint dwServiceType;
        public uint dwCurrentState;
        public uint dwControlsAccepted;
        public uint dwWin32ExitCode;
        public uint dwServiceSpecificExitCode;
        public uint dwCheckPoint;
        public uint dwWaitHint;
        public uint dwProcessId;
        public uint dwServiceFlags;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WtsSessionInfo
    {
        public int SessionId;
        public string? pWinStationName;
        public int State;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayConfigRational
    {
        public uint Numerator;
        public uint Denominator;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayConfig2DRegion
    {
        public uint cx;
        public uint cy;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayConfigPathSourceInfo
    {
        public Luid adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayConfigPathTargetInfo
    {
        public Luid adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint outputTechnology;
        public uint rotation;
        public uint scaling;
        public DisplayConfigRational refreshRate;
        public uint scanLineOrdering;
        public int targetAvailable;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayConfigPathInfo
    {
        public DisplayConfigPathSourceInfo sourceInfo;
        public DisplayConfigPathTargetInfo targetInfo;
        public uint flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayConfigModeInfo
    {
        public uint infoType;
        public uint id;
        public Luid adapterId;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 48)]
        public byte[] unionBytes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayConfigDeviceInfoHeader
    {
        public int type;
        public uint size;
        public Luid adapterId;
        public uint id;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayConfigTargetDeviceName
    {
        public DisplayConfigDeviceInfoHeader header;
        public uint flags;
        public uint outputTechnology;
        public ushort edidManufactureId;
        public ushort edidProductCodeId;
        public uint connectorInstance;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string monitorFriendlyDeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string monitorDevicePath;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayConfigSourceDeviceName
    {
        public DisplayConfigDeviceInfoHeader header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string viewGdiDeviceName;
    }
}
