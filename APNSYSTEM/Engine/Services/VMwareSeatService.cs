using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using APNSYSTEM.Engine.VMware;
using APNSYSTEM.Models;
using APNSYSTEM.Services;
using Microsoft.Win32;

namespace APNSYSTEM.Engine.Services;

public sealed record VMwareStatus(
    bool IsInstalled,
    string? VmrunPath,
    string? VmwareExePath,
    int RunningVmCount,
    IReadOnlyList<string> RunningVmxPaths,
    IReadOnlyList<string> DiscoveredVmxPaths,
    string Message);

public sealed record VMwareActionResult(
    bool Ok,
    int ExitCode,
    string Output,
    string Error);

public sealed record VMwareUsbBindingSummary(
    string DeviceKind,
    string RawDeviceId,
    string VendorId,
    string ProductId,
    bool HasModelCollisionWarning);

public sealed record VMwareVmxInspection(
    string VmxPath,
    string DisplayName,
    string GuestOs,
    int MemoryMb,
    int VirtualCpus,
    bool IsLocked,
    bool IsEncrypted,
    bool FullScreenAtPowerOn,
    bool AllowHid,
    IReadOnlyList<string> UsbAutoConnectRules);

/// <summary>
/// Production-grade VMware Workstation Seat Orchestrator (official vmrun.exe -T ws + atomic VMX editor).
/// Features:
/// - Registry + Program Files auto-detection of vmrun.exe / vmware.exe
/// - Automatic .vmx discovery across common lab folders
/// - Deadlock-free async process runner with timeout & stdout/stderr drain
/// - Atomic .vmx patching with .lck safety check & .vmx.bak backups
/// - Exact VID:PID USB HID passthrough binding + duplicate-model collision detection
/// - Linked clone builder & baseline snapshot create / list / revert / delete
/// - Student hardening (disable drag-drop / clipboard host leakage)
/// - Multi-monitor window snapping via VMwareWindowPlacer
/// </summary>
public sealed partial class VMwareSeatService
{
    private static readonly string[] VmrunCandidates =
    [
        @"C:\Program Files (x86)\VMware\VMware Workstation\vmrun.exe",
        @"C:\Program Files\VMware\VMware Workstation\vmrun.exe"
    ];

    private static readonly string[] VmwareCandidates =
    [
        @"C:\Program Files (x86)\VMware\VMware Workstation\vmware.exe",
        @"C:\Program Files\VMware\VMware Workstation\vmware.exe"
    ];

    private static readonly string[] VmplayerCandidates =
    [
        @"C:\Program Files (x86)\VMware\VMware Workstation\vmplayer.exe",
        @"C:\Program Files\VMware\VMware Workstation\vmplayer.exe"
    ];

    private static readonly string[] VmcliCandidates =
    [
        @"C:\Program Files (x86)\VMware\VMware Workstation\vmcli.exe",
        @"C:\Program Files\VMware\VMware Workstation\vmcli.exe"
    ];

    private readonly VMwareWindowPlacer _windowPlacer = new();

    public string? FindVmrunPath() => FindBinary("vmrun.exe", VmrunCandidates);

    public string? FindVmwareExePath() => FindBinary("vmware.exe", VmwareCandidates);

    public string? FindVmplayerExePath() => FindBinary("vmplayer.exe", VmplayerCandidates);

    public string? FindVmcliExePath() => FindBinary("vmcli.exe", VmcliCandidates);

    public VMwareStatus GetStatus() => GetStatusAsync().GetAwaiter().GetResult();

