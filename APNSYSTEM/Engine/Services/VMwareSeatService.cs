using System.Diagnostics;
using System.IO;

namespace APNSYSTEM.Engine.Services;

public sealed record VMwareStatus(
    bool IsInstalled,
    string? VmrunPath,
    string? VmwareExePath,
    int RunningVmCount,
    IReadOnlyList<string> RunningVmxPaths,
    string Message);

public sealed record VMwareActionResult(
    bool Ok,
    int ExitCode,
    string Output,
    string Error);

/// <summary>
/// Official VMware Workstation seat orchestrator using documented vmrun.exe CLI (-T ws).
/// 100% legal: zero OS patching, zero driver hacking, zero licensing bypass.
/// Pairs cleanly with Linux (free) or properly licensed Windows guest VMs.
/// </summary>
public sealed class VMwareSeatService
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

    public string? FindVmrunPath() => VmrunCandidates.FirstOrDefault(File.Exists);

    public string? FindVmwareExePath() => VmwareCandidates.FirstOrDefault(File.Exists);

    public VMwareStatus GetStatus()
    {
        string? vmrun = FindVmrunPath();
        string? vmware = FindVmwareExePath();

        if (vmrun is null)
        {
            return new VMwareStatus(
                IsInstalled: false,
                VmrunPath: null,
                VmwareExePath: vmware,
                RunningVmCount: 0,
                RunningVmxPaths: [],
                Message: "VMware Workstation (vmrun.exe) not found.");
        }

        VMwareActionResult listResult = RunVmrun(vmrun, "-T ws list");
        if (!listResult.Ok)
        {
            return new VMwareStatus(
                IsInstalled: true,
                VmrunPath: vmrun,
                VmwareExePath: vmware,
                RunningVmCount: 0,
                RunningVmxPaths: [],
                Message: $"vmrun detected, list returned error: {listResult.Error}");
        }

        var vmxList = new List<string>();
        foreach (string rawLine in listResult.Output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string line = rawLine.Trim();
            if (line.EndsWith(".vmx", StringComparison.OrdinalIgnoreCase))
            {
                vmxList.Add(line);
            }
        }

        return new VMwareStatus(
            IsInstalled: true,
            VmrunPath: vmrun,
            VmwareExePath: vmware,
            RunningVmCount: vmxList.Count,
            RunningVmxPaths: vmxList,
            Message: $"VMware Workstation ready. Running VMs: {vmxList.Count}.");
    }

    public VMwareActionResult StartVm(string vmxPath, bool showGui = true)
    {
        if (!File.Exists(vmxPath))
        {
            return new VMwareActionResult(false, 2, string.Empty, $"VMX file not found: {vmxPath}");
        }

        string? vmrun = FindVmrunPath();
        if (vmrun is null)
        {
            return new VMwareActionResult(false, 2, string.Empty, "vmrun.exe not installed.");
        }

        string mode = showGui ? "gui" : "nogui";
        return RunVmrun(vmrun, $"-T ws start \"{vmxPath}\" {mode}");
    }

    public VMwareActionResult StopVm(string vmxPath, bool soft = true)
    {
        string? vmrun = FindVmrunPath();
        if (vmrun is null)
        {
            return new VMwareActionResult(false, 2, string.Empty, "vmrun.exe not installed.");
        }

        string mode = soft ? "soft" : "hard";
        return RunVmrun(vmrun, $"-T ws stop \"{vmxPath}\" {mode}");
    }

    public VMwareActionResult SuspendVm(string vmxPath)
    {
        string? vmrun = FindVmrunPath();
        if (vmrun is null)
        {
            return new VMwareActionResult(false, 2, string.Empty, "vmrun.exe not installed.");
        }

        return RunVmrun(vmrun, $"-T ws suspend \"{vmxPath}\" soft");
    }

    public VMwareActionResult CreateSnapshot(string vmxPath, string snapshotName = "CleanBaseline")
    {
        string? vmrun = FindVmrunPath();
        if (vmrun is null)
            return new VMwareActionResult(false, 2, string.Empty, "vmrun.exe not installed.");
        if (!File.Exists(vmxPath))
            return new VMwareActionResult(false, 2, string.Empty, $"VMX file not found: {vmxPath}");

        return RunVmrun(vmrun, $"-T ws snapshot \"{vmxPath}\" \"{snapshotName}\"");
    }

    public VMwareActionResult RevertToSnapshot(string vmxPath, string snapshotName = "CleanBaseline")
    {
        string? vmrun = FindVmrunPath();
        if (vmrun is null)
            return new VMwareActionResult(false, 2, string.Empty, "vmrun.exe not installed.");
        if (!File.Exists(vmxPath))
            return new VMwareActionResult(false, 2, string.Empty, $"VMX file not found: {vmxPath}");

        return RunVmrun(vmrun, $"-T ws revertToSnapshot \"{vmxPath}\" \"{snapshotName}\"");
    }

    public VMwareActionResult ListSnapshots(string vmxPath)
    {
        string? vmrun = FindVmrunPath();
        if (vmrun is null)
            return new VMwareActionResult(false, 2, string.Empty, "vmrun.exe not installed.");
        if (!File.Exists(vmxPath))
            return new VMwareActionResult(false, 2, string.Empty, $"VMX file not found: {vmxPath}");

        return RunVmrun(vmrun, $"-T ws listSnapshots \"{vmxPath}\"");
    }

    /// <summary>
    /// Safely backs up the .vmx file (.vmx.bak) and writes USB HID auto-connect rules
    /// so assigned seat keyboard/mouse route exclusively into the seat VM (zero ghost cursor).
    /// </summary>
    public VMwareActionResult ApplyUsbAutoConnectRules(
        string vmxPath,
        IReadOnlyList<(string VendorId, string ProductId)> usbDevices,
        bool fullScreenAtPowerOn = true)
    {
        if (!File.Exists(vmxPath))
            return new VMwareActionResult(false, 2, string.Empty, $"VMX file not found: {vmxPath}");

        try
        {
            string backupPath = vmxPath + ".bak";
            File.Copy(vmxPath, backupPath, overwrite: true);

            var lines = File.ReadAllLines(vmxPath)
                .Where(l =>
                    !l.TrimStart().StartsWith("usb.generic.allowHID", StringComparison.OrdinalIgnoreCase) &&
                    !l.TrimStart().StartsWith("usb.autoConnect.device", StringComparison.OrdinalIgnoreCase) &&
                    !l.TrimStart().StartsWith("gui.fullScreenAtPowerOn", StringComparison.OrdinalIgnoreCase))
                .ToList();

            lines.Add("usb.generic.allowHID = \"TRUE\"");
            if (fullScreenAtPowerOn)
            {
                lines.Add("gui.fullScreenAtPowerOn = \"TRUE\"");
            }

            for (int i = 0; i < usbDevices.Count; i++)
            {
                var (vid, pid) = usbDevices[i];
                lines.Add($"usb.autoConnect.device{i} = \"vid:{vid.ToLowerInvariant()} pid:{pid.ToLowerInvariant()}\"");
            }

            File.WriteAllLines(vmxPath, lines);
            return new VMwareActionResult(true, 0, $"Updated {vmxPath} with {usbDevices.Count} USB auto-connect rule(s). Backup: {backupPath}", string.Empty);
        }
        catch (Exception ex)
        {
            return new VMwareActionResult(false, -1, string.Empty, ex.Message);
        }
    }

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

    private static VMwareActionResult RunVmrun(string vmrunPath, string arguments)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = vmrunPath,
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            using Process? proc = Process.Start(psi);
            if (proc is null)
            {
                return new VMwareActionResult(false, -1, string.Empty, "Failed to spawn vmrun.exe.");
            }

            string stdout = proc.StandardOutput.ReadToEnd();
            string stderr = proc.StandardError.ReadToEnd();
            proc.WaitForExit(30000);

            return new VMwareActionResult(
                Ok: proc.ExitCode == 0,
                ExitCode: proc.ExitCode,
                Output: stdout.Trim(),
                Error: stderr.Trim());
        }
        catch (Exception ex)
        {
            return new VMwareActionResult(false, -1, string.Empty, ex.Message);
        }
    }
}
