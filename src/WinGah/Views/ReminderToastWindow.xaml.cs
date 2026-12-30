using System.Media;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using WinGah.Interop;
using WinGah.Models;
using WinGah.Services;

namespace WinGah.Views;

public partial class ReminderToastWindow : Window
{
    private static readonly Geometry BellGeometry = CreateFrozenGeometry(
        "M10,3 A4.8,4.8 0 0 0 5.2,7.8 V11.5 L3.8,13.5 H16.2 L14.8,11.5 V7.8 A4.8,4.8 0 0 0 10,3 Z M8.5,16 A1.6,1.6 0 0 0 11.5,16");
    private static readonly Geometry CrescentGeometry = CreateFrozenGeometry(
        "M12.5,2.5 A7.5,7.5 0 1 0 18.2,14.6 A6.1,6.1 0 1 1 12.5,2.5 Z");

    private static readonly RadialGradientBrush ReminderGlowBrush = CreateFrozenRadialGlow(Color.FromArgb(42, 251, 191, 36));
    private static readonly SolidColorBrush ReminderIconBgBrush = CreateFrozenBrush(Color.FromArgb(36, 251, 191, 36));
    private static readonly SolidColorBrush ReminderIconBorderBrush = CreateFrozenBrush(Color.FromArgb(80, 251, 191, 36));
    private static readonly SolidColorBrush ReminderGoldBrush = CreateFrozenBrush(Color.FromRgb(251, 191, 36));
    private static readonly SolidColorBrush ReminderPillBgBrush = CreateFrozenBrush(Color.FromArgb(40, 251, 191, 36));

    private static Geometry CreateFrozenGeometry(string pathData)
    {
        Geometry g = Geometry.Parse(pathData);
        if (g.CanFreeze) g.Freeze();
        return g;
    }

    private static SolidColorBrush CreateFrozenBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static RadialGradientBrush CreateFrozenRadialGlow(Color innerColor)
    {
        var b = new RadialGradientBrush(innerColor, Colors.Transparent);
        b.Freeze();
        return b;
    }

    private DateNoteItem? _activeNote;
    private ShamsiDate _activeDate;
    private bool _isDismissing;

    public event Action<DateNoteItem, ShamsiDate>? CompletedRequested;
    public event Action<DateNoteItem>? SnoozeRequested;
    public event Action? Dismissed;

