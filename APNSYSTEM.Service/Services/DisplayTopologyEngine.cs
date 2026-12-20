using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using APNSYSTEM.Engine.Ipc;

namespace APNSYSTEM.Service.Services;

/// <summary>
/// Phase E3 — Official Microsoft CCD (Connecting and Configuring Displays) Topology Engine.
/// Supports persistent EDID + device-path monitor identity, SDC_VALIDATE dry-runs,
/// pre-change snapshots, and a 15-second automatic revert dead-man timer.
/// </summary>
public sealed class DisplayTopologyEngine : IDisposable
{
    private const uint QdcOnlyActivePaths = 0x00000002;
    private const uint QdcVirtualModeAware = 0x00000010;

    private const uint SdcTopologyClone = 0x00000002;
    private const uint SdcTopologyExtend = 0x00000004;
    private const uint SdcUseSuppliedDisplayConfig = 0x00000020;
    private const uint SdcValidate = 0x00000040;
    private const uint SdcApply = 0x00000080;
    private const uint SdcSaveToDatabase = 0x00000200;
    private const uint SdcVirtualModeAware = 0x00008000;

    private const int DisplayConfigDeviceInfoGetSourceName = 1;
    private const int DisplayConfigDeviceInfoGetTargetName = 2;

    private sealed class RawCcdSnapshot
    {
        public required DateTimeOffset CapturedAt { get; init; }
        public required DisplayConfigPathInfo[] Paths { get; init; }
        public required DisplayConfigModeInfo[] Modes { get; init; }
        public required IReadOnlyList<DisplayTargetDto> Targets { get; init; }
    }

    private readonly AuditLogger _auditLogger;
    private readonly string _snapshotMetaPath;
    private readonly object _lock = new();

    private RawCcdSnapshot? _rollbackSnapshot;
    private CancellationTokenSource? _revertCts;
    private DateTimeOffset? _revertDeadline;

    public DisplayTopologyEngine(AuditLogger auditLogger, string storageDirectory)
    {
        _auditLogger = auditLogger;
        _snapshotMetaPath = Path.Combine(storageDirectory, "display-snapshot.json");
    }

    public DisplayTopologyResponse GetLiveTopology()
    {
        RawCcdSnapshot snap = CaptureRawSnapshot();
        lock (_lock)
        {
            return new DisplayTopologyResponse(
                snap.CapturedAt,
                snap.Paths.Length,
                _rollbackSnapshot is not null && _revertDeadline.HasValue,
                _revertDeadline,
                snap.Targets);
        }
    }

    /// <summary>
    /// Matches a saved monitor identifier against live targets in priority order:
    /// 1) Exact MonitorDevicePath, 2) PersistentKey, 3) EDID+Connector, 4) GDI \\.\DISPLAYx fallback.
    /// </summary>
    public (DisplayTargetDto? Target, string MatchMethod) MatchMonitor(
        IReadOnlyList<DisplayTargetDto> liveTargets,
        string? monitorDevicePath = null,
        string? persistentKey = null,
        ushort? edidMfg = null,
        ushort? edidProduct = null,
        uint? connectorInstance = null,
        string? gdiName = null)
    {
        if (!string.IsNullOrWhiteSpace(monitorDevicePath))
        {
            var exact = liveTargets.FirstOrDefault(t => string.Equals(t.MonitorDevicePath, monitorDevicePath, StringComparison.OrdinalIgnoreCase));
            if (exact is not null) return (exact, "ExactDevicePath");
        }

        if (!string.IsNullOrWhiteSpace(persistentKey))
        {
            var byKey = liveTargets.FirstOrDefault(t => string.Equals(t.PersistentKey, persistentKey, StringComparison.OrdinalIgnoreCase));
            if (byKey is not null) return (byKey, "PersistentKey");
        }

        if (edidMfg.HasValue && edidProduct.HasValue && connectorInstance.HasValue)
        {
            var byEdid = liveTargets.FirstOrDefault(t =>
                t.EdidManufactureId == edidMfg.Value &&
                t.EdidProductCodeId == edidProduct.Value &&
                t.ConnectorInstance == connectorInstance.Value);
            if (byEdid is not null) return (byEdid, "EdidPlusConnector");
        }

        if (!string.IsNullOrWhiteSpace(gdiName))
        {
            var byGdi = liveTargets.FirstOrDefault(t => string.Equals(t.SourceGdiName, gdiName, StringComparison.OrdinalIgnoreCase));
            if (byGdi is not null) return (byGdi, "GdiFallback");
        }

        return (null, "NotFound");
    }

