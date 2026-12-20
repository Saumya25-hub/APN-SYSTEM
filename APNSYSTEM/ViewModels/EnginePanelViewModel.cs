using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using APNSYSTEM.Engine;
using APNSYSTEM.Engine.Ipc;
using APNSYSTEM.Engine.Models;
using APNSYSTEM.Engine.Services;
using APNSYSTEM.Engine.VMware;
using APNSYSTEM.Models;
using APNSYSTEM.Services;

namespace APNSYSTEM.ViewModels;

/// <summary>
/// Connects the WPF Control Panel to the Phase E0-E5 Engine Core (direct + Named Pipe IPC).
/// Enforces the explicit two-step trust gate: UI displays Permission Manifest v1.0 before allowing consent.
/// </summary>
public sealed class EnginePanelViewModel : ObservableObject
{
    private readonly EngineHost _localEngine = new();
    private readonly EngineIpcClient _ipcClient = new();
    private readonly VMwareLabOrchestrator _vmwareLab = new();
    private readonly DeviceService _deviceService = new();
    private Func<IReadOnlyList<SeatConfig>>? _seatConfigProvider;

    private string _serviceStatus = "Checking service...";
    private bool _serviceConnected;
    private bool _consentGranted;
    private string _consentSummary = "Consent not granted (Read-only mode)";
    private string _manifestVersion = PermissionConsentService.CurrentManifestVersion;
    private string _manifestSha256 = string.Empty;
    private string _recommendedBackend = "Not scanned yet";
    private string _backendSummary = "Click 'Run Deep Scan' to analyze this PC.";
    private string _osInfo = "-";
    private string _hyperVState = "-";
    private string _safeBypassState = "-";
    private string _lastActionMessage = "Ready.";
    private bool _hasAsterConflict;
    private string _asterConflictText = string.Empty;
    private string _vmwareStatus = "Checking VMware Workstation...";
    private string _seat2VmxPath = string.Empty;
    private string _vmxInspectionSummary = "Select or discover a .vmx file to inspect RAM, vCPU, lock state, and USB rules.";
    private string _snapshotName = "CleanBaseline";
    private bool _hardenVmForStudent = true;
    private bool _vmAutoFullScreen = true;
    private bool _isVmBusy;

    public ObservableCollection<PermissionItem> Permissions { get; } = [];
    public ObservableCollection<string> Warnings { get; } = [];
    public ObservableCollection<string> NextActions { get; } = [];
    public ObservableCollection<string> AuditLines { get; } = [];
    public ObservableCollection<string> DiscoveredVmxFiles { get; } = [];

    public string ServiceStatus { get => _serviceStatus; private set => SetProperty(ref _serviceStatus, value); }
    public bool ServiceConnected { get => _serviceConnected; private set => SetProperty(ref _serviceConnected, value); }
    public bool ConsentGranted { get => _consentGranted; private set => SetProperty(ref _consentGranted, value); }
    public string ConsentSummary { get => _consentSummary; private set => SetProperty(ref _consentSummary, value); }
    public string ManifestVersion { get => _manifestVersion; private set => SetProperty(ref _manifestVersion, value); }
    public string ManifestSha256 { get => _manifestSha256; private set => SetProperty(ref _manifestSha256, value); }
    public string RecommendedBackend { get => _recommendedBackend; private set => SetProperty(ref _recommendedBackend, value); }
    public string BackendSummary { get => _backendSummary; private set => SetProperty(ref _backendSummary, value); }
    public string OsInfo { get => _osInfo; private set => SetProperty(ref _osInfo, value); }
    public string HyperVState { get => _hyperVState; private set => SetProperty(ref _hyperVState, value); }
    public string SafeBypassState { get => _safeBypassState; private set => SetProperty(ref _safeBypassState, value); }
    public string LastActionMessage { get => _lastActionMessage; private set => SetProperty(ref _lastActionMessage, value); }
    public bool HasAsterConflict { get => _hasAsterConflict; private set => SetProperty(ref _hasAsterConflict, value); }
    public string AsterConflictText { get => _asterConflictText; private set => SetProperty(ref _asterConflictText, value); }
    public string VMwareStatus { get => _vmwareStatus; private set => SetProperty(ref _vmwareStatus, value); }
    public string Seat2VmxPath
    {
        get => _seat2VmxPath;
        set
        {
            if (SetProperty(ref _seat2VmxPath, value))
            {
                InspectSelectedVmx();
            }
        }
    }
    public string VmxInspectionSummary { get => _vmxInspectionSummary; private set => SetProperty(ref _vmxInspectionSummary, value); }
    public string SnapshotName { get => _snapshotName; set => SetProperty(ref _snapshotName, value); }
    public bool HardenVmForStudent { get => _hardenVmForStudent; set => SetProperty(ref _hardenVmForStudent, value); }
    public bool VmAutoFullScreen { get => _vmAutoFullScreen; set => SetProperty(ref _vmAutoFullScreen, value); }
    public bool IsVmBusy { get => _isVmBusy; private set => SetProperty(ref _isVmBusy, value); }
    public string? CurrentVmPassword { get; private set; }