    public ReminderToastWindow()
    {
        InitializeComponent();
        GraphicsPerformanceService.ConfigureCardShadow(CardShadowBorder);
        SourceInitialized += (_, _) =>
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            int exStyle = NativeMethods.GetWindowLongW(hwnd, NativeMethods.GWL_EXSTYLE);
            NativeMethods.SetWindowLongW(
                hwnd,
                NativeMethods.GWL_EXSTYLE,
                exStyle | NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TOPMOST);
        };
    }

    private void OnToastClipSizeChanged(object sender, SizeChangedEventArgs e)
    {
        ToastClipGrid.Clip = GraphicsPerformanceService.CreateFrozenRoundedClip(e.NewSize.Width, e.NewSize.Height, 15);
    }

    public void ShowReminder(
        DateNoteItem note,
        ShamsiDate shamsiToday,
        PersianCalendarEngine calendar,
        bool playSound)
    {
        _isDismissing = false;
        BeginAnimation(OpacityProperty, null);
        ToastSlide.BeginAnimation(TranslateTransform.YProperty, null);

        _activeNote = note;
        _activeDate = shamsiToday;

        // Golden Reminder styling (pre-baked frozen brushes)
        ToastGlowEllipse.Fill = ReminderGlowBrush;
        ToastIconBorder.Background = ReminderIconBgBrush;
        ToastIconBorder.BorderBrush = ReminderIconBorderBrush;
        ToastIconPath.Data = BellGeometry;
        ToastIconPath.Fill = Brushes.Transparent;
        ToastIconPath.Stroke = ReminderGoldBrush;
        ToastIconPath.StrokeThickness = 1.75;
        ToastTimePillBorder.Background = ReminderPillBgBrush;
        ToastTimePillText.Foreground = ReminderGoldBrush;

        ReminderActionsGrid.Visibility = Visibility.Visible;
        AdhanDismissBtn.Visibility = Visibility.Collapsed;

        string timeStr = PersianCalendarEngine.ToPersianDigits($"{note.ReminderHour:00}:{note.ReminderMinute:00}");
        ToastTimePillText.Text = $"{timeStr} تهران";
        ToastDatePillText.Text = calendar.FormatShamsiShort(shamsiToday);
        ToastRepeatPill.Visibility = note.RepeatYearly ? Visibility.Visible : Visibility.Collapsed;

        ToastTitleText.Text = string.IsNullOrWhiteSpace(note.Title) ? "یادآور" : note.Title;

        if (!string.IsNullOrWhiteSpace(note.Body))
        {
            ToastBodyText.Text = note.Body;
            ToastBodyScroller.Visibility = Visibility.Visible;
            ToastBodyScroller.ScrollToTop();
        }
        else
        {
            ToastBodyScroller.Visibility = Visibility.Collapsed;
        }

        PresentAnimated(playSound);
    }

    public void ShowAdhan(
        DueAdhanAlert alert,
        ShamsiDate shamsiToday,
        PersianCalendarEngine calendar,
        bool playSound)
    {
        _isDismissing = false;
        BeginAnimation(OpacityProperty, null);
        ToastSlide.BeginAnimation(TranslateTransform.YProperty, null);

        _activeNote = null;
        _activeDate = shamsiToday;

        // Crisp Theme Accent styling for Adhan
        ToastGlowEllipse.Fill = CreateFrozenRadialGlow((Color)FindResource("GlowColor1"));
        ToastIconBorder.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "AccentSoftBrush");
        ToastIconBorder.SetResourceReference(System.Windows.Controls.Border.BorderBrushProperty, "AccentBrush");
        ToastIconPath.Data = CrescentGeometry;
        ToastIconPath.Stroke = null;
        ToastIconPath.StrokeThickness = 0;
        ToastIconPath.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "AccentBrush");
        ToastTimePillBorder.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "AccentSoftBrush");
        ToastTimePillText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "AccentBrush");

        ReminderActionsGrid.Visibility = Visibility.Collapsed;
        AdhanDismissBtn.Visibility = Visibility.Visible;

        ToastTitleText.Text = $"{alert.Label} به افق {alert.CityName}";
        ToastBodyText.Text = "وقت شرعی فرا رسید.";
        ToastBodyScroller.Visibility = Visibility.Visible;
        ToastBodyScroller.ScrollToTop();

        ToastTimePillText.Text = PrayerTimesService.FormatTimePersian(alert.Time);
        ToastDatePillText.Text = calendar.FormatShamsiShort(shamsiToday);
        ToastRepeatPill.Visibility = Visibility.Collapsed;

        PresentAnimated(playSound);
    }

    private void PresentAnimated(bool playSound)
    {
        bool animate = GraphicsPerformanceService.ShouldAnimateWindows;
        Opacity = animate ? 0 : 1;
        ToastSlide.Y = 0;
        Show();
        UpdateLayout();

        Rect work = SystemParameters.WorkArea;
        Left = Math.Max(8, work.Right - ActualWidth - 4);
        Top = Math.Max(8, work.Bottom - ActualHeight - 4);

        if (animate)
        {
            var slide = new DoubleAnimation(28, 0, TimeSpan.FromMilliseconds(260))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200));
            ToastSlide.BeginAnimation(TranslateTransform.YProperty, slide);
            BeginAnimation(OpacityProperty, fade);
        }

        if (playSound)
        {
            try { SystemSounds.Asterisk.Play(); } catch { }
        }
    }

    private void DismissSmooth()
    {
        if (_isDismissing) return;
        _isDismissing = true;

        if (!GraphicsPerformanceService.ShouldAnimateWindows)
        {
            _isDismissing = false;
            Hide();
            Dismissed?.Invoke();
            return;
        }

        var fade = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(150));
        fade.Completed += (_, _) =>
        {
            if (!_isDismissing) return;
            _isDismissing = false;
            Hide();
            Dismissed?.Invoke();
        };
        BeginAnimation(OpacityProperty, fade);
    }

    private void OnCompleteClicked(object sender, RoutedEventArgs e)
    {
        if (_isDismissing) return;
        if (_activeNote is not null)
            CompletedRequested?.Invoke(_activeNote, _activeDate);
        DismissSmooth();
    }

    private void OnSnoozeClicked(object sender, RoutedEventArgs e)
    {
        if (_isDismissing) return;
        if (_activeNote is not null)
            SnoozeRequested?.Invoke(_activeNote);
        DismissSmooth();
    }

    private void OnDismissClicked(object sender, RoutedEventArgs e)
    {
        DismissSmooth();
    }
}
