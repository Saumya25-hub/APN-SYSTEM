using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using APNSYSTEM.Engine.Services;
using APNSYSTEM.Engine.VMware;
using APNSYSTEM.Models;
using APNSYSTEM.Services;

namespace APNSYSTEM.ViewModels;

public enum DeviceKind
{
    Monitor,
    Keyboard,
    Mouse
}

public sealed class SpareDeviceItem
{
    public required DeviceKind Kind { get; init; }
    public required string Id { get; init; }
    public required string Title { get; init; }
    public required string Subtitle { get; init; }
    public string? Resolution { get; init; }

    public string KindTag => Kind switch
    {
        DeviceKind.Monitor => "MON",
        DeviceKind.Keyboard => "KB",
        DeviceKind.Mouse => "MOU",
        _ => "DEV"
    };
}

public sealed class StudentViewModel(StudentProfile model, Action onChanged) : ObservableObject
{
    public StudentProfile Model { get; } = model;
    private readonly Action _onChanged = onChanged;

    public string Id => Model.Id;

    public string Username
    {
        get => Model.Username;
        set { if (Model.Username != value) { Model.Username = value; OnPropertyChanged(); OnPropertyChanged(nameof(DisplayLabel)); _onChanged(); } }
    }

    public string DisplayName
    {
        get => Model.DisplayName;
        set { if (Model.DisplayName != value) { Model.DisplayName = value; OnPropertyChanged(); OnPropertyChanged(nameof(DisplayLabel)); _onChanged(); } }
    }

    public string HomeFolderPath
    {
        get => Model.HomeFolderPath;
        set { if (Model.HomeFolderPath != value) { Model.HomeFolderPath = value; OnPropertyChanged(); _onChanged(); } }
    }

    public string DefaultTemplatePath
    {
        get => Model.DefaultTemplatePath;
        set { if (Model.DefaultTemplatePath != value) { Model.DefaultTemplatePath = value; OnPropertyChanged(); _onChanged(); } }
    }

    public bool LockSoftwareInstall
    {
        get => Model.LockSoftwareInstall;
        set { if (Model.LockSoftwareInstall != value) { Model.LockSoftwareInstall = value; OnPropertyChanged(); _onChanged(); } }
    }

    public bool HideOtherDrives
    {
        get => Model.HideOtherDrives;
        set { if (Model.HideOtherDrives != value) { Model.HideOtherDrives = value; OnPropertyChanged(); _onChanged(); } }
    }

    public bool DisableTaskManager
    {
        get => Model.DisableTaskManager;
        set { if (Model.DisableTaskManager != value) { Model.DisableTaskManager = value; OnPropertyChanged(); _onChanged(); } }
    }

    public bool DisableControlPanel
    {
        get => Model.DisableControlPanel;
        set { if (Model.DisableControlPanel != value) { Model.DisableControlPanel = value; OnPropertyChanged(); _onChanged(); } }
    }

    public string DisplayLabel => string.IsNullOrWhiteSpace(Username) ? "(unnamed)" : $"{Username} — {DisplayName}";
}

public sealed class SeatViewModel(SeatConfig model, Action onChanged) : ObservableObject
{
    public SeatConfig Model { get; } = model;
    private readonly Action _onChanged = onChanged;

    private bool _isMonitorOnline = true;
    private bool _isKeyboardOnline = true;
    private bool _isMouseOnline = true;
    private string _assignedStudentLabel = "Unassigned";
    private string? _keyboardFriendlyName;
    private string? _mouseFriendlyName;
    private bool _isRunningLive;

    public static string[] AvailableSeatModes { get; } = ["Host", "VMware"];