    public void SetVmPassword(string? password)
    {
        CurrentVmPassword = string.IsNullOrEmpty(password) ? null : password;
        _vmwareLab.Service.SetSessionPassword(password);
    }

    public RelayCommand RunDeepScanCommand { get; }
    public RelayCommand CheckServiceCommand { get; }
    public RelayCommand GrantConsentCommand { get; }
    public RelayCommand RevokeConsentCommand { get; }
    public RelayCommand RefreshAuditCommand { get; }
    public RelayCommand ValidateDisplayCommand { get; }
    public RelayCommand EnableHyperVCommand { get; }
    public RelayCommand InstallServiceCommand { get; }
    public RelayCommand EmergencyRestoreCommand { get; }
    public RelayCommand CheckVMwareCommand { get; }
    public RelayCommand BrowseVmxCommand { get; }
    public RelayCommand ApplyUsbToVmxCommand { get; }
    public RelayCommand StartVMwareSeatCommand { get; }
    public RelayCommand LaunchOnMonitorCommand { get; }
    public RelayCommand FullscreenVMwareSeatCommand { get; }
    public RelayCommand ResetVMwareSeatCommand { get; }
    public RelayCommand StopVMwareSeatCommand { get; }
    public RelayCommand SaveSnapshotCommand { get; }
    public RelayCommand RevertSnapshotCommand { get; }
    public RelayCommand ListSnapshotsCommand { get; }
    public RelayCommand CreateLinkedCloneCommand { get; }

    public EnginePanelViewModel()
    {
        ManifestSha256 = _localEngine.ConsentService.ComputeManifestHash();
        foreach (PermissionItem item in _localEngine.ConsentService.Manifest)
        {
            Permissions.Add(item);
        }

        RunDeepScanCommand = new RelayCommand(_ => RunDeepScan());
        CheckServiceCommand = new RelayCommand(_ => _ = CheckServiceAsync());
        GrantConsentCommand = new RelayCommand(_ => GrantConsent());
        RevokeConsentCommand = new RelayCommand(_ => RevokeConsent());
        RefreshAuditCommand = new RelayCommand(_ => RefreshAudit());
        ValidateDisplayCommand = new RelayCommand(_ => _ = ValidateDisplaysAsync());
        EnableHyperVCommand = new RelayCommand(_ => EnableHyperVOneClick());
        InstallServiceCommand = new RelayCommand(_ => InstallServiceOneClick());
        EmergencyRestoreCommand = new RelayCommand(_ => _ = EmergencyRestoreAsync());
        CheckVMwareCommand = new RelayCommand(_ => _ = RefreshVMwareStatusAsync());
        BrowseVmxCommand = new RelayCommand(_ => BrowseVmxFile());
        ApplyUsbToVmxCommand = new RelayCommand(_ => ApplySeat2UsbAndHardening());
        StartVMwareSeatCommand = new RelayCommand(_ => _ = StartVMwareSeatAsync());
        LaunchOnMonitorCommand = new RelayCommand(_ => _ = LaunchOnAssignedMonitorAsync());
        FullscreenVMwareSeatCommand = new RelayCommand(_ => FullscreenVMwareSeat());
        ResetVMwareSeatCommand = new RelayCommand(_ => _ = ResetVMwareSeatAsync());
        StopVMwareSeatCommand = new RelayCommand(_ => _ = StopVMwareSeatAsync());
        SaveSnapshotCommand = new RelayCommand(_ => _ = SaveSnapshotAsync());
        RevertSnapshotCommand = new RelayCommand(_ => _ = RevertSnapshotAsync());
        ListSnapshotsCommand = new RelayCommand(_ => _ = ListSnapshotsAsync());
        CreateLinkedCloneCommand = new RelayCommand(_ => _ = CreateLinkedCloneAsync());

        RefreshConsentState();
        RunDeepScan();
        _ = RefreshVMwareStatusAsync();
        _ = CheckServiceAsync();
    }