    public DisplayValidationResponse ValidateMode(string mode, string caller)
    {
        string normalized = NormalizeMode(mode);
        int err;
        string detail;

        if (normalized == "current")
        {
            RawCcdSnapshot snap = CaptureRawSnapshot();
            if (snap.Paths.Length == 0)
            {
                return new DisplayValidationResponse(false, 87, normalized, "No active CCD display paths returned.");
            }

            err = SetDisplayConfig(
                (uint)snap.Paths.Length,
                snap.Paths,
                (uint)snap.Modes.Length,
                snap.Modes,
                SdcValidate | SdcUseSuppliedDisplayConfig | SdcVirtualModeAware);
            detail = DescribeCcdError(err, "Current display configuration validated cleanly with SDC_VALIDATE.");
        }
        else if (normalized == "extend")
        {
            err = SetDisplayConfig(0, null, 0, null, SdcValidate | SdcTopologyExtend);
            detail = DescribeCcdError(err, "Extend topology validated cleanly with SDC_VALIDATE.");
        }
        else if (normalized == "clone")
        {
            err = SetDisplayConfig(0, null, 0, null, SdcValidate | SdcTopologyClone);
            detail = DescribeCcdError(err, "Clone topology validated cleanly with SDC_VALIDATE.");
        }
        else
        {
            return new DisplayValidationResponse(false, 87, normalized, $"Unsupported mode '{mode}'. Use 'current', 'extend', or 'clone'.");
        }

        _auditLogger.Write(err == 0 ? "INFO" : "WARN", "DISPLAY_VALIDATE", caller, $"mode={normalized} err={err}");
        return new DisplayValidationResponse(err == 0, err, normalized, detail);
    }

    public DisplayApplyResponse ApplyWithAutoRevert(string mode, int autoRevertSeconds, string caller)
    {
        string normalized = NormalizeMode(mode);
        int revertSec = Math.Clamp(autoRevertSeconds, 5, 60);

        DisplayValidationResponse validation = ValidateMode(normalized, caller);
        if (!validation.Valid)
        {
            return new DisplayApplyResponse(false, false, revertSec, null, validation.Win32Error, $"Pre-apply SDC_VALIDATE failed: {validation.Message}");
        }

        RawCcdSnapshot preChangeSnapshot = CaptureRawSnapshot();
        SaveSnapshotMetadata(preChangeSnapshot);

        int applyErr = normalized switch
        {
            "current" => SetDisplayConfig(
                (uint)preChangeSnapshot.Paths.Length,
                preChangeSnapshot.Paths,
                (uint)preChangeSnapshot.Modes.Length,
                preChangeSnapshot.Modes,
                SdcApply | SdcUseSuppliedDisplayConfig | SdcVirtualModeAware),
            "extend" => SetDisplayConfig(0, null, 0, null, SdcApply | SdcTopologyExtend),
            "clone" => SetDisplayConfig(0, null, 0, null, SdcApply | SdcTopologyClone),
            _ => 87
        };

        if (applyErr != 0)
        {
            _auditLogger.Write("ERROR", "DISPLAY_APPLY_FAILED", caller, $"mode={normalized} err={applyErr}");
            return new DisplayApplyResponse(false, false, revertSec, null, applyErr, DescribeCcdError(applyErr, string.Empty));
        }

        DateTimeOffset deadline = ArmAutoRevertTimer(preChangeSnapshot, revertSec, caller);
        _auditLogger.Write("SECURITY", "DISPLAY_APPLIED_PENDING", caller, $"mode={normalized} autoRevertSec={revertSec} deadline={deadline:O}");

        return new DisplayApplyResponse(
            Applied: true,
            PendingConfirmation: true,
            AutoRevertSeconds: revertSec,
            RevertDeadline: deadline,
            Win32Error: 0,
            Message: $"Display topology '{normalized}' applied. Send confirm_display_change within {revertSec}s or it will auto-revert.");
    }

