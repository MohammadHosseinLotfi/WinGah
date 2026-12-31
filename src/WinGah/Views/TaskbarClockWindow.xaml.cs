using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using WinGah.Interop;
using WinGah.Services;

namespace WinGah.Views;

public partial class TaskbarClockWindow : Window
{
    private const int WM_NCHITTEST = 0x0084;
    private const int WM_MOUSEACTIVATE = 0x0021;
    private static readonly IntPtr HTCLIENT = new(1);
    private static readonly IntPtr MA_NOACTIVATE = new(3);

    // Non-zero 1/255 alpha brushes: visually identical to Transparent on dark/light taskbars,
    // yet Windows WS_EX_LAYERED hit-testing treats 100% of the pill area (not just glyph strokes!) as clickable.
    private static readonly SolidColorBrush HitTestDarkIdleBrush = CreateFrozenBrush(Color.FromArgb(1, 0, 0, 0));
    private static readonly SolidColorBrush HitTestLightIdleBrush = CreateFrozenBrush(Color.FromArgb(1, 255, 255, 255));
    private static readonly SolidColorBrush LightTimeBrush = CreateFrozenBrush(Color.FromRgb(17, 24, 39));
    private static readonly SolidColorBrush LightDateBrush = CreateFrozenBrush(Color.FromRgb(31, 41, 55));
    private static readonly SolidColorBrush DarkTimeBrush = CreateFrozenBrush(Color.FromRgb(248, 250, 252));
    private static readonly SolidColorBrush DarkDateBrush = CreateFrozenBrush(Color.FromRgb(226, 232, 240));
    private static readonly SolidColorBrush LightHoverBgBrush = CreateFrozenBrush(Color.FromArgb(16, 0, 0, 0));
    private static readonly SolidColorBrush LightOpenBgBrush = CreateFrozenBrush(Color.FromArgb(26, 0, 0, 0));
    private static readonly SolidColorBrush DarkHoverBgBrush = CreateFrozenBrush(Color.FromArgb(20, 255, 255, 255));
    private static readonly SolidColorBrush DarkOpenBgBrush = CreateFrozenBrush(Color.FromArgb(32, 255, 255, 255));
    private static readonly SolidColorBrush LightHoverBorderBrush = CreateFrozenBrush(Color.FromArgb(24, 0, 0, 0));
    private static readonly SolidColorBrush DarkHoverBorderBrush = CreateFrozenBrush(Color.FromArgb(26, 255, 255, 255));

    private static SolidColorBrush CreateFrozenBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private string _lastTooltip = "";

    private bool _isLightTaskbar;
    private bool _isHovered;
    private bool _isFlyoutOpen;
    private bool _leftButtonPressed;
    private TaskbarClockDensity _currentDensity = TaskbarClockDensity.FullHorizontal;
    private IntPtr _hwnd;
    private IntPtr _ownerTrayHwnd;

    public event Action? Clicked;
    public event Action<int, int>? RightClicked;

    public IntPtr Handle => _hwnd;
    public TaskbarClockDensity CurrentDensity => _currentDensity;
    public bool IsVerticalMode => _currentDensity is TaskbarClockDensity.FullVertical or TaskbarClockDensity.CompactVertical;

    public TaskbarClockWindow()
    {
        InitializeComponent();
        SourceInitialized += OnSourceInitialized;
        LostMouseCapture += (_, _) => _leftButtonPressed = false;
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

        // Ensure clicks never trigger focus/activation races and full client rect always receives mouse events
        if (HwndSource.FromHwnd(_hwnd) is HwndSource source)
            source.AddHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_MOUSEACTIVATE)
        {
            handled = true;
            return MA_NOACTIVATE;
        }
        if (msg == WM_NCHITTEST)
        {
            handled = true;
            return HTCLIENT;
        }
        return IntPtr.Zero;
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