    public void AttachSeatConfigProvider(Func<IReadOnlyList<SeatConfig>> provider)
    {
        _seatConfigProvider = provider;
    }

    public void RunDeepScan()
    {
        try
        {
            EngineDiagnosticBundle bundle = _localEngine.RunDiagnosticScan();
            _localEngine.WriteDiagnosticBundle(bundle);

            OsCapabilityReport cap = bundle.Capability;
            OsInfo = $"{cap.Caption} ({cap.DisplayVersion}, Build {cap.BuildNumber}.{cap.UpdateBuildRevision}) — Elevated: {cap.IsElevatedAdmin}";
            var vmms = cap.Services.FirstOrDefault(s => s.Name.Equals("vmms", StringComparison.OrdinalIgnoreCase));
            HyperVState = $"Hypervisor: {cap.HypervisorPresent} | VT-x/SVM: {cap.VirtualizationFirmwareEnabled} | vmms: {vmms?.Status ?? "NotInstalled"}";
            RecommendedBackend = bundle.Verdict.RecommendedBackend.ToString();
            BackendSummary = bundle.Verdict.Summary;

            bool asterActive = cap.Services.Any(s =>
                (s.Name.Equals("MUTENX_SERVICE", StringComparison.OrdinalIgnoreCase) ||
                 s.Name.Equals("MUTESV_SERVICE", StringComparison.OrdinalIgnoreCase)) &&
                s.Status.Equals("Running", StringComparison.OrdinalIgnoreCase));
            HasAsterConflict = asterActive;
            AsterConflictText = asterActive
                ? "CONFLICT: ASTER driver (mutenx.sys) is RUNNING and masking your real USB keyboards/mice as #MUTENX_DEVICE#0000! Open ASTER -> 'Disable the ASTER services' -> Restart PC, then retry."
                : string.Empty;

            Warnings.Clear();
            foreach (string w in bundle.Verdict.Warnings) Warnings.Add(w);

            NextActions.Clear();
            foreach (string a in bundle.Verdict.NextActions) NextActions.Add(a);

            RefreshConsentState();
            RefreshAudit();
            LastActionMessage = $"Deep scan complete at {DateTime.Now:HH:mm:ss}. Exported engine-scan.json.";
        }
        catch (Exception ex)
        {
            LastActionMessage = $"Deep scan failed: {ex.Message}";
        }
    }

    public async Task CheckServiceAsync()
    {
        try
        {
            IpcResponse ping = await _ipcClient.SendAsync(IpcCommands.Ping, timeoutMs: 1200);
            if (ping.Ok)
            {
                ServiceConnected = true;
                ServiceStatus = "Service Connected (Named Pipe OK)";
                IpcResponse safety = await _ipcClient.SendAsync(IpcCommands.GetSafetyState, timeoutMs: 1200);
                if (safety.Ok && safety.Data.HasValue)
                {
                    bool bypass = safety.Data.Value.TryGetProperty("safeBypassMode", out var p) && p.GetBoolean();
                    SafeBypassState = bypass ? "ACTIVE (Safe Bypass Mode)" : "Normal";
                }
            }
            else
            {
                ServiceConnected = false;
                ServiceStatus = $"Service error: {ping.ErrorCode}";
            }
        }
        catch
        {
            ServiceConnected = false;
            ServiceStatus = "Service Offline (Direct Engine Core Active — run install-service.ps1 for Session 0 mode)";
            SafeBypassState = "Service offline";
        }
    }

