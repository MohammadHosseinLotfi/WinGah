using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using WinGah.Interop;
using WinGah.Services;

namespace WinGah.Views;

public partial class TaskbarClockWindow : Window
{
    private bool _isLightTaskbar;
    private bool _isHovered;
    private bool _isFlyoutOpen;
    private bool _isVerticalMode;
    private bool _isCompactVerticalMode;
    private IntPtr _hwnd;
    private IntPtr _ownerTrayHwnd;

    public event Action? Clicked;
    public event Action<int, int>? RightClicked;

    public IntPtr Handle => _hwnd;
    public bool IsVerticalMode => _isVerticalMode;
    public bool IsCompactVerticalMode => _isCompactVerticalMode;

    public TaskbarClockWindow()
    {
        InitializeComponent();
        SourceInitialized += OnSourceInitialized;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        int exStyle = NativeMethods.GetWindowLongW(_hwnd, NativeMethods.GWL_EXSTYLE);
        exStyle |= NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TOPMOST;
        NativeMethods.SetWindowLongW(_hwnd, NativeMethods.GWL_EXSTYLE, exStyle);

        // Prevent Aero Peek / Show Desktop preview from flickering or hiding the clock widget
        int exclude = 1;
        NativeMethods.DwmSetWindowAttribute(_hwnd, NativeMethods.DWMWA_EXCLUDED_FROM_PEEK, ref exclude, sizeof(int));
    }

    /// <summary>
    /// Binds Shell_TrayWnd as the Win32 owner (GWLP_HWNDPARENT) of this non-child WS_POPUP window.
    /// Windows kernel guarantees owned windows remain atomically above their owner even when the taskbar is clicked!
    /// </summary>
    public bool AttachToTaskbarOwner(IntPtr trayHwnd)
    {
        if (_hwnd == IntPtr.Zero || trayHwnd == IntPtr.Zero) return false;
        if (_ownerTrayHwnd == trayHwnd && NativeMethods.IsWindow(trayHwnd)) return false;

        NativeMethods.SetWindowLongPtrW(_hwnd, NativeMethods.GWLP_HWNDPARENT, trayHwnd);
        _ownerTrayHwnd = trayHwnd;
        return true;
    }

    public void SetLayoutMode(TaskbarEdge edge, double constrainedWidthDip, bool isCompactVertical)
    {
        bool isVertical = edge is TaskbarEdge.Left or TaskbarEdge.Right;
        bool compact = isVertical && isCompactVertical;

        if (isVertical)
        {
            if (!_isVerticalMode || _isCompactVerticalMode != compact)
            {
                SizeToContent = SizeToContent.Manual;
                PillBorder.MinWidth = 0;
                PillBorder.Padding = compact ? new Thickness(1, 2, 1, 2) : new Thickness(6, 2, 6, 2);

                TimeText.FontSize = compact ? 11.4 : 13.0;
                TimeText.LineHeight = compact ? 14.5 : 16;
                DateText.FontSize = compact ? 10.2 : 11.5;
                DateText.LineHeight = compact ? 13.5 : 15;
                DateText.Margin = new Thickness(0, 1, 0, 0);
            }

            if (constrainedWidthDip > 0 && Math.Abs(Width - constrainedWidthDip) >= 0.5)
                Width = constrainedWidthDip;
        }
        else if (_isVerticalMode || SizeToContent != SizeToContent.Width)
        {
            PillBorder.MinWidth = 90;
            PillBorder.Padding = new Thickness(11, 2, 11, 2);

            TimeText.FontSize = 13.2;
            TimeText.LineHeight = 16;
            DateText.FontSize = 11.8;
            DateText.LineHeight = 15;
            DateText.Margin = new Thickness(0, 1, 0, 0);

            Width = double.NaN;
            SizeToContent = SizeToContent.Width;
        }

        _isVerticalMode = isVertical;
        _isCompactVerticalMode = compact;
    }