    public async Task<VMwareStatus> GetStatusAsync(CancellationToken ct = default)
    {
        string? vmrun = FindVmrunPath();
        string? vmware = FindVmwareExePath();
        IReadOnlyList<string> discovered = DiscoverLocalVmxFiles();

        if (vmrun is null)
        {
            return new VMwareStatus(
                IsInstalled: false,
                VmrunPath: null,
                VmwareExePath: vmware,
                RunningVmCount: 0,
                RunningVmxPaths: [],
                DiscoveredVmxPaths: discovered,
                Message: "VMware Workstation (vmrun.exe) not found.");
        }

        VMwareActionResult listResult = await RunVmrunAsync(vmrun, "-T ws list", timeoutMs: 15000, ct).ConfigureAwait(false);
        if (!listResult.Ok)
        {
            return new VMwareStatus(
                IsInstalled: true,
                VmrunPath: vmrun,
                VmwareExePath: vmware,
                RunningVmCount: 0,
                RunningVmxPaths: [],
                DiscoveredVmxPaths: discovered,
                Message: $"vmrun ready, list error: {listResult.Error}");
        }

        var running = listResult.Output
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => l.EndsWith(".vmx", StringComparison.OrdinalIgnoreCase))
            .ToList();

        return new VMwareStatus(
            IsInstalled: true,
            VmrunPath: vmrun,
            VmwareExePath: vmware,
            RunningVmCount: running.Count,
            RunningVmxPaths: running,
            DiscoveredVmxPaths: discovered,
            Message: $"VMware Workstation ready | Running: {running.Count} | Discovered: {discovered.Count} VMX");
    }

    public IReadOnlyList<string> DiscoverLocalVmxFiles()
    {
        var roots = new List<string>
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Virtual Machines"),
            @"C:\APNSYSTEM\VMs"
        };

        // Auto-scan EVERY ready fixed drive (C:, D:, G:, H:, etc.) so VMs on separate disks are always found
        try
        {
            foreach (DriveInfo drive in DriveInfo.GetDrives())
            {
                if (drive.DriveType == DriveType.Fixed && drive.IsReady)
                {
                    roots.Add(drive.RootDirectory.FullName);
                }
            }
        }
        catch
        {
            // Ignore drive enumeration faults
        }

        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(root)) continue;
            try
            {
                foreach (string file in EnumerateVmxSafe(root, maxDepth: 3))
                {
                    found.Add(Path.GetFullPath(file));
                }
            }
            catch
            {
                // Skip inaccessible folders silently
            }
        }

        return found.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public VMwareVmxInspection? InspectVmx(string vmxPath)
    {
        if (!File.Exists(vmxPath)) return null;
        try
        {
            VmxDocument doc = VmxDocument.Load(vmxPath);
            var all = doc.GetAll();
            int memMb = int.TryParse(doc.Get("memsize"), out int m) ? m : 0;
            int vcpus = int.TryParse(doc.Get("numvcpus"), out int c) ? c : 1;
            bool fullScreen = string.Equals(doc.Get("gui.fullScreenAtPowerOn"), "TRUE", StringComparison.OrdinalIgnoreCase);
            bool allowHid = string.Equals(doc.Get("usb.generic.allowHID"), "TRUE", StringComparison.OrdinalIgnoreCase);
            bool isEncrypted = !string.IsNullOrWhiteSpace(doc.Get("encryption.keySafe"))
                            || string.Equals(doc.Get("encryption.data"), "TRUE", StringComparison.OrdinalIgnoreCase);
            var usbRules = all
                .Where(kv => kv.Key.StartsWith("usb.autoConnect.device", StringComparison.OrdinalIgnoreCase))
                .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                .Select(kv => $"{kv.Key} = {kv.Value}")
                .ToList();

            return new VMwareVmxInspection(
                VmxPath: vmxPath,
                DisplayName: doc.Get("displayName") ?? Path.GetFileNameWithoutExtension(vmxPath),
                GuestOs: doc.Get("guestOS") ?? "unknown",
                MemoryMb: memMb,
                VirtualCpus: vcpus,
                IsLocked: VmxDocument.IsVmLocked(vmxPath),
                IsEncrypted: isEncrypted,
                FullScreenAtPowerOn: fullScreen,
                AllowHid: allowHid,
                UsbAutoConnectRules: usbRules);
        }
        catch
        {
            return null;
        }
    }

    // --- Lifecycle Operations ---

    public VMwareActionResult StartVm(string vmxPath, bool showGui = true)
        => StartVmAsync(vmxPath, showGui).GetAwaiter().GetResult();

    public Task<VMwareActionResult> StartVmAsync(string vmxPath, bool showGui = true, CancellationToken ct = default)
        => ExecuteForVmxAsync(vmxPath, $"start \"{vmxPath}\" {(showGui ? "gui" : "nogui")}", timeoutMs: 60000, ct);

    public VMwareActionResult StopVm(string vmxPath, bool soft = true)
        => StopVmAsync(vmxPath, soft).GetAwaiter().GetResult();

    public Task<VMwareActionResult> StopVmAsync(string vmxPath, bool soft = true, CancellationToken ct = default)
        => ExecuteForVmxAsync(vmxPath, $"stop \"{vmxPath}\" {(soft ? "soft" : "hard")}", timeoutMs: 60000, ct);

    public Task<VMwareActionResult> ResetVmAsync(string vmxPath, bool soft = true, CancellationToken ct = default)
        => ExecuteForVmxAsync(vmxPath, $"reset \"{vmxPath}\" {(soft ? "soft" : "hard")}", timeoutMs: 45000, ct);

    public VMwareActionResult SuspendVm(string vmxPath)
        => SuspendVmAsync(vmxPath).GetAwaiter().GetResult();

    public Task<VMwareActionResult> SuspendVmAsync(string vmxPath, CancellationToken ct = default)
        => ExecuteForVmxAsync(vmxPath, $"suspend \"{vmxPath}\" soft", timeoutMs: 60000, ct);

    // --- Snapshot Operations ---

    public VMwareActionResult CreateSnapshot(string vmxPath, string snapshotName = "CleanBaseline")
        => CreateSnapshotAsync(vmxPath, snapshotName).GetAwaiter().GetResult();

    public Task<VMwareActionResult> CreateSnapshotAsync(string vmxPath, string snapshotName = "CleanBaseline", CancellationToken ct = default)
        => ExecuteForVmxAsync(vmxPath, $"snapshot \"{vmxPath}\" \"{snapshotName}\"", timeoutMs: 120000, ct);

    public VMwareActionResult RevertToSnapshot(string vmxPath, string snapshotName = "CleanBaseline")
        => RevertToSnapshotAsync(vmxPath, snapshotName).GetAwaiter().GetResult();

    public Task<VMwareActionResult> RevertToSnapshotAsync(string vmxPath, string snapshotName = "CleanBaseline", CancellationToken ct = default)
        => ExecuteForVmxAsync(vmxPath, $"revertToSnapshot \"{vmxPath}\" \"{snapshotName}\"", timeoutMs: 90000, ct);

    public Task<VMwareActionResult> DeleteSnapshotAsync(string vmxPath, string snapshotName, CancellationToken ct = default)
        => ExecuteForVmxAsync(vmxPath, $"deleteSnapshot \"{vmxPath}\" \"{snapshotName}\"", timeoutMs: 90000, ct);

    public VMwareActionResult ListSnapshots(string vmxPath)
        => ListSnapshotsAsync(vmxPath).GetAwaiter().GetResult();

    public Task<VMwareActionResult> ListSnapshotsAsync(string vmxPath, CancellationToken ct = default)
        => ExecuteForVmxAsync(vmxPath, $"listSnapshots \"{vmxPath}\"", timeoutMs: 20000, ct);

    // --- Linked Clone Engine (SSD-Saving Multi-Seat Scaling) ---

    public async Task<VMwareActionResult> CreateLinkedCloneAsync(
        string sourceVmxPath,
        string destinationVmxPath,
        string cloneName,
        string snapshotName = "CleanBaseline",
        CancellationToken ct = default)
    {
        string? vmrun = FindVmrunPath();
        if (vmrun is null) return new VMwareActionResult(false, 2, string.Empty, "vmrun.exe not installed.");
        if (!File.Exists(sourceVmxPath)) return new VMwareActionResult(false, 2, string.Empty, $"Source VMX not found: {sourceVmxPath}");

        string? destDir = Path.GetDirectoryName(destinationVmxPath);
        if (!string.IsNullOrWhiteSpace(destDir)) Directory.CreateDirectory(destDir);

        string args = $"-T ws {BuildAuthArgs()}clone \"{sourceVmxPath}\" \"{destinationVmxPath}\" linked -snapshot=\"{snapshotName}\" -cloneName=\"{cloneName}\"";
        return await RunVmrunAsync(vmrun, args, timeoutMs: 180000, ct).ConfigureAwait(false);
    }

    // --- USB HID Binding & Student Hardening ---

    public IReadOnlyList<VMwareUsbBindingSummary> BuildUsbBindingsForSeat(
        SeatConfig targetSeat,
        IEnumerable<SeatConfig> allSeats)
    {
        var allOtherPairs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (SeatConfig s in allSeats.Where(x => x.SeatNumber != targetSeat.SeatNumber))
        {
            if (TryParseVidPid(s.KeyboardDeviceId, out string kv, out string kp)) allOtherPairs.Add($"{kv}:{kp}");
            if (TryParseVidPid(s.MouseDeviceId, out string mv, out string mp)) allOtherPairs.Add($"{mv}:{mp}");
        }

        var result = new List<VMwareUsbBindingSummary>();
        if (TryParseVidPid(targetSeat.KeyboardDeviceId, out string kbVid, out string kbPid))
        {
            result.Add(new VMwareUsbBindingSummary(
                "Keyboard",
                targetSeat.KeyboardDeviceId!,
                kbVid,
                kbPid,
                allOtherPairs.Contains($"{kbVid}:{kbPid}")));
        }

        if (TryParseVidPid(targetSeat.MouseDeviceId, out string mVid, out string mPid))
        {
            result.Add(new VMwareUsbBindingSummary(
                "Mouse",
                targetSeat.MouseDeviceId!,
                mVid,
                mPid,
                allOtherPairs.Contains($"{mVid}:{mPid}")));
        }

        return result;
    }

    public VMwareActionResult ApplySeatConfigurationToVmx(
        string vmxPath,
        string seatDisplayName,
        IReadOnlyList<(string VendorId, string ProductId)> usbDevices,
        bool fullScreenAtPowerOn = true,
        bool hardenForStudent = true,
        int? memoryMb = null,
        int? vcpuCount = null)
    {
        if (!File.Exists(vmxPath))
        {
            return new VMwareActionResult(false, 2, string.Empty, $"VMX file not found: {vmxPath}");
        }

        try
        {
            VmxDocument doc = VmxDocument.Load(vmxPath);

            if (!string.IsNullOrWhiteSpace(seatDisplayName))
            {
                doc.Set("displayName", seatDisplayName);
            }

            if (memoryMb.HasValue && memoryMb.Value >= 1024)
            {
                doc.Set("memsize", memoryMb.Value.ToString());
            }

            if (vcpuCount.HasValue && vcpuCount.Value >= 1)
            {
                doc.Set("numvcpus", vcpuCount.Value.ToString());
            }

            // USB HID passthrough rules (deduplicated VID:PID)
            doc.RemoveByPrefix("usb.autoConnect.device");
            doc.Set("usb.generic.allowHID", "TRUE");
            doc.Set("usb.generic.allowLastHID", "TRUE");

            var uniqueDevices = usbDevices
                .Select(d => (Vid: d.VendorId.ToLowerInvariant(), Pid: d.ProductId.ToLowerInvariant()))
                .Distinct()
                .ToList();

            for (int i = 0; i < uniqueDevices.Count; i++)
            {
                doc.Set($"usb.autoConnect.device{i}", $"vid:{uniqueDevices[i].Vid} pid:{uniqueDevices[i].Pid}");
            }

            // Display & performance defaults
            doc.Set("gui.fullScreenAtPowerOn", fullScreenAtPowerOn ? "TRUE" : "FALSE");
            doc.Set("mks.enable3d", "TRUE");
            doc.Set("msg.autoAnswer", "TRUE");

            // Student workspace hardening (blocks accidental host drag-drop / clipboard leaks)
            if (hardenForStudent)
            {
                doc.Set("isolation.tools.dnd.disable", "TRUE");
                doc.Set("isolation.tools.copy.disable", "TRUE");
                doc.Set("isolation.tools.paste.disable", "TRUE");
                doc.Set("isolation.tools.hgfs.disable", "TRUE");
            }
            else
            {
                doc.Set("isolation.tools.dnd.disable", "FALSE");
                doc.Set("isolation.tools.copy.disable", "FALSE");
                doc.Set("isolation.tools.paste.disable", "FALSE");
            }

            doc.SaveAtomic(createBackup: true);

            return new VMwareActionResult(
                Ok: true,
                ExitCode: 0,
                Output: $"Patched '{Path.GetFileName(vmxPath)}' ({uniqueDevices.Count} unique USB rule(s), FullScreen={fullScreenAtPowerOn}, Hardened={hardenForStudent}). Backup: .vmx.bak",
                Error: string.Empty);
        }
        catch (Exception ex)
        {
            return new VMwareActionResult(false, -1, string.Empty, ex.Message);
        }
    }

    // Kept for backwards compatibility with earlier callers
    public VMwareActionResult ApplyUsbAutoConnectRules(
        string vmxPath,
        IReadOnlyList<(string VendorId, string ProductId)> usbDevices,
        bool fullScreenAtPowerOn = true)
        => ApplySeatConfigurationToVmx(vmxPath, string.Empty, usbDevices, fullScreenAtPowerOn, hardenForStudent: false);

    // --- Monitor Launch & Placement ---

    public bool LaunchFullscreen(string vmxPath)
    {
        string? vmware = FindVmwareExePath();
        if (vmware is null || !File.Exists(vmxPath))
        {
            return false;
        }

        Process.Start(new ProcessStartInfo
        {
            FileName = vmware,
            Arguments = $"-X \"{vmxPath}\"",
            UseShellExecute = true
        });
        return true;
    }

    /// <summary>
    /// Safely removes a stale .vmx.lck folder ONLY when vmrun confirms the VM is NOT running
    /// and no idle vmware-vmx process holds it. Prevents the annoying "Take Ownership" dialog.
    /// </summary>
    public async Task<bool> TryClearStaleLockAsync(string vmxPath, CancellationToken ct = default)
    {
        string lockDir = vmxPath + ".lck";
        if (!Directory.Exists(lockDir) && !File.Exists(lockDir))
        {
            return false;
        }

        // Never delete a lock if any vmware-vmx process is running this VM
        VMwareStatus status = await GetStatusAsync(ct).ConfigureAwait(false);
        bool isRunning = status.RunningVmxPaths.Any(p => string.Equals(p, vmxPath, StringComparison.OrdinalIgnoreCase));
        if (isRunning)
        {
            return false;
        }

        // Also skip if any vmware.exe GUI process is open (may actively hold the lock)
        if (Process.GetProcessesByName("vmware").Length > 0)
        {
            return false;
        }

        try
        {
            if (Directory.Exists(lockDir)) Directory.Delete(lockDir, recursive: true);
            else if (File.Exists(lockDir)) File.Delete(lockDir);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public async Task<VMwareActionResult> LaunchOnMonitorAsync(
        string vmxPath,
        MonitorBounds targetMonitor,
        bool startIfStopped = true,
        CancellationToken ct = default)
    {
        if (!File.Exists(vmxPath))
        {
            return new VMwareActionResult(false, 2, string.Empty, $"VMX file not found: {vmxPath}");
        }

        await TryClearStaleLockAsync(vmxPath, ct).ConfigureAwait(false);
        string displayName = InspectVmx(vmxPath)?.DisplayName ?? Path.GetFileNameWithoutExtension(vmxPath);

        // Prefer dedicated vmplayer.exe process per VM so two VMs with the same displayName
        // NEVER collapse into tabs inside a single vmware.exe window!
        string? vmplayer = FindVmplayerExePath();
        if (vmplayer is not null && startIfStopped)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = vmplayer,
                    Arguments = $"\"{vmxPath}\"",
                    UseShellExecute = true
                };

                using Process? proc = Process.Start(psi);
                if (proc is not null)
                {
                    bool placedByPid = await Task.Run(
                        () => _windowPlacer.PlaceProcessWindowOnMonitor(proc.Id, targetMonitor, timeoutMs: 18000),
                        ct).ConfigureAwait(false);

                    if (placedByPid)
                    {
                        return new VMwareActionResult(
                            true,
                            0,
                            $"Launched dedicated window (PID {proc.Id}) for '{displayName}' on {targetMonitor.DeviceName} ({targetMonitor.Width}x{targetMonitor.Height}).",
                            string.Empty);
                    }
                }
            }
            catch
            {
                // Fall back to vmrun + title-based placement below
            }
        }

        if (startIfStopped)
        {
            VMwareStatus status = await GetStatusAsync(ct).ConfigureAwait(false);
            bool alreadyRunning = status.RunningVmxPaths.Any(p => string.Equals(p, vmxPath, StringComparison.OrdinalIgnoreCase));
            if (!alreadyRunning)
            {
                VMwareActionResult startRes = await StartVmAsync(vmxPath, showGui: true, ct).ConfigureAwait(false);
                if (!startRes.Ok)
                {
                    return startRes;
                }
            }
        }

        bool placed = await Task.Run(() => _windowPlacer.PlaceVmWindowOnMonitor(displayName, targetMonitor, timeoutMs: 12000), ct).ConfigureAwait(false);
        return placed
            ? new VMwareActionResult(true, 0, $"VM '{displayName}' placed on {targetMonitor.DeviceName} ({targetMonitor.Width}x{targetMonitor.Height}).", string.Empty)
            : new VMwareActionResult(false, 1, string.Empty, $"VM started, but GUI window '{displayName}' could not be matched within 12s.");
    }

    // --- Helpers ---

    public static bool TryParseVidPid(string? deviceId, out string vendorId, out string productId)
    {
        vendorId = string.Empty;
        productId = string.Empty;
        if (string.IsNullOrWhiteSpace(deviceId)) return false;

        Match m = VidPidRegex().Match(deviceId);
        if (!m.Success) return false;

        vendorId = m.Groups[1].Value.ToUpperInvariant();
        productId = m.Groups[2].Value.ToUpperInvariant();
        return true;
    }

    private string? _vmPassword;

    /// <summary>
    /// Sets the optional in-memory VMware encryption password passed via `-vp` to vmrun.exe.
    /// Never written to disk or audit logs.
    /// </summary>
    public void SetSessionPassword(string? password)
    {
        _vmPassword = string.IsNullOrEmpty(password) ? null : password;
    }

    private string BuildAuthArgs()
        => _vmPassword is null ? string.Empty : $"-vp \"{_vmPassword.Replace("\"", "\\\"")}\" ";

    private async Task<VMwareActionResult> ExecuteForVmxAsync(string vmxPath, string subCommand, int timeoutMs, CancellationToken ct)
    {
        string? vmrun = FindVmrunPath();
        if (vmrun is null) return new VMwareActionResult(false, 2, string.Empty, "vmrun.exe not installed.");
        if (!File.Exists(vmxPath)) return new VMwareActionResult(false, 2, string.Empty, $"VMX file not found: {vmxPath}");
        return await RunVmrunAsync(vmrun, $"-T ws {BuildAuthArgs()}{subCommand}", timeoutMs, ct).ConfigureAwait(false);
    }

    private static async Task<VMwareActionResult> RunVmrunAsync(string vmrunPath, string arguments, int timeoutMs, CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = vmrunPath,
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            using Process? proc = Process.Start(psi);
            if (proc is null)
            {
                return new VMwareActionResult(false, -1, string.Empty, "Failed to spawn vmrun.exe.");
            }

            // Close stdin immediately so encrypted VMs fail fast with a clear prompt error instead of hanging 60-180s
            try { proc.StandardInput.Close(); } catch { }

            // Drain stdout & stderr concurrently to avoid buffer deadlocks on large vmrun output
            Task<string> outTask = proc.StandardOutput.ReadToEndAsync(ct);
            Task<string> errTask = proc.StandardError.ReadToEndAsync(ct);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeoutMs);

            try
            {
                await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return new VMwareActionResult(
                    false,
                    -2,
                    string.Empty,
                    $"vmrun timed out after {timeoutMs / 1000}s. If this VM is encrypted (Win 11 TPM), enter its VMware password in the 'VM Password' box.");
            }

            string stdout = (await outTask.ConfigureAwait(false)).Trim();
            string stderr = (await errTask.ConfigureAwait(false)).Trim();

            if (proc.ExitCode != 0 &&
                (stdout.Contains("password", StringComparison.OrdinalIgnoreCase) ||
                 stderr.Contains("password", StringComparison.OrdinalIgnoreCase) ||
                 stdout.Contains("encrypted", StringComparison.OrdinalIgnoreCase)))
            {
                string detail = string.IsNullOrEmpty(stderr) ? stdout : stderr;
                return new VMwareActionResult(
                    Ok: false,
                    ExitCode: proc.ExitCode,
                    Output: stdout,
                    Error: $"Encrypted VM requires password in 'VM Password' box. ({detail})");
            }

            return new VMwareActionResult(
                Ok: proc.ExitCode == 0,
                ExitCode: proc.ExitCode,
                Output: stdout,
                Error: stderr);
        }
        catch (Exception ex)
        {
            return new VMwareActionResult(false, -1, string.Empty, ex.Message);
        }
    }

    private static string? FindBinary(string exeName, string[] staticCandidates)
    {
        string? hit = staticCandidates.FirstOrDefault(File.Exists);
        if (hit is not null) return hit;

        string[] regPaths =
        [
            @"SOFTWARE\WOW6432Node\VMware, Inc.\VMware Workstation",
            @"SOFTWARE\VMware, Inc.\VMware Workstation"
        ];

        foreach (string regPath in regPaths)
        {
            try
            {
                using RegistryKey? key = Registry.LocalMachine.OpenSubKey(regPath);
                string? installDir = key?.GetValue("InstallPath")?.ToString();
                if (!string.IsNullOrWhiteSpace(installDir))
                {
                    string candidate = Path.Combine(installDir, exeName);
                    if (File.Exists(candidate)) return candidate;
                }
            }
            catch { }
        }

        return null;
    }

    private static IEnumerable<string> EnumerateVmxSafe(string root, int maxDepth)
    {
        var stack = new Stack<(string Dir, int Depth)>();
        stack.Push((root, 0));

        while (stack.Count > 0)
        {
            var (dir, depth) = stack.Pop();
            string[] files = [];
            try { files = Directory.GetFiles(dir, "*.vmx"); } catch { }
            foreach (string f in files) yield return f;

            if (depth >= maxDepth) continue;

            string[] subs = [];
            try { subs = Directory.GetDirectories(dir); } catch { }
            foreach (string sub in subs)
            {
                string name = Path.GetFileName(sub);
                if (name.StartsWith('$') || name.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase) || name.Equals("Windows", StringComparison.OrdinalIgnoreCase))
                    continue;
                stack.Push((sub, depth + 1));
            }
        }
    }

    [GeneratedRegex(@"VID_([0-9A-Fa-f]{4})&PID_([0-9A-Fa-f]{4})", RegexOptions.Compiled)]
    private static partial Regex VidPidRegex();
}