    private void GrantConsent()
    {
        ConsentRecord record = _localEngine.ConsentService.GrantConsent();
        RefreshConsentState();
        RefreshAudit();
        LastActionMessage = $"Explicit consent granted by {record.GrantedByUser} (Manifest v{record.ManifestVersion}).";
    }

    private void RevokeConsent()
    {
        _localEngine.ConsentService.RevokeConsent();
        RefreshConsentState();
        RefreshAudit();
        LastActionMessage = "Consent revoked. Engine returned to read-only mode.";
    }

    private void RefreshConsentState()
    {
        ConsentRecord? record = _localEngine.ConsentService.LoadConsent();
        ConsentGranted = _localEngine.ConsentService.IsConsentValid(record);
        ConsentSummary = ConsentGranted && record is not null
            ? $"GRANTED by {record.GrantedByUser} at {record.Timestamp:dd MMM HH:mm} (v{record.ManifestVersion})"
            : "NOT GRANTED — Engine remains in read-only mode until you click Allow.";
    }

    private void RefreshAudit()
    {
        AuditLines.Clear();
        try
        {
            string path = _localEngine.ConsentService.AuditLogPath;
            if (!System.IO.File.Exists(path))
            {
                AuditLines.Add("(No audit entries yet)");
                return;
            }

            string[] lines = System.IO.File.ReadAllLines(path);
            foreach (string line in lines.TakeLast(40).Reverse())
            {
                AuditLines.Add(line);
            }
        }
        catch (Exception ex)
        {
            AuditLines.Add($"Could not read audit log: {ex.Message}");
        }
    }

    private async Task ValidateDisplaysAsync()
    {
        try
        {
            IpcResponse resp = await _ipcClient.SendAsync(IpcCommands.ValidateDisplayTopology, new DisplayTopologyActionRequest("current"), timeoutMs: 2500);
            if (resp.Ok && resp.Data.HasValue)
            {
                bool valid = resp.Data.Value.TryGetProperty("valid", out var v) && v.GetBoolean();
                int err = resp.Data.Value.TryGetProperty("win32Error", out var e) ? e.GetInt32() : -1;
                LastActionMessage = valid
                    ? "CCD SDC_VALIDATE (current): PASS (win32Error=0)."
                    : $"CCD SDC_VALIDATE returned win32Error={err}.";
            }
            else
            {
                LastActionMessage = $"Validate failed: {resp.ErrorCode} {resp.ErrorMessage}";
            }
        }
        catch
        {
            LastActionMessage = "Start APNSYSTEM.Service (install-service.ps1 or --console) to run IPC CCD validation.";
        }
    }

    private async Task EmergencyRestoreAsync()
    {
        _localEngine.ConsentService.RevokeConsent();
        if (ServiceConnected)
        {
            try
            {
                await _ipcClient.SendAsync(IpcCommands.EmergencyRestore, timeoutMs: 3000);
            }
            catch
            {
                // Local consent already revoked
            }
        }

        RefreshConsentState();
        RefreshAudit();
        LastActionMessage = "Emergency Restore triggered: consent revoked & Safe Bypass requested.";
    }