    public string SeatMode
    {
        get => string.IsNullOrWhiteSpace(Model.SeatMode) ? "Host" : Model.SeatMode;
        set
        {
            if (Model.SeatMode != value)
            {
                Model.SeatMode = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsVmSeat));
                OnPropertyChanged(nameof(IsHostSeat));
                OnPropertyChanged(nameof(ModeBadge));
                OnPropertyChanged(nameof(StatusLabel));
                _onChanged();
            }
        }
    }

    public bool IsVmSeat => string.Equals(SeatMode, "VMware", StringComparison.OrdinalIgnoreCase);
    public bool IsHostSeat => !IsVmSeat;
    public string ModeBadge => IsVmSeat ? "VMWARE SEAT" : "HOST PC";

    public string? VmwareVmxPath
    {
        get => Model.VmwareVmxPath;
        set
        {
            if (Model.VmwareVmxPath != value)
            {
                Model.VmwareVmxPath = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(VmxShortName));
                _onChanged();
            }
        }
    }

    public string VmxShortName => string.IsNullOrWhiteSpace(VmwareVmxPath)
        ? "Select .vmx profile"
        : $"{Path.GetFileName(VmwareVmxPath)} ({Path.GetPathRoot(VmwareVmxPath)?.TrimEnd('\\')})";

    public bool IsRunningLive
    {
        get => _isRunningLive;
        set { if (SetProperty(ref _isRunningLive, value)) OnPropertyChanged(nameof(StatusLabel)); }
    }

    public int SeatNumber
    {
        get => Model.SeatNumber;
        set { if (Model.SeatNumber != value) { Model.SeatNumber = value; OnPropertyChanged(); } }
    }

    public string Name
    {
        get => Model.Name;
        set { if (Model.Name != value) { Model.Name = value; OnPropertyChanged(); _onChanged(); } }
    }

    public bool IsEnabled
    {
        get => Model.IsEnabled;
        set { if (Model.IsEnabled != value) { Model.IsEnabled = value; OnPropertyChanged(); OnPropertyChanged(nameof(StatusLabel)); OnPropertyChanged(nameof(IsReady)); _onChanged(); } }
    }

    public string? MonitorDeviceName
    {
        get => Model.MonitorDeviceName;
        set
        {
            if (Model.MonitorDeviceName != value)
            {
                Model.MonitorDeviceName = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasMonitor));
                OnPropertyChanged(nameof(MonitorSummary));
                OnPropertyChanged(nameof(StatusLabel));
                OnPropertyChanged(nameof(IsReady));
                _onChanged();
            }
        }
    }

    public string? MonitorResolution
    {
        get => Model.MonitorResolution;
        set
        {
            if (Model.MonitorResolution != value)
            {
                Model.MonitorResolution = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(MonitorSummary));
            }
        }
    }

    public string? KeyboardDeviceId
    {
        get => Model.KeyboardDeviceId;
        set
        {
            if (Model.KeyboardDeviceId != value)
            {
                Model.KeyboardDeviceId = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasKeyboard));
                OnPropertyChanged(nameof(KeyboardSummary));
                OnPropertyChanged(nameof(StatusLabel));
                OnPropertyChanged(nameof(IsReady));
                _onChanged();
            }
        }
    }

    public string? MouseDeviceId
    {
        get => Model.MouseDeviceId;
        set
        {
            if (Model.MouseDeviceId != value)
            {
                Model.MouseDeviceId = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasMouse));
                OnPropertyChanged(nameof(MouseSummary));
                OnPropertyChanged(nameof(StatusLabel));
                OnPropertyChanged(nameof(IsReady));
                _onChanged();
            }
        }
    }

    public string? AssignedStudentId
    {
        get => Model.AssignedStudentId;
        set
        {
            if (Model.AssignedStudentId != value)
            {
                Model.AssignedStudentId = value;
                OnPropertyChanged();
                _onChanged();
            }
        }
    }

    public bool IsMonitorOnline
    {
        get => _isMonitorOnline;
        set { if (SetProperty(ref _isMonitorOnline, value)) { OnPropertyChanged(nameof(StatusLabel)); OnPropertyChanged(nameof(IsReady)); } }
    }

    public bool IsKeyboardOnline
    {
        get => _isKeyboardOnline;
        set { if (SetProperty(ref _isKeyboardOnline, value)) { OnPropertyChanged(nameof(StatusLabel)); OnPropertyChanged(nameof(IsReady)); } }
    }

    public bool IsMouseOnline
    {
        get => _isMouseOnline;
        set { if (SetProperty(ref _isMouseOnline, value)) { OnPropertyChanged(nameof(StatusLabel)); OnPropertyChanged(nameof(IsReady)); } }
    }

    public string AssignedStudentLabel
    {
        get => _assignedStudentLabel;
        set => SetProperty(ref _assignedStudentLabel, value);
    }

    public bool HasMonitor => !string.IsNullOrWhiteSpace(MonitorDeviceName);
    public bool HasKeyboard => !string.IsNullOrWhiteSpace(KeyboardDeviceId);
    public bool HasMouse => !string.IsNullOrWhiteSpace(MouseDeviceId);

    public string MonitorSummary => HasMonitor
        ? $"{MonitorDeviceName}{(string.IsNullOrWhiteSpace(MonitorResolution) ? "" : $"  ({MonitorResolution})")}{(!IsMonitorOnline ? " [OFFLINE]" : "")}"
        : "Drag a Monitor here";

    public string KeyboardSummary => HasKeyboard
        ? $"{(_keyboardFriendlyName ?? ShortenDeviceId(KeyboardDeviceId!))}{(!IsKeyboardOnline ? " [OFFLINE]" : "")}"
        : "Drag or Identify Keyboard";

    public string MouseSummary => HasMouse
        ? $"{(_mouseFriendlyName ?? ShortenDeviceId(MouseDeviceId!))}{(!IsMouseOnline ? " [OFFLINE]" : "")}"
        : "Drag or Identify Mouse";

    public void SetFriendlyNames(string? kbFriendly, string? mouFriendly)
    {
        _keyboardFriendlyName = kbFriendly;
        _mouseFriendlyName = mouFriendly;
        OnPropertyChanged(nameof(KeyboardSummary));
        OnPropertyChanged(nameof(MouseSummary));
    }

    public bool IsReady => IsEnabled && HasMonitor && HasKeyboard && HasMouse && IsMonitorOnline && IsKeyboardOnline && IsMouseOnline;

    public string StatusLabel
    {
        get
        {
            if (IsRunningLive) return "Running";
            if (!IsEnabled) return "Disabled";
            if (!HasMonitor && !HasKeyboard && !HasMouse) return "Empty";
            if (!HasMonitor) return "No Monitor Set";
            if (!HasKeyboard) return "Missing Keyboard";
            if (!HasMouse) return "Missing Mouse";
            if (!IsMonitorOnline || !IsKeyboardOnline || !IsMouseOnline) return "Device Offline";
            return "Ready";
        }
    }

    public void RefreshOnlineFlags(HashSet<string> onlineMonitors, HashSet<string> onlineKeyboards, HashSet<string> onlineMice)
    {
        IsMonitorOnline = !HasMonitor || onlineMonitors.Contains(MonitorDeviceName!);
        IsKeyboardOnline = !HasKeyboard || onlineKeyboards.Contains(KeyboardDeviceId!);
        IsMouseOnline = !HasMouse || onlineMice.Contains(MouseDeviceId!);
        OnPropertyChanged(nameof(MonitorSummary));
        OnPropertyChanged(nameof(KeyboardSummary));
        OnPropertyChanged(nameof(MouseSummary));
    }

    public static string ShortenDeviceId(string id)
    {
        if (id.Length <= 42) return id;
        int hashIdx = id.IndexOf('#', 4);
        string core = hashIdx > 0 ? id[hashIdx..] : id;
        return core.Length <= 42 ? core : core[..22] + "..." + core[^17..];
    }
}

