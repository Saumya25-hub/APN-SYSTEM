using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using APNSYSTEM.ViewModels;

namespace APNSYSTEM;

public partial class MainWindow : Window
{
    private const string DragFormat = "APNSYSTEM_SPARE_DEVICE";
    private readonly MainViewModel _viewModel;
    private Point _dragStartPoint;

    public MainWindow()
    {
        InitializeComponent();
        _viewModel = new MainViewModel();
        DataContext = _viewModel;

        Loaded += (_, _) => _viewModel.AttachWindow(this);
        Closed += (_, _) => _viewModel.Dispose();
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