    private void EnableHyperVOneClick()
    {
        if (!ConsentGranted)
        {
            MessageBox.Show(
                "Please review the Permission Manifest below and click 'Allow & Grant Consent' first.",
                "APNSYSTEM — Consent Required",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        string? scriptPath = ResolveScriptPath("enable-hyperv.ps1");
        if (scriptPath is null)
        {
            LastActionMessage = "Setup script not found: scripts\\enable-hyperv.ps1";
            return;
        }

        MessageBoxResult choice = MessageBox.Show(
            "This will launch PowerShell as Administrator (UAC prompt) to enable Windows Hyper-V (Microsoft-Hyper-V-All).\n\n" +
            "• YES = Enable Hyper-V AND automatically restart PC (15s countdown)\n" +
            "• NO = Enable Hyper-V ONLY (restart manually later)\n" +
            "• Cancel = Do nothing",
            "APNSYSTEM — 1-Click Hyper-V Setup",
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Question);

        if (choice == MessageBoxResult.Cancel)
        {
            _localEngine.ConsentService.AppendAudit("HYPERV_SETUP_CANCELLED by user dialog");
            LastActionMessage = "Hyper-V setup cancelled.";
            return;
        }

        bool autoRestart = choice == MessageBoxResult.Yes;
        string args = autoRestart
            ? $"-NoProfile -ExecutionPolicy Bypass -File \"{scriptPath}\" -Yes -AutoRestart"
            : $"-NoProfile -ExecutionPolicy Bypass -File \"{scriptPath}\" -Yes";

        RunElevatedPowerShell(args, "HYPERV_SETUP_LAUNCHED", "Hyper-V setup launched in Administrator PowerShell.");
    }

    private void InstallServiceOneClick()
    {
        if (!ConsentGranted)
        {
            MessageBox.Show(
                "Please review the Permission Manifest below and click 'Allow & Grant Consent' first.",
                "APNSYSTEM — Consent Required",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        string? scriptPath = ResolveScriptPath("install-service.ps1");
        if (scriptPath is null)
        {
            LastActionMessage = "Installer script not found: scripts\\install-service.ps1";
            return;
        }

        string serviceExe = ResolveServiceExePath();
        if (!File.Exists(serviceExe))
        {
            MessageBox.Show(
                $"APNSYSTEM.Service.exe not found at:\n{serviceExe}\n\nBuild the solution first.",
                "APNSYSTEM — Service Binary Missing",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        MessageBoxResult confirm = MessageBox.Show(
            "This will launch PowerShell as Administrator (UAC prompt) to register and start the Session 0 Windows Service (APNSYSTEM.Engine) with SY+BA Named Pipe security and crash recovery.\n\nProceed?",
            "APNSYSTEM — 1-Click Service Install",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes)
        {
            return;
        }

        string args = $"-NoProfile -ExecutionPolicy Bypass -File \"{scriptPath}\" -BinaryPath \"{serviceExe}\" -Yes";
        RunElevatedPowerShell(args, "SERVICE_INSTALL_LAUNCHED", "Service installer launched in Administrator PowerShell.");
    }

    private void RunElevatedPowerShell(string arguments, string auditEvent, string successMessage)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = arguments,
                UseShellExecute = true,
                Verb = "runas"
            };

            Process.Start(psi);
            _localEngine.ConsentService.AppendAudit($"{auditEvent} elevated=UAC_PROMPTED");
            RefreshAudit();
            LastActionMessage = successMessage;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            _localEngine.ConsentService.AppendAudit($"{auditEvent}_UAC_DECLINED");
            RefreshAudit();
            LastActionMessage = "Administrator permission (UAC) was declined by user.";
        }
        catch (Exception ex)
        {
            LastActionMessage = $"Failed to launch elevated PowerShell: {ex.Message}";
        }
    }

    private static string? ResolveScriptPath(string fileName)
    {
        string localCandidate = Path.Combine(AppContext.BaseDirectory, "scripts", fileName);
        if (File.Exists(localCandidate)) return localCandidate;

        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string repoCandidate = Path.Combine(dir.FullName, "scripts", fileName);
            if (File.Exists(repoCandidate)) return repoCandidate;
            dir = dir.Parent;
        }

        return null;
    }

    private static string ResolveServiceExePath()
    {
        string sibling = Path.Combine(AppContext.BaseDirectory, "APNSYSTEM.Service.exe");
        if (File.Exists(sibling)) return sibling;

        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string repoCandidate = Path.Combine(dir.FullName, "APNSYSTEM.Service", "bin", "Debug", "net10.0-windows", "APNSYSTEM.Service.exe");
            if (File.Exists(repoCandidate)) return repoCandidate;
            dir = dir.Parent;
        }

        return sibling;
    }

    private async Task RefreshVMwareStatusAsync()
    {
        VMwareStatus status = await _vmwareLab.Service.GetStatusAsync();
        VMwareStatus = status.Message;

        DiscoveredVmxFiles.Clear();
        foreach (string vmx in status.DiscoveredVmxPaths.Union(status.RunningVmxPaths, StringComparer.OrdinalIgnoreCase))
        {
            DiscoveredVmxFiles.Add(vmx);
        }

        if (string.IsNullOrWhiteSpace(Seat2VmxPath) && DiscoveredVmxFiles.Count > 0)
        {
            Seat2VmxPath = DiscoveredVmxFiles[0];
        }
        else
        {
            InspectSelectedVmx();
        }
    }

    private void InspectSelectedVmx()
    {
        if (string.IsNullOrWhiteSpace(Seat2VmxPath) || !File.Exists(Seat2VmxPath))
        {
            VmxInspectionSummary = "No valid .vmx selected yet.";
            return;
        }

        VMwareVmxInspection? info = _vmwareLab.Service.InspectVmx(Seat2VmxPath);
        if (info is null)
        {
            VmxInspectionSummary = "Could not parse selected .vmx file.";
            return;
        }

        string usbText = info.UsbAutoConnectRules.Count == 0
            ? "None"
            : string.Join(" | ", info.UsbAutoConnectRules);

        VmxInspectionSummary =
            $"{info.DisplayName} ({info.GuestOs})  •  {info.MemoryMb} MB RAM / {info.VirtualCpus} vCPU  •  Locked: {info.IsLocked}  •  Encrypted: {info.IsEncrypted}\n" +
            $"FullScreen: {info.FullScreenAtPowerOn}  •  AllowHID: {info.AllowHid}  •  USB Rules: {usbText}";
    }

    private void BrowseVmxFile()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Select VMware Seat VM (.vmx)",
            Filter = "VMware Virtual Machine (*.vmx)|*.vmx|All Files (*.*)|*.*",
            CheckFileExists = true
        };

