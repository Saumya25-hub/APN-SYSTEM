using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using APNSYSTEM.Services;

namespace APNSYSTEM.Views;

public partial class SeatWorkspaceWindow : Window
{
    private readonly int _seatNumber;
    private readonly MonitorBounds _bounds;
    private readonly Action _onExitRequested;
    private readonly SolidColorBrush _accentBrush;

    private double _cursorX = 240;
    private double _cursorY = 240;
    private long _kbEvents;
    private long _mouseEvents;
    private int _clickCounter;

    private static readonly Color[] SeatColors =
    [
        Color.FromRgb(59, 130, 246),  // Seat 1: Blue
        Color.FromRgb(34, 197, 94),   // Seat 2: Green
        Color.FromRgb(245, 158, 11),  // Seat 3: Amber
        Color.FromRgb(168, 85, 247),  // Seat 4: Purple
        Color.FromRgb(236, 72, 153)   // Seat 5: Pink
    ];

    public int SeatNumber => _seatNumber;

    public SeatWorkspaceWindow(
        int seatNumber,
        string seatName,
        string studentLabel,
        MonitorBounds bounds,
        string? keyboardId,
        string? mouseId,
        Action onExitRequested)
    {
        InitializeComponent();

        _seatNumber = seatNumber;
        _bounds = bounds;
        _onExitRequested = onExitRequested;

        Color accent = SeatColors[(seatNumber - 1) % SeatColors.Length];
        _accentBrush = new SolidColorBrush(accent);

        SeatTitleText.Text = seatName.ToUpperInvariant();
        StudentText.Text = studentLabel;
        MonitorText.Text = $"{bounds.DeviceName} ({bounds.Width} x {bounds.Height})";
        DeviceIdsText.Text = $"KB: {keyboardId ?? "(none)"}  |  Mouse: {mouseId ?? "(none)"}";

        HeaderBorder.BorderBrush = _accentBrush;
        SeatBadge.Background = _accentBrush;
        CounterBtn.BorderBrush = _accentBrush;
        EditorBorder.BorderBrush = _accentBrush;
        VirtualCursor.Fill = _accentBrush;
        CursorTag.Background = _accentBrush;
        CursorTagText.Text = $"S{seatNumber}";

        // Place window on assigned physical monitor before showing
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = bounds.Left;
        Top = bounds.Top;
        Width = bounds.Width;
        Height = bounds.Height;
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        // Convert physical monitor pixels into WPF DIPs for exact multi-monitor DPI alignment
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        Left = _bounds.Left / dpi.DpiScaleX;
        Top = _bounds.Top / dpi.DpiScaleY;
        Width = _bounds.Width / dpi.DpiScaleX;
        Height = _bounds.Height / dpi.DpiScaleY;

        _cursorX = ActualWidth / 2.0;
        _cursorY = ActualHeight / 2.0;
        PositionCursor();
    }

    public void ApplyKeyEvent(SeatKeyEvent e)
    {
        _kbEvents++;
        if (e.IsBackspace)
        {
            if (TypingPadText.Text.Length > 0)
            {
                TypingPadText.Text = TypingPadText.Text[..^1];
            }
        }
        else
        {
            TypingPadText.Text += e.Text;
        }

        LastActionText.Text = $"Seat {_seatNumber} KB active (VK 0x{e.VirtualKey:X2})";
        UpdateCounters();
    }

    public void ApplyMouseEvent(SeatMouseEvent e)
    {
        _mouseEvents++;
        double maxX = Math.Max(10, ActualWidth - 20);
        double maxY = Math.Max(10, ActualHeight - 20);

        _cursorX = Math.Clamp(_cursorX + e.DeltaX * 1.15, 0, maxX);
        _cursorY = Math.Clamp(_cursorY + e.DeltaY * 1.15, 0, maxY);
        PositionCursor();

        if (e.ButtonDownFlags != 0)
        {
            HandleVirtualClick(new Point(_cursorX, _cursorY));
        }

        UpdateCounters();
    }

    private void HandleVirtualClick(Point pos)
    {
        if (IsPointInside(CounterBtn, pos))
        {
            _clickCounter++;
            CounterBtnText.Text = $"Click Me (+1): {_clickCounter}";
            LastActionText.Text = $"Seat {_seatNumber} Mouse clicked Counter -> {_clickCounter}!";
        }
        else if (IsPointInside(TimestampBtn, pos))
        {
            TypingPadText.Text += $"[{DateTime.Now:HH:mm:ss}] ";
            LastActionText.Text = $"Seat {_seatNumber} Mouse inserted timestamp.";
        }
        else if (IsPointInside(ClearBtn, pos))
        {
            TypingPadText.Text = string.Empty;
            LastActionText.Text = $"Seat {_seatNumber} Mouse cleared notes.";
        }
        else if (IsPointInside(ExitButtonHost, pos))
        {
            _onExitRequested();
        }
        else
        {
            LastActionText.Text = $"Seat {_seatNumber} Mouse clicked ({pos.X:0}, {pos.Y:0})";
        }
    }

    private bool IsPointInside(FrameworkElement element, Point windowPos)
    {
        if (!element.IsVisible) return false;
        Point topLeft = element.TranslatePoint(new Point(0, 0), RootGrid);
        var rect = new Rect(topLeft, new Size(element.ActualWidth, element.ActualHeight));
        return rect.Contains(windowPos);
    }

    private void PositionCursor()
    {
        Canvas.SetLeft(VirtualCursor, _cursorX);
        Canvas.SetTop(VirtualCursor, _cursorY);
        Canvas.SetLeft(CursorTag, _cursorX + 18);
        Canvas.SetTop(CursorTag, _cursorY + 20);
    }

    private void UpdateCounters()
    {
        EventCounterText.Text = $"KB: {_kbEvents}  |  Mouse: {_mouseEvents}";
    }

    private void ExitButton_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _onExitRequested();
    }
}