    public (bool Confirmed, string Message) ConfirmPendingChange(string caller)
    {
        RawCcdSnapshot? active;
        lock (_lock)
        {
            if (_rollbackSnapshot is null || _revertCts is null)
            {
                return (false, "No pending display change awaiting confirmation.");
            }

            _revertCts.Cancel();
            _revertCts.Dispose();
            _revertCts = null;
            _revertDeadline = null;
            _rollbackSnapshot = null;
            active = CaptureRawSnapshot();
        }

        // Persist confirmed topology to Windows display database
        int err = SetDisplayConfig(
            (uint)active.Paths.Length,
            active.Paths,
            (uint)active.Modes.Length,
            active.Modes,
            SdcApply | SdcUseSuppliedDisplayConfig | SdcVirtualModeAware | SdcSaveToDatabase);

        _auditLogger.Write("INFO", "DISPLAY_CONFIRMED", caller, $"saveErr={err}");
        return (true, err == 0 ? "Display change confirmed and saved to Windows display database." : $"Confirmed (database save returned Win32 error {err}).");
    }

    public (bool Reverted, int Win32Error, string Message) RevertNow(string caller, string reason = "MANUAL")
    {
        RawCcdSnapshot? snap;
        lock (_lock)
        {
            if (_rollbackSnapshot is null)
            {
                return (false, 0, "No saved display snapshot available to revert.");
            }

            _revertCts?.Cancel();
            _revertCts?.Dispose();
            _revertCts = null;
            _revertDeadline = null;
            snap = _rollbackSnapshot;
            _rollbackSnapshot = null;
        }

        int err = SetDisplayConfig(
            (uint)snap.Paths.Length,
            snap.Paths,
            (uint)snap.Modes.Length,
            snap.Modes,
            SdcApply | SdcUseSuppliedDisplayConfig | SdcVirtualModeAware);

        _auditLogger.Write(err == 0 ? "INFO" : "ERROR", reason == "AUTO" ? "DISPLAY_AUTO_REVERTED" : "DISPLAY_REVERTED", caller, $"err={err}");
        return (err == 0, err, DescribeCcdError(err, "Display topology restored to pre-change snapshot."));
    }