        if (dialog.ShowDialog() == true)
        {
            Seat2VmxPath = dialog.FileName;
            if (!DiscoveredVmxFiles.Contains(dialog.FileName))
                DiscoveredVmxFiles.Insert(0, dialog.FileName);
            LastActionMessage = $"Selected VMX: {Seat2VmxPath}";
        }
    }

    private void ApplySeat2UsbAndHardening()
    {
        if (HasAsterConflict)
        {
            MessageBox.Show(
                "ASTER kernel driver (mutenx.sys) is currently RUNNING and hiding your real USB keyboard/mouse VID:PID as #MUTENX_DEVICE#0000.\n\n" +
                "Fix:\n1. Open ASTER -> General settings -> 'Disable the ASTER services'\n2. Restart your PC\n3. Re-run Identify for Seat 2 Keyboard & Mouse.",
                "APNSYSTEM — ASTER Conflict Detected",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            LastActionMessage = "Blocked: Disable ASTER services & reboot so real USB VID:PID devices appear.";
            return;
        }

        if (string.IsNullOrWhiteSpace(Seat2VmxPath) || !File.Exists(Seat2VmxPath))
        {
            LastActionMessage = "Select a valid .vmx file first.";
            return;
        }

        IReadOnlyList<SeatConfig> seats = _seatConfigProvider?.Invoke() ?? [];
        SeatConfig? targetSeat = seats.FirstOrDefault(s => s.SeatNumber == 2) ?? seats.LastOrDefault();
        var usbPairs = new List<(string VendorId, string ProductId)>();

        if (targetSeat is not null)
        {
            var summaries = _vmwareLab.Service.BuildUsbBindingsForSeat(targetSeat, seats);
            var collision = summaries.FirstOrDefault(b => b.HasModelCollisionWarning);
            if (collision is not null)
            {
                MessageBox.Show(
                    $"Duplicate {collision.DeviceKind} model (VID_{collision.VendorId}&PID_{collision.ProductId}) detected on both seats.\n" +
                    "VMware VID:PID auto-connect cannot tell two identical models apart — plug a different model for Seat 2.",
                    "APNSYSTEM — USB Model Collision",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                LastActionMessage = "Blocked VMX USB patch due to duplicate VID:PID across seats.";
                return;
            }

            usbPairs.AddRange(summaries.Select(s => (s.VendorId, s.ProductId)));
        }

        if (usbPairs.Count == 0)
        {
            MessageBox.Show(
                "Seat 2 has no valid USB VID:PID Keyboard/Mouse assigned yet.\n" +
                "Go to Seats tab -> click 'Identify' on Seat 2 Keyboard & Mouse first.",
                "APNSYSTEM — No USB Devices Assigned",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            LastActionMessage = "No USB VID:PID devices assigned to Seat 2.";
            return;
        }

        VMwareActionResult res = _vmwareLab.Service.ApplySeatConfigurationToVmx(
            Seat2VmxPath,
            targetSeat is not null ? $"APNSYSTEM - {targetSeat.Name}" : "APNSYSTEM - Seat 2",
            usbPairs,
            fullScreenAtPowerOn: VmAutoFullScreen,
            hardenForStudent: HardenVmForStudent);

        _localEngine.ConsentService.AppendAudit($"VMWARE_PATCH_VMX ok={res.Ok} usb={usbPairs.Count} hardened={HardenVmForStudent} vmx=\"{Seat2VmxPath}\"");
        InspectSelectedVmx();
        RefreshAudit();
        LastActionMessage = res.Ok ? res.Output : $"Patch failed: {res.Error}";
    }

    private async Task StartVMwareSeatAsync()
    {
        if (string.IsNullOrWhiteSpace(Seat2VmxPath)) { LastActionMessage = "Select a .vmx file first."; return; }
        IsVmBusy = true;
        try
        {
            VMwareActionResult res = await _vmwareLab.Service.StartVmAsync(Seat2VmxPath, showGui: true);
            _localEngine.ConsentService.AppendAudit($"VMWARE_START ok={res.Ok} exit={res.ExitCode} vmx=\"{Seat2VmxPath}\"");
            RefreshAudit();
            await RefreshVMwareStatusAsync();
            LastActionMessage = res.Ok ? "Seat VM started cleanly!" : $"Start failed: {res.Error}";
        }
        finally { IsVmBusy = false; }
    }

    private async Task LaunchOnAssignedMonitorAsync()
    {
        if (string.IsNullOrWhiteSpace(Seat2VmxPath)) { LastActionMessage = "Select a .vmx file first."; return; }
        IsVmBusy = true;
        try
        {
            IReadOnlyList<MonitorBounds> monitors = _deviceService.GetMonitorBounds();
            IReadOnlyList<SeatConfig> seats = _seatConfigProvider?.Invoke() ?? [];
            SeatConfig? seat2 = seats.FirstOrDefault(s => s.SeatNumber == 2);
            MonitorBounds? target = null;

            if (!string.IsNullOrWhiteSpace(seat2?.MonitorDeviceName))
                target = monitors.FirstOrDefault(m => string.Equals(m.DeviceName, seat2.MonitorDeviceName, StringComparison.OrdinalIgnoreCase));
            target ??= monitors.FirstOrDefault(m => !m.IsPrimary) ?? monitors.FirstOrDefault();

            if (target is null) { LastActionMessage = "No monitor detected."; return; }

            VMwareActionResult res = await _vmwareLab.Service.LaunchOnMonitorAsync(Seat2VmxPath, target, startIfStopped: true);
            _localEngine.ConsentService.AppendAudit($"VMWARE_LAUNCH_MONITOR ok={res.Ok} mon={target.DeviceName}");
            RefreshAudit();
            await RefreshVMwareStatusAsync();
            LastActionMessage = res.Ok ? res.Output : res.Error;
        }
        finally { IsVmBusy = false; }
    }

    private void FullscreenVMwareSeat()
    {
        if (string.IsNullOrWhiteSpace(Seat2VmxPath)) { LastActionMessage = "Select a .vmx file first."; return; }
        bool ok = _vmwareLab.Service.LaunchFullscreen(Seat2VmxPath);
        LastActionMessage = ok ? "Launched VMware in fullscreen (-X)." : "Could not launch vmware.exe.";
    }

    private async Task ResetVMwareSeatAsync()
    {
        if (string.IsNullOrWhiteSpace(Seat2VmxPath)) { LastActionMessage = "Select a .vmx file first."; return; }
        IsVmBusy = true;
        try
        {
            VMwareActionResult res = await _vmwareLab.Service.ResetVmAsync(Seat2VmxPath, soft: true);
            _localEngine.ConsentService.AppendAudit($"VMWARE_RESET ok={res.Ok} exit={res.ExitCode}");
            RefreshAudit();
            LastActionMessage = res.Ok ? "Seat VM reset cleanly." : $"Reset failed: {res.Error}";
        }
        finally { IsVmBusy = false; }
    }

    private async Task StopVMwareSeatAsync()
    {
        if (string.IsNullOrWhiteSpace(Seat2VmxPath)) { LastActionMessage = "Select a .vmx file first."; return; }
        IsVmBusy = true;
        try
        {
            VMwareActionResult res = await _vmwareLab.Service.StopVmAsync(Seat2VmxPath, soft: true);
            _localEngine.ConsentService.AppendAudit($"VMWARE_STOP ok={res.Ok} exit={res.ExitCode}");
            RefreshAudit();
            await RefreshVMwareStatusAsync();
            LastActionMessage = res.Ok ? "Seat VM stopped cleanly." : $"Stop failed: {res.Error}";
        }
        finally { IsVmBusy = false; }
    }

    private async Task SaveSnapshotAsync()
    {
        if (string.IsNullOrWhiteSpace(Seat2VmxPath)) { LastActionMessage = "Select a .vmx file first."; return; }
        string name = string.IsNullOrWhiteSpace(SnapshotName) ? "CleanBaseline" : SnapshotName.Trim();
        IsVmBusy = true;
        try
        {
            VMwareActionResult res = await _vmwareLab.Service.CreateSnapshotAsync(Seat2VmxPath, name);
            _localEngine.ConsentService.AppendAudit($"VMWARE_SNAPSHOT_SAVE ok={res.Ok} name=\"{name}\"");
            RefreshAudit();
            LastActionMessage = res.Ok ? $"Saved baseline snapshot '{name}'." : $"Snapshot failed: {res.Error}";
        }
        finally { IsVmBusy = false; }
    }

    private async Task RevertSnapshotAsync()
    {
        if (string.IsNullOrWhiteSpace(Seat2VmxPath)) { LastActionMessage = "Select a .vmx file first."; return; }
        string name = string.IsNullOrWhiteSpace(SnapshotName) ? "CleanBaseline" : SnapshotName.Trim();
        IsVmBusy = true;
        try
        {
            VMwareActionResult res = await _vmwareLab.Service.RevertToSnapshotAsync(Seat2VmxPath, name);
            _localEngine.ConsentService.AppendAudit($"VMWARE_SNAPSHOT_REVERT ok={res.Ok} name=\"{name}\"");
            RefreshAudit();
            LastActionMessage = res.Ok ? $"Reverted VM to snapshot '{name}'!" : $"Revert failed: {res.Error}";
        }
        finally { IsVmBusy = false; }
    }

    private async Task ListSnapshotsAsync()
    {
        if (string.IsNullOrWhiteSpace(Seat2VmxPath)) { LastActionMessage = "Select a .vmx file first."; return; }
        VMwareActionResult res = await _vmwareLab.Service.ListSnapshotsAsync(Seat2VmxPath);
        LastActionMessage = res.Ok ? res.Output.Replace("\r\n", " | ").Replace("\n", " | ") : $"List failed: {res.Error}";
    }

    private async Task CreateLinkedCloneAsync()
    {
        if (string.IsNullOrWhiteSpace(Seat2VmxPath)) { LastActionMessage = "Select a base .vmx file first."; return; }
        string snap = string.IsNullOrWhiteSpace(SnapshotName) ? "CleanBaseline" : SnapshotName.Trim();
        string baseDir = Path.GetDirectoryName(Seat2VmxPath) ?? @"C:\APNSYSTEM\VMs";
        string cloneRoot = Path.Combine(Path.GetDirectoryName(baseDir) ?? baseDir, "APNSYSTEM_Clones");
        var dummySeat = new SeatConfig { SeatNumber = 2, Name = "Seat 2" };

        IsVmBusy = true;
        try
        {
            SeatOrchestrationReport rep = await _vmwareLab.ProvisionLinkedCloneForSeatAsync(Seat2VmxPath, dummySeat, cloneRoot, snap);
            _localEngine.ConsentService.AppendAudit($"VMWARE_LINKED_CLONE ok={rep.Ok} msg=\"{rep.Message}\"");
            RefreshAudit();
            await RefreshVMwareStatusAsync();
            if (rep.Ok && !string.IsNullOrWhiteSpace(dummySeat.VmwareVmxPath))
                Seat2VmxPath = dummySeat.VmwareVmxPath;
            LastActionMessage = rep.Message;
        }
        finally { IsVmBusy = false; }
    }
}