    public void SetLayoutMode(TaskbarClockDensity density, double constrainedWidthDip)
    {
        switch (density)
        {
            case TaskbarClockDensity.CompactVertical:
                if (_currentDensity != density || SizeToContent != SizeToContent.Manual)
                {
                    SizeToContent = SizeToContent.Manual;
                    ContentStack.Orientation = Orientation.Vertical;
                    InlineSeparator.Visibility = Visibility.Collapsed;
                    DateText.Visibility = Visibility.Visible;
                    PillBorder.MinWidth = 0;
                    PillBorder.CornerRadius = new CornerRadius(5);
                    PillBorder.Padding = new Thickness(1, 2, 1, 2);
                    TimeText.FontSize = 12;
                    TimeText.LineHeight = 15;
                    DateText.FontSize = 11;
                    DateText.LineHeight = 14;
                    DateText.Margin = new Thickness(0, 1, 0, 0);
                }
                if (constrainedWidthDip > 0 && Math.Abs(Width - constrainedWidthDip) >= 0.5)
                    Width = constrainedWidthDip;
                break;

            case TaskbarClockDensity.FullVertical:
                if (_currentDensity != density || SizeToContent != SizeToContent.Manual)
                {
                    SizeToContent = SizeToContent.Manual;
                    ContentStack.Orientation = Orientation.Vertical;
                    InlineSeparator.Visibility = Visibility.Collapsed;
                    DateText.Visibility = Visibility.Visible;
                    PillBorder.MinWidth = 0;
                    PillBorder.CornerRadius = new CornerRadius(6);
                    PillBorder.Padding = new Thickness(6, 2, 6, 2);
                    TimeText.FontSize = 14;
                    TimeText.LineHeight = 17;
                    DateText.FontSize = 12;
                    DateText.LineHeight = 15;
                    DateText.Margin = new Thickness(0, 1, 0, 0);
                }
                if (constrainedWidthDip > 0 && Math.Abs(Width - constrainedWidthDip) >= 0.5)
                    Width = constrainedWidthDip;
                break;

            case TaskbarClockDensity.InlineFullHorizontal:
                if (_currentDensity != density || SizeToContent != SizeToContent.Width)
                {
                    ContentStack.Orientation = Orientation.Horizontal;
                    InlineSeparator.Margin = new Thickness(6.5, 0, 6.5, 1.5);
                    InlineSeparator.Visibility = Visibility.Visible;
                    DateText.Visibility = Visibility.Visible;
                    PillBorder.MinWidth = 0;
                    PillBorder.CornerRadius = new CornerRadius(5);
                    PillBorder.Padding = new Thickness(8, 1, 8, 1);
                    TimeText.FontSize = 13;
                    TimeText.LineHeight = 16;
                    DateText.FontSize = 12;
                    DateText.LineHeight = 15;
                    DateText.Margin = new Thickness(0);
                    Width = double.NaN;
                    SizeToContent = SizeToContent.Width;
                }
                break;

            case TaskbarClockDensity.InlineCompactHorizontal:
                if (_currentDensity != density || SizeToContent != SizeToContent.Width)
                {
                    ContentStack.Orientation = Orientation.Horizontal;
                    InlineSeparator.Margin = new Thickness(5, 0, 5, 1.5);
                    InlineSeparator.Visibility = Visibility.Visible;
                    DateText.Visibility = Visibility.Visible;
                    PillBorder.MinWidth = 0;
                    PillBorder.CornerRadius = new CornerRadius(5);
                    PillBorder.Padding = new Thickness(6, 1, 6, 1);
                    TimeText.FontSize = 12.5;
                    TimeText.LineHeight = 15;
                    DateText.FontSize = 11.5;
                    DateText.LineHeight = 14;
                    DateText.Margin = new Thickness(0);
                    Width = double.NaN;
                    SizeToContent = SizeToContent.Width;
                }
                break;

            case TaskbarClockDensity.InlineTimeOnlyHorizontal:
                if (_currentDensity != density || SizeToContent != SizeToContent.Width)
                {
                    ContentStack.Orientation = Orientation.Horizontal;
                    InlineSeparator.Visibility = Visibility.Collapsed;
                    DateText.Visibility = Visibility.Collapsed;
                    PillBorder.MinWidth = 0;
                    PillBorder.CornerRadius = new CornerRadius(5);
                    PillBorder.Padding = new Thickness(6, 1, 6, 1);
                    TimeText.FontSize = 13;
                    TimeText.LineHeight = 16;
                    DateText.Margin = new Thickness(0);
                    Width = double.NaN;
                    SizeToContent = SizeToContent.Width;
                }
                break;

            case TaskbarClockDensity.MediumHorizontal:
                if (_currentDensity != density || SizeToContent != SizeToContent.Width)
                {
                    ContentStack.Orientation = Orientation.Vertical;
                    InlineSeparator.Visibility = Visibility.Collapsed;
                    DateText.Visibility = Visibility.Visible;
                    PillBorder.MinWidth = 82;
                    PillBorder.CornerRadius = new CornerRadius(5);
                    PillBorder.Padding = new Thickness(8, 1.5, 8, 1.5);
                    TimeText.FontSize = 13;
                    TimeText.LineHeight = 15;
                    DateText.FontSize = 11;
                    DateText.LineHeight = 13;
                    DateText.Margin = new Thickness(0, 0.5, 0, 0);
                    Width = double.NaN;
                    SizeToContent = SizeToContent.Width;
                }
                break;

            case TaskbarClockDensity.CompactHorizontal:
                if (_currentDensity != density || SizeToContent != SizeToContent.Width)
                {
                    ContentStack.Orientation = Orientation.Vertical;
                    InlineSeparator.Visibility = Visibility.Collapsed;
                    DateText.Visibility = Visibility.Visible;
                    PillBorder.MinWidth = 0;
                    PillBorder.CornerRadius = new CornerRadius(5);
                    PillBorder.Padding = new Thickness(4, 1, 4, 1);
                    TimeText.FontSize = 12;
                    TimeText.LineHeight = 14.5;
                    DateText.FontSize = 10.5;
                    DateText.LineHeight = 13;
                    DateText.Margin = new Thickness(0, 0.5, 0, 0);
                    Width = double.NaN;
                    SizeToContent = SizeToContent.Width;
                }
                break;

            default: // FullHorizontal (Standard Windows 11 48 DIP taskbar)
                if (_currentDensity != density || SizeToContent != SizeToContent.Width)
                {
                    ContentStack.Orientation = Orientation.Vertical;
                    InlineSeparator.Visibility = Visibility.Collapsed;
                    DateText.Visibility = Visibility.Visible;
                    PillBorder.MinWidth = 86;
                    PillBorder.CornerRadius = new CornerRadius(6);
                    PillBorder.Padding = new Thickness(8, 2, 8, 2);
                    TimeText.FontSize = 14;
                    TimeText.LineHeight = 17;
                    DateText.FontSize = 12;
                    DateText.LineHeight = 15;
                    DateText.Margin = new Thickness(0, 1, 0, 0);
                    Width = double.NaN;
                    SizeToContent = SizeToContent.Width;
                }
                break;
        }

        _currentDensity = density;
    }