public sealed class MainViewModel : ObservableObject, IDisposable
{
    private readonly SystemInfoService _systemInfoService = new();
    private readonly DeviceService _deviceService = new();
    private readonly CapacityCalculator _capacityCalculator = new();
    private readonly ConfigService _configService = new();
    private readonly RawInputListenerService _rawInputListener = new();
    private readonly VMwareUsbFriendlyResolver _usbResolver = new();
    private readonly VMwareLabOrchestrator _vmwareLab = new();

    private AppConfig _config;
    private SystemSpecs? _specs;
    private IReadOnlyList<MonitorInfo> _allMonitors = [];
    private IReadOnlyList<RawInputDeviceItem> _allKeyboards = [];
    private IReadOnlyList<RawInputDeviceItem> _allMice = [];
    private CapacityResult? _capacity;

    private bool _isDirty;
    private bool _isSuppressingDirty;
    private string _statusMessage = "Initializing...";
    private string _capacitySummaryText = "Capacity: --";
    private string _identifyBannerText = string.Empty;
    private bool _isIdentifying;
    private SeatViewModel? _identifyingSeat;
    private StudentViewModel? _selectedStudent;

    public ObservableCollection<SpareDeviceItem> SpareMonitors { get; } = [];
    public ObservableCollection<SpareDeviceItem> SpareKeyboards { get; } = [];
    public ObservableCollection<SpareDeviceItem> SpareMice { get; } = [];
    public ObservableCollection<SeatViewModel> Seats { get; } = [];
    public ObservableCollection<StudentViewModel> Students { get; } = [];
    public ObservableCollection<string> AvailableVmxFiles { get; } = [];
    public EnginePanelViewModel EnginePanel { get; } = new();

    public string ConfigFilePath => _configService.ConfigFilePath;
    public string ConfigDirectory => _configService.ConfigDirectory;

    public SystemSpecs? Specs
    {
        get => _specs;
        private set
        {
            if (SetProperty(ref _specs, value))
            {
                OnPropertyChanged(nameof(CpuSummary));
                OnPropertyChanged(nameof(RamSummary));
                OnPropertyChanged(nameof(GpuSummary));
            }
        }
    }

    public string CpuSummary => Specs is null ? "-" : $"{Specs.CpuName} ({Specs.PhysicalCores}C / {Specs.LogicalThreads}T)";
    public string RamSummary => Specs is null ? "-" : $"{Specs.TotalRamGb:0.##} GB RAM";
    public string GpuSummary => Specs is null ? "-" : string.Join(" | ", Specs.GpuNames);

    public int ExtraUsbDisplayAdapters
    {
        get => _config.Settings.ExtraUsbDisplayAdapters;
        set
        {
            int clamped = Math.Max(0, value);
            if (_config.Settings.ExtraUsbDisplayAdapters != clamped)
            {
                _config.Settings.ExtraUsbDisplayAdapters = clamped;
                OnPropertyChanged();
                RecalculateCapacity();
                MarkDirty();
            }
        }
    }

    public bool AutoStartWithWindows
    {
        get => _config.Settings.AutoStartWithWindows;
        set { if (_config.Settings.AutoStartWithWindows != value) { _config.Settings.AutoStartWithWindows = value; OnPropertyChanged(); MarkDirty(); } }
    }

    public bool AutoApplyOnBoot
    {
        get => _config.Settings.AutoApplyOnBoot;
        set { if (_config.Settings.AutoApplyOnBoot != value) { _config.Settings.AutoApplyOnBoot = value; OnPropertyChanged(); MarkDirty(); } }
    }

    public bool LogDiagnostics
    {
        get => _config.Settings.LogDiagnostics;
        set { if (_config.Settings.LogDiagnostics != value) { _config.Settings.LogDiagnostics = value; OnPropertyChanged(); MarkDirty(); } }
    }