    public void ApplyPositionIfChanged(double leftDip, double topDip, double widthDip, double heightDip)
    {
        if (widthDip > 0 && Math.Abs(Width - widthDip) >= 0.5)
            Width = widthDip;
        if (Math.Abs(Height - heightDip) >= 0.5)
            Height = heightDip;
        if (Math.Abs(Left - leftDip) >= 0.5)
            Left = leftDip;
        if (Math.Abs(Top - topDip) >= 0.5)
            Top = topDip;
    }

    public void EnsureAboveTaskbar(IntPtr trayHwnd)
    {
        if (_hwnd == IntPtr.Zero || !IsVisible) return;

        bool ownerAttached = AttachToTaskbarOwner(trayHwnd);

        // Only touch Z-order when owner was freshly attached or window actually fell behind taskbar
        if (!ownerAttached && trayHwnd != IntPtr.Zero && NativeMethods.IsWindowAbove(_hwnd, trayHwnd))
            return;

        NativeMethods.SetWindowPos(
            _hwnd,
            NativeMethods.HWND_TOPMOST,
            0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOSENDCHANGING);

        // Also assert HWND_TOP within the topmost band for cases where Shell_TrayWnd was just activated
        if (trayHwnd != IntPtr.Zero && !NativeMethods.IsWindowAbove(_hwnd, trayHwnd))
        {
            NativeMethods.SetWindowPos(
                _hwnd,
                NativeMethods.HWND_TOP,
                0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOSENDCHANGING);
        }
    }

    public void UpdateClock(string timeText, string dateText, string tooltip)
    {
        if (TimeText.Text != timeText)
            TimeText.Text = timeText;
        if (DateText.Text != dateText)
            DateText.Text = dateText;
        ToolTip = tooltip;
    }

    public void ApplyTaskbarAppearance(bool isLightTaskbar, string accentHex)
    {
        _isLightTaskbar = isLightTaskbar;

        try
        {
            var accent = (Color)ColorConverter.ConvertFromString(accentHex);
            ActiveBar.Background = new SolidColorBrush(accent);
        }
        catch { }

        if (_isLightTaskbar)
        {
            TimeText.Foreground = new SolidColorBrush(Color.FromRgb(17, 24, 39));
            DateText.Foreground = new SolidColorBrush(Color.FromRgb(31, 41, 55));
        }
        else
        {
            TimeText.Foreground = new SolidColorBrush(Color.FromRgb(248, 250, 252));
            DateText.Foreground = new SolidColorBrush(Color.FromRgb(226, 232, 240));
        }

        RefreshPillVisual();
    }

    public void SetFlyoutOpenState(bool isOpen)
    {
        _isFlyoutOpen = isOpen;
        RefreshPillVisual();
    }

    private void RefreshPillVisual()
    {
        if (_isHovered || _isFlyoutOpen)
        {
            PillBorder.Background = _isLightTaskbar
                ? new SolidColorBrush(Color.FromArgb(_isFlyoutOpen ? (byte)26 : (byte)16, 0, 0, 0))
                : new SolidColorBrush(Color.FromArgb(_isFlyoutOpen ? (byte)32 : (byte)20, 255, 255, 255));
            PillBorder.BorderBrush = _isLightTaskbar
                ? new SolidColorBrush(Color.FromArgb(24, 0, 0, 0))
                : new SolidColorBrush(Color.FromArgb(26, 255, 255, 255));
        }
        else
        {
            PillBorder.Background = Brushes.Transparent;
            PillBorder.BorderBrush = Brushes.Transparent;
        }
    }

    private void OnMouseEnter(object sender, MouseEventArgs e)
    {
        _isHovered = true;
        RefreshPillVisual();
    }

    private void OnMouseLeave(object sender, MouseEventArgs e)
    {
        _isHovered = false;
        RefreshPillVisual();
    }

    private void OnLeftClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        Clicked?.Invoke();
    }

    private void OnRightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        NativeMethods.GetCursorPos(out var pt);
        RightClicked?.Invoke(pt.X, pt.Y);
    }
}