    public void ApplyPositionIfChanged(int leftPx, int topPx, double leftDip, double topDip, double widthDip, double heightDip)
    {
        if (widthDip > 0 && Math.Abs(Width - widthDip) >= 0.5)
            Width = widthDip;
        if (Math.Abs(Height - heightDip) >= 0.5)
            Height = heightDip;

        // When HWND is active, snap exact Win32 physical pixels so live 100%/125%/150%/175%/200% DPI switches never drift!
        if (_hwnd != IntPtr.Zero && IsVisible && (leftPx != 0 || topPx != 0))
        {
            if (!NativeMethods.GetWindowRect(_hwnd, out var curRect) ||
                Math.Abs(curRect.Left - leftPx) >= 1 ||
                Math.Abs(curRect.Top - topPx) >= 1)
            {
                NativeMethods.SetWindowPos(
                    _hwnd,
                    IntPtr.Zero,
                    leftPx,
                    topPx,
                    0, 0,
                    NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOSENDCHANGING);
            }
            return;
        }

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
        if (!string.Equals(_lastTooltip, tooltip, StringComparison.Ordinal))
        {
            _lastTooltip = tooltip;
            ToolTip = tooltip;
        }
    }

    public void ApplyTaskbarAppearance(bool isLightTaskbar, string accentHex)
    {
        _isLightTaskbar = isLightTaskbar;
        Background = _isLightTaskbar ? HitTestLightIdleBrush : HitTestDarkIdleBrush;

        try
        {
            var accent = (Color)ColorConverter.ConvertFromString(accentHex);
            ActiveBar.Background = CreateFrozenBrush(accent);
        }
        catch { }

        if (_isLightTaskbar)
        {
            TimeText.Foreground = LightTimeBrush;
            DateText.Foreground = LightDateBrush;
            InlineSeparator.Background = LightDateBrush;
        }
        else
        {
            TimeText.Foreground = DarkTimeBrush;
            DateText.Foreground = DarkDateBrush;
            InlineSeparator.Background = DarkDateBrush;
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
                ? (_isFlyoutOpen ? LightOpenBgBrush : LightHoverBgBrush)
                : (_isFlyoutOpen ? DarkOpenBgBrush : DarkHoverBgBrush);
            PillBorder.BorderBrush = _isLightTaskbar ? LightHoverBorderBrush : DarkHoverBorderBrush;
        }
        else
        {
            PillBorder.Background = _isLightTaskbar ? HitTestLightIdleBrush : HitTestDarkIdleBrush;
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

    private void OnLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _leftButtonPressed = true;
        CaptureMouse();
    }

    private void OnLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        bool wasPressed = _leftButtonPressed;
        _leftButtonPressed = false;
        if (IsMouseCaptured)
            ReleaseMouseCapture();

        Point pt = e.GetPosition(this);
        bool inside = pt.X >= -4 && pt.Y >= -4 && pt.X <= ActualWidth + 4 && pt.Y <= ActualHeight + 4;
        if (wasPressed && inside)
        {
            Clicked?.Invoke();
        }
    }

    private void OnRightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        NativeMethods.GetCursorPos(out var pt);
        RightClicked?.Invoke(pt.X, pt.Y);
    }
}