    public bool IsDirty
    {
        get => _isDirty;
        private set => SetProperty(ref _isDirty, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public string CapacitySummaryText
    {
        get => _capacitySummaryText;
        private set => SetProperty(ref _capacitySummaryText, value);
    }

    public bool IsIdentifying
    {
        get => _isIdentifying;
        private set => SetProperty(ref _isIdentifying, value);
    }

    public string IdentifyBannerText
    {
        get => _identifyBannerText;
        private set => SetProperty(ref _identifyBannerText, value);
    }

    public StudentViewModel? SelectedStudent
    {
        get => _selectedStudent;
        set => SetProperty(ref _selectedStudent, value);
    }

    public int SpareTotalCount => SpareMonitors.Count + SpareKeyboards.Count + SpareMice.Count;
    public int ReadySeatsCount => Seats.Count(s => s.IsReady);

    public RelayCommand RefreshCommand { get; }
    public RelayCommand ApplyCommand { get; }
    public RelayCommand ExportReportCommand { get; }
    public RelayCommand AddSeatCommand { get; }
    public RelayCommand AutoAssignMonitorsCommand { get; }
    public RelayCommand RemoveSeatCommand { get; }
    public RelayCommand ClearSeatCommand { get; }
    public RelayCommand UnassignMonitorCommand { get; }
    public RelayCommand UnassignKeyboardCommand { get; }
    public RelayCommand UnassignMouseCommand { get; }
    public RelayCommand IdentifyKeyboardCommand { get; }
    public RelayCommand IdentifyMouseCommand { get; }
    public RelayCommand CancelIdentifyCommand { get; }
    public RelayCommand AddStudentCommand { get; }
    public RelayCommand RemoveStudentCommand { get; }
    public RelayCommand OpenConfigFolderCommand { get; }
    public RelayCommand LaunchAllSeatsCommand { get; }
    public RelayCommand StopAllSeatsCommand { get; }
    public RelayCommand LaunchSingleSeatCommand { get; }
    public RelayCommand StopSingleSeatCommand { get; }
    public RelayCommand BindSeatUsbCommand { get; }
    public RelayCommand BrowseSeatVmxCommand { get; }

    public MainViewModel()
    {
        _config = _configService.Load();

        RefreshCommand = new RelayCommand(_ => RefreshHardware());
        ApplyCommand = new RelayCommand(_ => SaveConfig());
        ExportReportCommand = new RelayCommand(_ => ExportReport());
        AddSeatCommand = new RelayCommand(_ => AddSeat());
        AutoAssignMonitorsCommand = new RelayCommand(_ => AutoAssignMonitors());
        RemoveSeatCommand = new RelayCommand(p => { if (p is SeatViewModel seat) RemoveSeat(seat); });
        ClearSeatCommand = new RelayCommand(p => { if (p is SeatViewModel seat) ClearSeat(seat); });
        UnassignMonitorCommand = new RelayCommand(p => { if (p is SeatViewModel seat) UnassignMonitor(seat); });
        UnassignKeyboardCommand = new RelayCommand(p => { if (p is SeatViewModel seat) UnassignKeyboard(seat); });
        UnassignMouseCommand = new RelayCommand(p => { if (p is SeatViewModel seat) UnassignMouse(seat); });
        IdentifyKeyboardCommand = new RelayCommand(p => { if (p is SeatViewModel seat) StartIdentify(seat, IdentifyDeviceKind.Keyboard); });
        IdentifyMouseCommand = new RelayCommand(p => { if (p is SeatViewModel seat) StartIdentify(seat, IdentifyDeviceKind.Mouse); });
        CancelIdentifyCommand = new RelayCommand(_ => CancelIdentify());
        AddStudentCommand = new RelayCommand(_ => AddStudent());
        RemoveStudentCommand = new RelayCommand(_ => RemoveSelectedStudent());
        OpenConfigFolderCommand = new RelayCommand(_ => OpenConfigFolder());
        LaunchAllSeatsCommand = new RelayCommand(_ => _ = LaunchAllSeatsAsync());
        StopAllSeatsCommand = new RelayCommand(_ => _ = StopAllSeatsAsync());
        LaunchSingleSeatCommand = new RelayCommand(p => { if (p is SeatViewModel seat) _ = LaunchSingleSeatAsync(seat); });
        StopSingleSeatCommand = new RelayCommand(p => { if (p is SeatViewModel seat) _ = StopSingleSeatAsync(seat); });
        BindSeatUsbCommand = new RelayCommand(p => { if (p is SeatViewModel seat) BindUsbForSeat(seat); });
        BrowseSeatVmxCommand = new RelayCommand(p => { if (p is SeatViewModel seat) BrowseSeatVmx(seat); });

        LoadCollectionsFromConfig();
        EnginePanel.AttachSeatConfigProvider(() => Seats.Select(s => s.Model).ToList());
        RefreshHardware();
    }

    public void AttachWindow(Window window)
    {
        _rawInputListener.Attach(window);
    }

    public void RefreshHardware()
    {
        try
        {
            Specs = _systemInfoService.GetSystemSpecs();
            _allMonitors = _deviceService.GetMonitors();
            (_allKeyboards, _allMice) = _deviceService.GetRawInputDevices();

            RebuildSpareListsAndOnlineState();
            RefreshAvailableVmxFiles();
            RecalculateCapacity();
            StatusMessage = $"Hardware scan OK ({_allMonitors.Count} mon, {_allKeyboards.Count} kb, {_allMice.Count} mouse, {AvailableVmxFiles.Count} VMX) at {DateTime.Now:HH:mm:ss}.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Hardware scan failed: {ex.Message}";
        }
    }

    public void AssignDeviceToSeat(SpareDeviceItem device, SeatViewModel targetSeat)
    {
        switch (device.Kind)
        {
            case DeviceKind.Monitor:
                foreach (SeatViewModel other in Seats.Where(s => s != targetSeat && s.MonitorDeviceName == device.Id))
                {
                    other.MonitorDeviceName = null;
                    other.MonitorResolution = null;
                }
                targetSeat.MonitorDeviceName = device.Id;
                targetSeat.MonitorResolution = device.Resolution;
                break;

            case DeviceKind.Keyboard:
                foreach (SeatViewModel other in Seats.Where(s => s != targetSeat && s.KeyboardDeviceId == device.Id))
                {
                    other.KeyboardDeviceId = null;
                }
                targetSeat.KeyboardDeviceId = device.Id;
                break;

            case DeviceKind.Mouse:
                foreach (SeatViewModel other in Seats.Where(s => s != targetSeat && s.MouseDeviceId == device.Id))
                {
                    other.MouseDeviceId = null;
                }
                targetSeat.MouseDeviceId = device.Id;
                break;
        }

        RebuildSpareListsAndOnlineState();
        MarkDirty();
        StatusMessage = $"Assigned {device.KindTag} to {targetSeat.Name}.";
    }

    public void StartIdentify(SeatViewModel seat, IdentifyDeviceKind kind)
    {
        CancelIdentify();
        _identifyingSeat = seat;
        IsIdentifying = true;
        IdentifyBannerText = kind == IdentifyDeviceKind.Keyboard
            ? $"Listening for {seat.Name}: Press any key on that seat's physical KEYBOARD... (Esc to cancel)"
            : $"Listening for {seat.Name}: CLICK a button on that seat's physical MOUSE... (Esc to cancel)";

        bool started = _rawInputListener.StartIdentify(kind, (capturedKind, deviceId) =>
        {
            Application.Current.Dispatcher.Invoke(() =>
            {
                if (_identifyingSeat is null) return;
                SeatViewModel target = _identifyingSeat;
                IsIdentifying = false;
                IdentifyBannerText = string.Empty;
                _identifyingSeat = null;

                if (capturedKind == IdentifyDeviceKind.Keyboard)
                {
                    foreach (SeatViewModel other in Seats.Where(s => s != target && s.KeyboardDeviceId == deviceId))
                        other.KeyboardDeviceId = null;
                    target.KeyboardDeviceId = deviceId;
                    StatusMessage = $"Identified KEYBOARD for {target.Name}: {SeatViewModel.ShortenDeviceId(deviceId)}";
                }
                else if (capturedKind == IdentifyDeviceKind.Mouse)
                {
                    foreach (SeatViewModel other in Seats.Where(s => s != target && s.MouseDeviceId == deviceId))
                        other.MouseDeviceId = null;
                    target.MouseDeviceId = deviceId;
                    StatusMessage = $"Identified MOUSE for {target.Name}: {SeatViewModel.ShortenDeviceId(deviceId)}";
                }

                RebuildSpareListsAndOnlineState();
                MarkDirty();
            });
        });

        if (!started)
        {
            IsIdentifying = false;
            IdentifyBannerText = string.Empty;
            _identifyingSeat = null;
            StatusMessage = "Could not register Raw Input listener for device identification.";
        }
    }

    public void CancelIdentify()
    {
        if (!_rawInputListener.IsListening && !IsIdentifying) return;
        _rawInputListener.StopIdentify();
        IsIdentifying = false;
        IdentifyBannerText = string.Empty;
        _identifyingSeat = null;
        StatusMessage = "Device identification cancelled.";
    }

    public void SaveConfig()
    {
        try
        {
            SyncModelsFromViewModels();
            _configService.Save(_config);
            IsDirty = false;
            StatusMessage = $"Saved config to {ConfigFilePath} ({ReadySeatsCount}/{Seats.Count} seats ready). Engine activation happens in Phase 3.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Save failed: {ex.Message}";
        }
    }

    public void ExportReport()
    {
        if (Specs is null || _capacity is null)
        {
            StatusMessage = "No hardware data available to export.";
            return;
        }

        try
        {
            var report = new SystemReport(
                GeneratedAt: DateTimeOffset.Now,
                Specs: Specs,
                Monitors: _allMonitors,
                Keyboards: _allKeyboards,
                Mice: _allMice,
                Capacity: _capacity);

            string path = _configService.ExportReport(report);
            StatusMessage = $"Hardware report exported: {path}";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Export failed: {ex.Message}";
        }
    }

    private void AddSeat()
    {
        int nextNumber = Seats.Count == 0 ? 1 : Seats.Max(s => s.SeatNumber) + 1;
        var model = new SeatConfig { SeatNumber = nextNumber, Name = $"Seat {nextNumber}", IsEnabled = true };
        var vm = new SeatViewModel(model, OnChildChanged);
        Seats.Add(vm);
        RebuildSpareListsAndOnlineState();
        MarkDirty();
        StatusMessage = $"Added {vm.Name}.";
    }

    private void AutoAssignMonitors()
    {
        int assigned = 0;
        var used = new HashSet<string>(
            Seats.Where(s => !string.IsNullOrWhiteSpace(s.MonitorDeviceName)).Select(s => s.MonitorDeviceName!),
            StringComparer.OrdinalIgnoreCase);

        foreach (SeatViewModel seat in Seats.Where(s => s.IsEnabled && !s.HasMonitor).OrderBy(s => s.SeatNumber))
        {
            MonitorInfo? next = _allMonitors.FirstOrDefault(m => !used.Contains(m.DeviceName));
            if (next is null) break;

            seat.MonitorDeviceName = next.DeviceName;
            seat.MonitorResolution = next.Resolution;
            used.Add(next.DeviceName);
            assigned++;
        }

        RebuildSpareListsAndOnlineState();
        if (assigned > 0)
        {
            MarkDirty();
            StatusMessage = $"Auto-assigned {assigned} monitor(s). Ready seats: {ReadySeatsCount}/{Seats.Count}.";
        }
        else
        {
            StatusMessage = "No unassigned monitors available or all enabled seats already have a monitor.";
        }
    }

    private void RemoveSeat(SeatViewModel seat)
    {
        Seats.Remove(seat);
        RebuildSpareListsAndOnlineState();
        MarkDirty();
        StatusMessage = $"Removed {seat.Name}. Devices returned to Spare.";
    }

    private void ClearSeat(SeatViewModel seat)
    {
        seat.MonitorDeviceName = null;
        seat.MonitorResolution = null;
        seat.KeyboardDeviceId = null;
        seat.MouseDeviceId = null;
        RebuildSpareListsAndOnlineState();
        MarkDirty();
        StatusMessage = $"Cleared devices from {seat.Name}.";
    }

    private void UnassignMonitor(SeatViewModel seat)
    {
        seat.MonitorDeviceName = null;
        seat.MonitorResolution = null;
        RebuildSpareListsAndOnlineState();
        MarkDirty();
    }

    private void UnassignKeyboard(SeatViewModel seat)
    {
        seat.KeyboardDeviceId = null;
        RebuildSpareListsAndOnlineState();
        MarkDirty();
    }

    private void UnassignMouse(SeatViewModel seat)
    {
        seat.MouseDeviceId = null;
        RebuildSpareListsAndOnlineState();
        MarkDirty();
    }

    private void AddStudent()
    {
        int n = Students.Count + 1;
        var profile = new StudentProfile
        {
            Username = $"stu{n}",
            DisplayName = $"Student {n}",
            HomeFolderPath = $@"C:\APNSYSTEM\Students\stu{n}"
        };
        var vm = new StudentViewModel(profile, OnStudentChanged);
        Students.Add(vm);
        SelectedStudent = vm;
        MarkDirty();
    }

    private void RemoveSelectedStudent()
    {
        if (SelectedStudent is null) return;
        string removedId = SelectedStudent.Id;
        foreach (SeatViewModel seat in Seats.Where(s => s.AssignedStudentId == removedId))
        {
            seat.AssignedStudentId = null;
        }
        Students.Remove(SelectedStudent);
        SelectedStudent = Students.FirstOrDefault();
        UpdateSeatStudentLabels();
        MarkDirty();
    }

    private void OpenConfigFolder()
    {
        try
        {
            Directory.CreateDirectory(ConfigDirectory);
            Process.Start(new ProcessStartInfo
            {
                FileName = ConfigDirectory,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not open folder: {ex.Message}";
        }
    }

    private void LoadCollectionsFromConfig()
    {
        _isSuppressingDirty = true;
        try
        {
            Students.Clear();
            foreach (StudentProfile profile in _config.Students)
            {
                Students.Add(new StudentViewModel(profile, OnStudentChanged));
            }
            SelectedStudent = Students.FirstOrDefault();

            Seats.Clear();
            foreach (SeatConfig seat in _config.Seats.OrderBy(s => s.SeatNumber))
            {
                Seats.Add(new SeatViewModel(seat, OnChildChanged));
            }

            UpdateSeatStudentLabels();
        }
        finally
        {
            _isSuppressingDirty = false;
        }
    }

    private void SyncModelsFromViewModels()
    {
        _config.Seats = Seats.Select(s => s.Model).ToList();
        _config.Students = Students.Select(s => s.Model).ToList();
    }

    private void RebuildSpareListsAndOnlineState()
    {
        var assignedMonitors = new HashSet<string>(
            Seats.Where(s => !string.IsNullOrWhiteSpace(s.MonitorDeviceName)).Select(s => s.MonitorDeviceName!),
            StringComparer.OrdinalIgnoreCase);

        var assignedKeyboards = new HashSet<string>(
            Seats.Where(s => !string.IsNullOrWhiteSpace(s.KeyboardDeviceId)).Select(s => s.KeyboardDeviceId!),
            StringComparer.OrdinalIgnoreCase);

        var assignedMice = new HashSet<string>(
            Seats.Where(s => !string.IsNullOrWhiteSpace(s.MouseDeviceId)).Select(s => s.MouseDeviceId!),
            StringComparer.OrdinalIgnoreCase);

        var onlineMonitors = new HashSet<string>(_allMonitors.Select(m => m.DeviceName), StringComparer.OrdinalIgnoreCase);
        var onlineKeyboards = new HashSet<string>(_allKeyboards.Select(k => k.DeviceName), StringComparer.OrdinalIgnoreCase);
        var onlineMice = new HashSet<string>(_allMice.Select(m => m.DeviceName), StringComparer.OrdinalIgnoreCase);

        SpareMonitors.Clear();
        foreach (MonitorInfo m in _allMonitors.Where(m => !assignedMonitors.Contains(m.DeviceName)))
        {
            SpareMonitors.Add(new SpareDeviceItem
            {
                Kind = DeviceKind.Monitor,
                Id = m.DeviceName,
                Title = m.DisplayLabel,
                Subtitle = m.Resolution,
                Resolution = m.Resolution
            });
        }

        SpareKeyboards.Clear();
        foreach (RawInputDeviceItem kb in _allKeyboards.Where(k => !assignedKeyboards.Contains(k.DeviceName)))
        {
            string friendly = _usbResolver.ResolveDisplayName(kb.DeviceName, $"Keyboard #{kb.Index}");
            SpareKeyboards.Add(new SpareDeviceItem
            {
                Kind = DeviceKind.Keyboard,
                Id = kb.DeviceName,
                Title = friendly,
                Subtitle = SeatViewModel.ShortenDeviceId(kb.DeviceName)
            });
        }

        SpareMice.Clear();
        foreach (RawInputDeviceItem mou in _allMice.Where(m => !assignedMice.Contains(m.DeviceName)))
        {
            string friendly = _usbResolver.ResolveDisplayName(mou.DeviceName, $"Mouse #{mou.Index}");
            SpareMice.Add(new SpareDeviceItem
            {
                Kind = DeviceKind.Mouse,
                Id = mou.DeviceName,
                Title = friendly,
                Subtitle = SeatViewModel.ShortenDeviceId(mou.DeviceName)
            });
        }

        foreach (SeatViewModel seat in Seats)
        {
            string? kbName = seat.HasKeyboard ? _usbResolver.ResolveDisplayName(seat.KeyboardDeviceId, "Keyboard") : null;
            string? mouName = seat.HasMouse ? _usbResolver.ResolveDisplayName(seat.MouseDeviceId, "Mouse") : null;
            seat.SetFriendlyNames(kbName, mouName);
            seat.RefreshOnlineFlags(onlineMonitors, onlineKeyboards, onlineMice);
        }

        UpdateSeatStudentLabels();
        OnPropertyChanged(nameof(SpareTotalCount));
        OnPropertyChanged(nameof(ReadySeatsCount));
    }

    private void UpdateSeatStudentLabels()
    {
        var map = Students.ToDictionary(s => s.Id, s => s.DisplayLabel);
        foreach (SeatViewModel seat in Seats)
        {
            seat.AssignedStudentLabel = !string.IsNullOrWhiteSpace(seat.AssignedStudentId) && map.TryGetValue(seat.AssignedStudentId, out string? label)
                ? label
                : "Unassigned";
        }
    }

    private void RefreshAvailableVmxFiles()
    {
        try
        {
            var found = _vmwareLab.Service.DiscoverLocalVmxFiles();
            AvailableVmxFiles.Clear();
            foreach (string path in found)
            {
                AvailableVmxFiles.Add(path);
            }
        }
        catch { }
    }

    private void BrowseSeatVmx(SeatViewModel seat)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = $"Select VMware VM (.vmx) for {seat.Name}",
            Filter = "VMware Virtual Machine (*.vmx)|*.vmx|All Files (*.*)|*.*",
            CheckFileExists = true
        };

        if (dialog.ShowDialog() == true)
        {
            seat.SeatMode = "VMware";
            seat.VmwareVmxPath = dialog.FileName;
            if (!AvailableVmxFiles.Contains(dialog.FileName))
                AvailableVmxFiles.Insert(0, dialog.FileName);
            StatusMessage = $"{seat.Name} bound to VM: {Path.GetFileName(dialog.FileName)}";
        }
    }

    private async Task LaunchAllSeatsAsync()
    {
        SaveConfig();

        var vmSeats = Seats.Where(s => s.IsEnabled && s.IsVmSeat && !string.IsNullOrWhiteSpace(s.VmwareVmxPath)).ToList();
        if (vmSeats.Count == 0)
        {
            MessageBox.Show(
                "No VMware seats configured yet!\n\nOn Seat 2 (and Seat 3):\n1. Switch Mode to 'VMware'\n2. Pick a .vmx file (e.g. G:\\server2\\Windows 11 x64.vmx)\n3. Click 'LAUNCH ALL SEATS' again.",
                "APNSYSTEM — Launch All Seats",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        // Share in-memory VM password (never saved to disk)
        _vmwareLab.Service.SetSessionPassword(EnginePanel.CurrentVmPassword);

        StatusMessage = $"Launching {vmSeats.Count} VMware seat(s) sequentially (1 by 1, 6s cooldown)...";
        IReadOnlyList<SeatOrchestrationReport> reports = await _vmwareLab.StartAllVmSeatsAsync(
            vmSeats.Select(s => s.Model).ToList(),
            onProgress: msg => Application.Current.Dispatcher.Invoke(() => StatusMessage = msg),
            delayBetweenSeatsSeconds: 6);

        int okCount = 0;
        var summaryLines = new List<string>();
        foreach (SeatOrchestrationReport rep in reports)
        {
            SeatViewModel? vm = Seats.FirstOrDefault(s => s.SeatNumber == rep.SeatNumber);
            if (vm is not null) vm.IsRunningLive = rep.Ok;
            if (rep.Ok) okCount++;
            summaryLines.Add($"• {rep.SeatName}: {(rep.Ok ? "READY" : "WARN")} — {rep.Message}");
        }

        StatusMessage = $"Sequential launch done: {okCount}/{reports.Count} VMware seat(s) opened in separate windows on assigned monitors.";
        if (okCount < reports.Count)
        {
            MessageBox.Show(
                string.Join("\n", summaryLines) + "\n\nTip: If a VM is TPM-encrypted, enter its VM Password in the Engine tab.",
                "APNSYSTEM — Seat Launch Report",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
    }

    private async Task LaunchSingleSeatAsync(SeatViewModel seat)
    {
        if (!seat.IsVmSeat || string.IsNullOrWhiteSpace(seat.VmwareVmxPath))
        {
            StatusMessage = $"{seat.Name} is not assigned a VMware .vmx file.";
            return;
        }

        SaveConfig();
        _vmwareLab.Service.SetSessionPassword(EnginePanel.CurrentVmPassword);
        SeatOrchestrationReport rep = await _vmwareLab.StartSingleVmSeatAsync(
            seat.Model,
            onProgress: msg => Application.Current.Dispatcher.Invoke(() => StatusMessage = msg));
        seat.IsRunningLive = rep.Ok;
        StatusMessage = $"{seat.Name}: {rep.Message}";
    }

    private async Task StopSingleSeatAsync(SeatViewModel seat)
    {
        if (string.IsNullOrWhiteSpace(seat.VmwareVmxPath)) return;
        _vmwareLab.Service.SetSessionPassword(EnginePanel.CurrentVmPassword);
        StatusMessage = $"Stopping {seat.Name} gracefully...";
        SeatOrchestrationReport rep = await _vmwareLab.StopSingleVmSeatAsync(seat.Model, soft: true);
        if (rep.Ok) seat.IsRunningLive = false;
        StatusMessage = $"{seat.Name}: {rep.Message}";
    }

    private void BindUsbForSeat(SeatViewModel seat)
    {
        if (string.IsNullOrWhiteSpace(seat.VmwareVmxPath) || !File.Exists(seat.VmwareVmxPath))
        {
            StatusMessage = $"Assign a valid .vmx file to {seat.Name} first.";
            return;
        }

        var logged = VMwareUsbLogParser.ReadLatestFromVmx(seat.VmwareVmxPath);
        var summaries = _vmwareLab.Service.BuildUsbBindingsForSeat(seat.Model, Seats.Select(s => s.Model));
        if (summaries.Count == 0)
        {
            StatusMessage = $"{seat.Name} has no USB VID:PID keyboard/mouse assigned yet. Use Identify first.";
            return;
        }

        var lines = new List<string>();
        var usbPairs = new List<(string VendorId, string ProductId)>();
        foreach (var s in summaries)
        {
            var match = VMwareUsbLogParser.FindMatch(logged, s.VendorId, s.ProductId);
            string display = match is not null
                ? $"{match.Name} (vid:{s.VendorId.ToLower()} pid:{s.ProductId.ToLower()} path:{match.PortPath})"
                : $"vid:{s.VendorId.ToLower()} pid:{s.ProductId.ToLower()}";
            lines.Add($"• {s.DeviceKind}: {display}");
            usbPairs.Add((s.VendorId, s.ProductId));
        }

        VMwareActionResult patch = _vmwareLab.Service.ApplySeatConfigurationToVmx(
            seat.VmwareVmxPath,
            $"APNSYSTEM - {seat.Name}",
            usbPairs,
            fullScreenAtPowerOn: true,
            hardenForStudent: seat.Model.HardenVmForStudent);

        if (patch.Ok)
        {
            StatusMessage = $"{seat.Name} USB auto-connect written to .vmx!";
            MessageBox.Show(
                $"{seat.Name} USB rules saved to:\n{seat.VmwareVmxPath}\n\n" +
                string.Join("\n", lines),
                "APNSYSTEM — USB Bound",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        else
        {
            StatusMessage = $"{seat.Name}: VM locked/encrypted — use exact menu names shown.";
            MessageBox.Show(
                $"Could not write .vmx directly ({patch.Error}).\n\n" +
                $"For encrypted/running Windows 11 VM, connect these EXACT entries in\nPlayer -> Removable Devices -> Connect (Disconnect from Host):\n\n" +
                string.Join("\n", lines),
                $"APNSYSTEM — {seat.Name} Exact USB Menu Names",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
    }

    private async Task StopAllSeatsAsync()
    {
        var vmSeats = Seats.Where(s => s.IsVmSeat && !string.IsNullOrWhiteSpace(s.VmwareVmxPath)).ToList();
        if (vmSeats.Count == 0)
        {
            StatusMessage = "No VMware seats assigned to stop.";
            return;
        }

        _vmwareLab.Service.SetSessionPassword(EnginePanel.CurrentVmPassword);
        StatusMessage = $"Stopping {vmSeats.Count} VMware seat(s) gracefully...";
        var reports = await _vmwareLab.StopAllVmSeatsAsync(vmSeats.Select(s => s.Model).ToList(), soft: true);

        foreach (SeatOrchestrationReport rep in reports)
        {
            SeatViewModel? vm = Seats.FirstOrDefault(s => s.SeatNumber == rep.SeatNumber);
            if (vm is not null && rep.Ok) vm.IsRunningLive = false;
        }

        StatusMessage = $"Stopped {reports.Count(r => r.Ok)}/{reports.Count} VMware seat(s).";
    }

    private void RecalculateCapacity()
    {
        if (Specs is null) return;

        _capacity = _capacityCalculator.Calculate(
            Specs.TotalRamGb,
            Specs.LogicalThreads,
            _allMonitors.Count,
            ExtraUsbDisplayAdapters);

        CapacitySummaryText =
            $"Capacity: {_capacity.SafeSeats} seats safe  (RAM {_capacity.RamSeats} | CPU {_capacity.CpuSeats} | Display {_capacity.DisplaySeats})";
    }

    private void OnChildChanged()
    {
        UpdateSeatStudentLabels();
        OnPropertyChanged(nameof(ReadySeatsCount));
        MarkDirty();
    }

    private void OnStudentChanged()
    {
        UpdateSeatStudentLabels();
        MarkDirty();
    }

    private void MarkDirty()
    {
        if (!_isSuppressingDirty)
        {
            IsDirty = true;
        }
    }

    public void Dispose()
    {
        _rawInputListener.Dispose();
    }
}