    private DateTimeOffset ArmAutoRevertTimer(RawCcdSnapshot snapshot, int seconds, string caller)
    {
        lock (_lock)
        {
            _revertCts?.Cancel();
            _revertCts?.Dispose();

            _rollbackSnapshot = snapshot;
            _revertDeadline = DateTimeOffset.Now.AddSeconds(seconds);
            var cts = new CancellationTokenSource();
            _revertCts = cts;
            DateTimeOffset deadline = _revertDeadline.Value;

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(seconds), cts.Token).ConfigureAwait(false);
                    RevertNow("WATCHDOG_TIMER", "AUTO");
                }
                catch (OperationCanceledException)
                {
                    // Confirmed or manually reverted before timeout
                }
            });

            return deadline;
        }
    }

    private RawCcdSnapshot CaptureRawSnapshot()
    {
        uint flags = QdcOnlyActivePaths | QdcVirtualModeAware;
        int sizeErr = GetDisplayConfigBufferSizes(flags, out uint pathCount, out uint modeCount);
        if (sizeErr != 0 || pathCount == 0)
        {
            return new RawCcdSnapshot
            {
                CapturedAt = DateTimeOffset.Now,
                Paths = [],
                Modes = [],
                Targets = []
            };
        }

        var paths = new DisplayConfigPathInfo[pathCount];
        var modes = new DisplayConfigModeInfo[modeCount];
        int queryErr = QueryDisplayConfig(flags, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero);
        if (queryErr != 0)
        {
            return new RawCcdSnapshot
            {
                CapturedAt = DateTimeOffset.Now,
                Paths = [],
                Modes = [],
                Targets = []
            };
        }

        var targets = new List<DisplayTargetDto>((int)pathCount);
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
            string devPath = targetName.monitorDevicePath ?? string.Empty;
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

            double hz = p.targetInfo.refreshRate.Denominator > 0
                ? Math.Round((double)p.targetInfo.refreshRate.Numerator / p.targetInfo.refreshRate.Denominator, 2)
                : 0;

            string persistentKey = ComputePersistentKey(
                targetName.edidManufactureId,
                targetName.edidProductCodeId,
                targetName.connectorInstance,
                devPath);

            targets.Add(new DisplayTargetDto(
                PersistentKey: persistentKey,
                FriendlyName: friendly,
                SourceGdiName: gdiName,
                OutputTechnology: tech,
                SourceId: p.sourceInfo.id,
                TargetId: p.targetInfo.id,
                ConnectorInstance: targetName.connectorInstance,
                EdidManufactureId: targetName.edidManufactureId,
                EdidProductCodeId: targetName.edidProductCodeId,
                MonitorDevicePath: devPath,
                RefreshRateHz: hz));
        }

        return new RawCcdSnapshot
        {
            CapturedAt = DateTimeOffset.Now,
            Paths = paths.Take((int)pathCount).ToArray(),
            Modes = modes.Take((int)modeCount).ToArray(),
            Targets = targets
        };
    }

    private void SaveSnapshotMetadata(RawCcdSnapshot snapshot)
    {
        try
        {
            string? dir = Path.GetDirectoryName(_snapshotMetaPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string json = JsonSerializer.Serialize(new { snapshot.CapturedAt, snapshot.Targets }, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(_snapshotMetaPath, json);
        }
        catch
        {
            // Non-fatal metadata write
        }
    }

    private static string ComputePersistentKey(ushort mfgId, ushort productId, uint connectorInstance, string monitorDevicePath)
    {
        string raw = $"{mfgId:X4}-{productId:X4}-C{connectorInstance}|{monitorDevicePath.ToUpperInvariant()}";
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        return $"MON-{mfgId:X4}-{productId:X4}-{Convert.ToHexString(hash)[..10]}";
    }

    private static string NormalizeMode(string? mode) => (mode ?? "current").Trim().ToLowerInvariant();

    private static string DescribeCcdError(int err, string successMessage) => err switch
    {
        0 => successMessage,
        5 => "ERROR_ACCESS_DENIED (Desktop input/session access required for SetDisplayConfig).",
        31 => "ERROR_GEN_FAILURE (Display driver rejected the requested topology).",
        50 => "ERROR_NOT_SUPPORTED (Requested topology mode is not supported on this GPU/monitor layout).",
        87 => "ERROR_INVALID_PARAMETER (Invalid CCD path/mode flags).",
        1610 => "ERROR_BAD_CONFIGURATION (No matching configuration found).",
        _ => $"SetDisplayConfig returned Win32 error {err}."
    };

    public void Dispose()
    {
        lock (_lock)
        {
            _revertCts?.Cancel();
            _revertCts?.Dispose();
            _revertCts = null;
        }
    }

    // --- CCD (USER32) P/Invoke ---
    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPathArrayElements, out uint numModeInfoArrayElements);

    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(uint flags, ref uint numPathArrayElements, [Out] DisplayConfigPathInfo[] pathArray, ref uint numModeInfoArrayElements, [Out] DisplayConfigModeInfo[] modeInfoArray, IntPtr currentTopologyId);

    [DllImport("user32.dll")]
    private static extern int SetDisplayConfig(uint numPathArrayElements, [In] DisplayConfigPathInfo[]? pathArray, uint numModeInfoArrayElements, [In] DisplayConfigModeInfo[]? modeInfoArray, uint flags);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref DisplayConfigTargetDeviceName requestPacket);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref DisplayConfigSourceDeviceName requestPacket);

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid { public uint LowPart; public int HighPart; }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayConfigRational { public uint Numerator; public uint Denominator; }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayConfigPathSourceInfo { public Luid adapterId; public uint id; public uint modeInfoIdx; public uint statusFlags; }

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
    private struct DisplayConfigPathInfo { public DisplayConfigPathSourceInfo sourceInfo; public DisplayConfigPathTargetInfo targetInfo; public uint flags; }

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
    private struct DisplayConfigDeviceInfoHeader { public int type; public uint size; public Luid adapterId; public uint id; }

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
