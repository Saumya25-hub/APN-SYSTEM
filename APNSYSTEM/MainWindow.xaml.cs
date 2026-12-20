using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using APNSYSTEM.Services;
using APNSYSTEM.ViewModels;
using APNSYSTEM.Views;

namespace APNSYSTEM;

public partial class MainWindow : Window
{
    private const string DragFormat = "APNSYSTEM_SPARE_DEVICE";
    private readonly MainViewModel _viewModel;
    private readonly DeviceService _deviceService = new();
    private readonly MultiSeatRawInputRouter _liveRouter = new();
    private readonly List<SeatWorkspaceWindow> _liveWindows = [];
    private Point _dragStartPoint;
    private bool _liveModeActive;

    public MainWindow()
    {
        InitializeComponent();
        _viewModel = new MainViewModel();
        DataContext = _viewModel;

        _liveRouter.OnSeatKeyDown += e => Dispatcher.Invoke(() =>
        {
            SeatWorkspaceWindow? win = _liveWindows.FirstOrDefault(w => w.SeatNumber == e.SeatNumber);
            win?.ApplyKeyEvent(e);
        });

        _liveRouter.OnSeatMouse += e => Dispatcher.Invoke(() =>
        {
            SeatWorkspaceWindow? win = _liveWindows.FirstOrDefault(w => w.SeatNumber == e.SeatNumber);
            win?.ApplyMouseEvent(e);
        });

        _liveRouter.OnExitHotkey += () => Dispatcher.Invoke(StopLiveMode);

        Loaded += (_, _) => _viewModel.AttachWindow(this);
        Closed += (_, _) =>
        {
            StopLiveMode();
            _liveRouter.Dispose();
            _viewModel.Dispose();
        };
    }

    private void SpareDevice_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _dragStartPoint = e.GetPosition(null);
            return;
        }

        Point current = e.GetPosition(null);
        if (Math.Abs(current.X - _dragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(current.Y - _dragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        if (sender is FrameworkElement { DataContext: SpareDeviceItem item })
        {
            var data = new DataObject(DragFormat, item);
            DragDrop.DoDragDrop(sender as DependencyObject, data, DragDropEffects.Move);
        }
    }

    private void SeatCard_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DragFormat))
        {
            e.Effects = DragDropEffects.Move;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }

        e.Handled = true;
    }

    private void SeatCard_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DragFormat))
        {
            return;
        }

        if (e.Data.GetData(DragFormat) is SpareDeviceItem device &&
            sender is FrameworkElement { DataContext: SeatViewModel seat })
        {
            _viewModel.AssignDeviceToSeat(device, seat);
        }

        e.Handled = true;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _viewModel.IsIdentifying)
        {
            _viewModel.CancelIdentify();
            e.Handled = true;
        }
    }

    private void HelpButton_Click(object sender, RoutedEventArgs e)
    {
        MessageBox.Show(
            "APNSYSTEM Quick Guide (Phase 2 — Seat Manager)\n\n" +
            "1. Check the bottom bar for safe seat capacity.\n" +
            "2. Drag monitors, keyboards, or mice from SYSTEM (left) onto any Seat card (right).\n" +
            "3. Or click 'Identify' on a seat's Keyboard/Mouse slot and press a key / click that physical device.\n" +
            "4. Assign a Student profile to each seat from the Students tab.\n" +
            "5. Click 'Apply (Save Config)' to atomically save config.json (with .bak backup).\n\n" +
            "Note: Real multi-session engine activation & input routing belong to Phase 3 (pending Phase 0 verification).",
            "APNSYSTEM Help",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    private void ExitButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void VmPasswordBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.PasswordBox pb)
        {
            _viewModel.EnginePanel.SetVmPassword(pb.Password);
        }
    }

    private void SmartStartButton_Click(object sender, RoutedEventArgs e)
    {
        if (_liveModeActive)
        {
            StopLiveMode();
            return;
        }

        _viewModel.CancelIdentify();

        var candidateSeats = _viewModel.Seats
            .Where(s => s.IsEnabled && (s.HasKeyboard || s.HasMouse))
            .OrderBy(s => s.SeatNumber)
            .ToList();

        if (candidateSeats.Count == 0)
        {
            MessageBox.Show(
                "Assign at least one Keyboard or Mouse to Seat 1 / Seat 2 first (use Identify or Drag-Drop).",
                "APNSYSTEM — Smart Start",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        IReadOnlyList<MonitorBounds> allBounds = _deviceService.GetMonitorBounds();
        if (allBounds.Count == 0)
        {
            MessageBox.Show("No active monitors detected.", "APNSYSTEM — Smart Start", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        // Auto-assign monitors if user hasn't dragged them yet so 2-seat testing works immediately
        var usedMonitors = new HashSet<string>(
            candidateSeats.Where(s => s.HasMonitor).Select(s => s.MonitorDeviceName!),
            StringComparer.OrdinalIgnoreCase);

        var seatMonitorMap = new Dictionary<int, MonitorBounds>();
        foreach (SeatViewModel seat in candidateSeats)
        {
            MonitorBounds? chosen = null;
            if (seat.HasMonitor)
            {
                chosen = allBounds.FirstOrDefault(b => string.Equals(b.DeviceName, seat.MonitorDeviceName, StringComparison.OrdinalIgnoreCase));
            }
            if (chosen is null)
            {
                chosen = allBounds.FirstOrDefault(b => !usedMonitors.Contains(b.DeviceName)) ?? allBounds[0];
                usedMonitors.Add(chosen.DeviceName);
            }
            seatMonitorMap[seat.SeatNumber] = chosen;
        }

        _liveRouter.ConfigureRoutes(candidateSeats.Select(s => (s.SeatNumber, s.KeyboardDeviceId, s.MouseDeviceId)));
        if (!_liveRouter.Start(this))
        {
            MessageBox.Show("Could not start Raw Input router (RegisterRawInputDevices failed).", "APNSYSTEM — Smart Start", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        _liveModeActive = true;
        _liveWindows.Clear();

        foreach (SeatViewModel seat in candidateSeats)
        {
            var win = new SeatWorkspaceWindow(
                seat.SeatNumber,
                seat.Name,
                seat.AssignedStudentLabel,
                seatMonitorMap[seat.SeatNumber],
                seat.KeyboardDeviceId,
                seat.MouseDeviceId,
                StopLiveMode);

            _liveWindows.Add(win);
            win.Show();
        }
    }

    private void StopLiveMode()
    {
        if (!_liveModeActive && _liveWindows.Count == 0)
        {
            return;
        }

        _liveModeActive = false;
        _liveRouter.Stop();

        foreach (SeatWorkspaceWindow win in _liveWindows.ToList())
        {
            try
            {
                win.Close();
            }
            catch
            {
                // Already closing
            }
        }
        _liveWindows.Clear();
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!_viewModel.IsDirty)
        {
            return;
        }

        MessageBoxResult result = MessageBox.Show(
            "You have unsaved seat or student changes. Save config before exiting?",
            "APNSYSTEM — Unsaved Changes",
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Warning);

        if (result == MessageBoxResult.Cancel)
        {
            e.Cancel = true;
        }
        else if (result == MessageBoxResult.Yes)
        {
            _viewModel.SaveConfig();
        }
    }
}
