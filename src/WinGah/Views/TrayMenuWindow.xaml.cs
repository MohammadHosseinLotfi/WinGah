using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using WinGah.Interop;
using WinGah.Services;

namespace WinGah.Views;

public partial class TrayMenuWindow : Window
{
    public event Action? OpenCalendarRequested;
    public event Action? OpenSettingsRequested;
    public event Action? CopyNumericRequested;
    public event Action? CopyLongRequested;
    public event Action? ToggleDndRequested;
    public event Action? ToggleTaskbarWidgetRequested;
    public event Action? ToggleStartupRequested;
    public event Action? ExitRequested;

    public TrayMenuWindow()
    {
        InitializeComponent();
        GraphicsPerformanceService.ConfigureCardShadow(MenuCardShadowBorder);
        SourceInitialized += (_, _) =>
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            int exStyle = NativeMethods.GetWindowLongW(hwnd, NativeMethods.GWL_EXSTYLE);
            NativeMethods.SetWindowLongW(hwnd, NativeMethods.GWL_EXSTYLE, exStyle | NativeMethods.WS_EX_TOOLWINDOW);
        };
    }

    public void ShowAtScreenPoint(
        int screenX,
        int screenY,
        string headerDate,
        string numericSample,
        string longSample,
        string hotkeyHint,
        bool showTaskbarWidget,
        bool startWithWindows,
        bool isManualDndChecked = false,
        string dndHint = "")
    {
        HeaderDateText.Text = headerDate;
        CopyNumericText.Text = $"کپی تاریخ ({numericSample})";
        CopyLongText.Text = $"کپی حروفی ({longSample})";
        HotkeyHintText.Text = hotkeyHint;
        DndCheck.Visibility = isManualDndChecked ? Visibility.Visible : Visibility.Hidden;
        DndStatusHintText.Text = !string.IsNullOrWhiteSpace(dndHint) ? $"({dndHint})" : "";
        TaskbarCheck.Visibility = showTaskbarWidget ? Visibility.Visible : Visibility.Hidden;
        StartupCheck.Visibility = startWithWindows ? Visibility.Visible : Visibility.Hidden;

        // Measure to position cleanly above taskbar & inside screen bounds
        Opacity = 0;
        Show();
        UpdateLayout();

        var source = PresentationSource.FromVisual(this);
        double scaleX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        double scaleY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

        double dipX = screenX / scaleX;
        double dipY = screenY / scaleY;
        Rect work = SystemParameters.WorkArea;

        double left = dipX - ActualWidth + 16;
        if (left < work.Left + 4) left = work.Left + 4;
        if (left + ActualWidth > work.Right - 4) left = work.Right - ActualWidth - 4;

        double top = dipY - ActualHeight + 4;
        if (top < work.Top + 4) top = work.Top + 4;
        if (top + ActualHeight > work.Bottom - 2) top = work.Bottom - ActualHeight - 2;

        Left = left;
        Top = top;
        Opacity = 1;

        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        NativeMethods.SetForegroundWindow(hwnd);
        Activate();
    }

    private void OnDeactivated(object? sender, EventArgs e)
    {
        Hide();
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Hide();
            e.Handled = true;
        }
    }

    private void OnOpenCalendar(object sender, RoutedEventArgs e)
    {
        Hide();
        OpenCalendarRequested?.Invoke();
    }

    private void OnCopyNumeric(object sender, RoutedEventArgs e)
    {
        Hide();
        CopyNumericRequested?.Invoke();
    }

    private void OnCopyLong(object sender, RoutedEventArgs e)
    {
        Hide();
        CopyLongRequested?.Invoke();
    }

    private void OnToggleDnd(object sender, RoutedEventArgs e)
    {
        Hide();
        ToggleDndRequested?.Invoke();
    }

    private void OnToggleTaskbarWidget(object sender, RoutedEventArgs e)
    {
        Hide();
        ToggleTaskbarWidgetRequested?.Invoke();
    }

    private void OnToggleStartup(object sender, RoutedEventArgs e)
    {
        Hide();
        ToggleStartupRequested?.Invoke();
    }

    private void OnOpenSettings(object sender, RoutedEventArgs e)
    {
        Hide();
        OpenSettingsRequested?.Invoke();
    }

    private void OnExit(object sender, RoutedEventArgs e)
    {
        Hide();
        ExitRequested?.Invoke();
    }
}
