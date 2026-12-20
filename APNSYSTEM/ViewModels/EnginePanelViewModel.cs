using System.Collections.ObjectModel;
using APNSYSTEM.Engine;
using APNSYSTEM.Engine.Ipc;
using APNSYSTEM.Engine.Models;
using APNSYSTEM.Engine.Services;

namespace APNSYSTEM.ViewModels;

/// <summary>
/// Connects the WPF Control Panel to the Phase E0-E5 Engine Core (direct + Named Pipe IPC).
/// Enforces the explicit two-step trust gate: UI displays Permission Manifest v1.0 before allowing consent.
/// </summary>
public sealed class EnginePanelViewModel : ObservableObject
{
    private readonly EngineHost _localEngine = new();
    private readonly EngineIpcClient _ipcClient = new();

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

    public ObservableCollection<PermissionItem> Permissions { get; } = [];
    public ObservableCollection<string> Warnings { get; } = [];
    public ObservableCollection<string> NextActions { get; } = [];
    public ObservableCollection<string> AuditLines { get; } = [];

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

    public RelayCommand RunDeepScanCommand { get; }
    public RelayCommand CheckServiceCommand { get; }
    public RelayCommand GrantConsentCommand { get; }
    public RelayCommand RevokeConsentCommand { get; }
    public RelayCommand RefreshAuditCommand { get; }
    public RelayCommand ValidateDisplayCommand { get; }
    public RelayCommand EmergencyRestoreCommand { get; }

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
        EmergencyRestoreCommand = new RelayCommand(_ => _ = EmergencyRestoreAsync());

        RefreshConsentState();
        RunDeepScan();
        _ = CheckServiceAsync();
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
}
