using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using WinGah.Interop;
using WinGah.Models;
using WinGah.Services;

namespace WinGah.Views;

public partial class CalendarFlyoutWindow : Window
{
    private readonly IranClockService _clock;
    private readonly PersianCalendarEngine _calendar;
    private readonly EventsRepository _events;
    private readonly NotesRepository _notes;
    private readonly SettingsService _settings;
    private readonly ThemeService _themes;
    private readonly GlobalHotkeyService _hotkey;
    private readonly UpdateService _updates;
    private readonly SearchService _search;
    private readonly QuietModeService _quietMode;
    private readonly PrayerTimesService _prayers;

    private IntPtr _hwnd;
    private bool _isClosingAnim;
    private bool _isSideOpen;
    private bool _isComposerOpen;
    private bool _isSearchOpen;
    private bool _isSidePrayerExpanded;
    private bool _isCityPickerOpen;
    private bool _isMonthPickerOpen;
    private bool _isRecordingHotkey;
    private bool _suppressInputEvents;
    private bool _isDndBarExpanded;

    private int _activeTab; // 0=Calendar, 1=Tools (Converter/Age/Diff), 3=Settings, 4=Notes
    private int _toolsSubTab; // 0=Converter, 1=Age, 2=Diff
    private int _settingsSubTab; // 0=Appearance, 1=Calendar & Prayer, 2=Alerts & Quiet, 3=System
    private int _notesFilterMode = 1; // 0=Today, 1=Upcoming, 2=All
    private SearchScope _searchScope = SearchScope.All;
    private DateNoteItem? _editingNote;
    private int _viewYear;
    private int _viewMonth;
    private int _pickerYear;
    private DateOnly _selectedDate;
    private DateOnly _renderedToday;

    private int _convSourceCal; // 0=Shamsi, 1=Greg, 2=Hijri
    private DateConversionResult? _lastConvResult;
    private bool _ageDiffIsAgeMode = true;
    private bool _calcInputIsShamsi = true;

    private const double BaseFlyoutWidth = 724.0;
    private const double BaseFlyoutHeight = 618.0;

    private readonly DispatcherTimer _toastTimer;
    private readonly DispatcherTimer _searchDebounceTimer;
    private DateTime _lastClosedUtc = DateTime.MinValue;
    private UpdateReleaseInfo? _pendingUpdate;
    private TaskbarEdge _activeDockEdge = TaskbarEdge.Bottom;

    public event Action? SettingsChanged;
    public event Action? ExitRequested;
    public event Action<bool>? FlyoutVisibilityChanged;
    public event Func<UpdateReleaseInfo, IProgress<double>, Task<UpdateApplyResult>>? UpdateInstallRequested;

    public IntPtr Handle => _hwnd;
    public bool IsOpenVisible => IsVisible && !_isClosingAnim;
    public bool WasJustClosed => (DateTime.UtcNow - _lastClosedUtc).TotalMilliseconds < 240;

    // Day / Night & UI vector path data (frozen for zero Freezable change-tracking overhead)
    private static readonly Geometry SunGeometry = CreateFrozenGeometry(
        "M10,6.2 A3.8,3.8 0 1 1 9.99,6.2 Z M10,1.5 V3.6 M10,16.4 V18.5 M1.5,10 H3.6 M16.4,10 H18.5 M4,4 L5.5,5.5 M14.5,14.5 L16,16 M16,4 L14.5,5.5 M5.5,14.5 L4,16");
    private static readonly Geometry MoonGeometry = CreateFrozenGeometry(
        "M12.5,2.5 A7.5,7.5 0 1 0 18.2,14.6 A6.1,6.1 0 1 1 12.5,2.5 Z");
    private static readonly Geometry ChevronDownGeometry = CreateFrozenGeometry("M1,1 L4,4 L7,1");
    private static readonly Geometry ChevronUpGeometry = CreateFrozenGeometry("M1,4 L4,1 L7,4");
    private static readonly Geometry DeleteCrossGeometry = CreateFrozenGeometry("M1,1 L8,8 M8,1 L1,8");

    // Frozen reminder / amber brushes (avoid per-card unfrozen SolidColorBrush allocations)
    private static readonly SolidColorBrush AmberTodayDotBrush = CreateFrozenBrush(Color.FromRgb(254, 240, 138));
    private static readonly SolidColorBrush AmberSolidBrush = CreateFrozenBrush(Color.FromRgb(251, 191, 36));
    private static readonly SolidColorBrush AmberDarkTextBrush = CreateFrozenBrush(Color.FromRgb(24, 18, 8));
    private static readonly SolidColorBrush AmberSearchCardBgBrush = CreateFrozenBrush(Color.FromArgb(20, 251, 191, 36));
    private static readonly SolidColorBrush AmberSearchCardBorderBrush = CreateFrozenBrush(Color.FromArgb(52, 251, 191, 36));
    private static readonly SolidColorBrush AmberReminderCardBgBrush = CreateFrozenBrush(Color.FromArgb(22, 251, 191, 36));
    private static readonly SolidColorBrush AmberReminderCardBorderBrush = CreateFrozenBrush(Color.FromArgb(56, 251, 191, 36));
    private static readonly SolidColorBrush AmberPillBgBrush = CreateFrozenBrush(Color.FromArgb(40, 251, 191, 36));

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

    public CalendarFlyoutWindow(
        IranClockService clock,
        PersianCalendarEngine calendar,
        EventsRepository events,
        NotesRepository notes,
        SettingsService settings,
        ThemeService themes,
        GlobalHotkeyService hotkey,
        UpdateService updates,
        SearchService search,
        QuietModeService quietMode,
        PrayerTimesService prayers)
    {
        _clock = clock;
        _calendar = calendar;
        _events = events;
        _notes = notes;
        _settings = settings;
        _themes = themes;
        _hotkey = hotkey;
        _updates = updates;
        _search = search;
        _quietMode = quietMode;
        _prayers = prayers;
        PersianCalendarEngine.UsePersianDigits = _settings.Current.UsePersianDigits;

        InitializeComponent();
        GraphicsPerformanceService.ConfigureCardShadow(MainCardShadowBorder);
        GraphicsPerformanceService.ConfigureCardShadow(SideCardShadowBorder);

        _notes.NotesChanged += () => Dispatcher.BeginInvoke(RefreshNotesIndicators);

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1600) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            AnimateOpacity(ToastBanner, 0, 220);
        };

        _searchDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(110) };
        _searchDebounceTimer.Tick += (_, _) =>
        {
            _searchDebounceTimer.Stop();
            RunSearch();
        };

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            int exStyle = NativeMethods.GetWindowLongW(_hwnd, NativeMethods.GWL_EXSTYLE);
            NativeMethods.SetWindowLongW(_hwnd, NativeMethods.GWL_EXSTYLE, exStyle | NativeMethods.WS_EX_TOOLWINDOW);
        };

        DateOnly today = _clock.GetIranToday();
        ShamsiDate todayShamsi = _calendar.ToShamsi(today);
        _renderedToday = today;
        _selectedDate = today;
        _viewYear = todayShamsi.Year;
        _viewMonth = todayShamsi.Month;
        _pickerYear = todayShamsi.Year;

        InitializeDefaultToolInputs(today);
        BuildSearchSuggestionChips();
        SwitchTab(0);
        SyncSettingsControls();
        RefreshLiveClock();
        RenderMonthGrid();
        UpdateNotesNavBadge();
    }

    // ==================== SHOW / HIDE ANIMATIONS ====================

    public static double ComputeFlyoutFitScale(double availableWidthDip, double availableHeightDip)
    {
        if (availableWidthDip <= 0 || availableHeightDip <= 0)
            return 1.0;

        double scaleW = availableWidthDip / BaseFlyoutWidth;
        double scaleH = availableHeightDip / BaseFlyoutHeight;
        double fit = Math.Min(1.0, Math.Min(scaleW, scaleH));
        return Math.Clamp(fit, 0.65, 1.0);
    }

    public void OpenFlyout(double taskbarTopDip, double monitorRightDip, int initialTab = 0)
    {
        Rect work = SystemParameters.WorkArea;
        var placement = new TaskbarPlacement(
            ShouldBeVisible: true,
            Edge: TaskbarEdge.Bottom,
            Density: TaskbarClockDensity.FullHorizontal,
            TaskbarHwnd: IntPtr.Zero,
            TrayNotifyHwnd: IntPtr.Zero,
            LeftPx: 0,
            TopPx: 0,
            LeftDip: 0,
            TopDip: 0,
            WidthDip: 0,
            HeightDip: 0,
            TaskbarLeftDip: work.Left,
            TaskbarTopDip: taskbarTopDip > 200 ? taskbarTopDip : work.Bottom,
            TaskbarRightDip: monitorRightDip > 200 ? monitorRightDip : work.Right,
            TaskbarBottomDip: SystemParameters.PrimaryScreenHeight,
            MonitorLeftDip: work.Left,
            MonitorTopDip: work.Top,
            MonitorRightDip: monitorRightDip > 200 ? monitorRightDip : work.Right,
            MonitorBottomDip: SystemParameters.PrimaryScreenHeight,
            DpiScale: 1.0);
        OpenFlyout(placement, initialTab);
    }

    public void OpenFlyout(TaskbarPlacement placement, int initialTab = 0)
    {
        _isClosingAnim = false;
        _isRecordingHotkey = false;
        UpdateRecordingVisual();

        DateOnly today = _clock.GetIranToday();
        if (today != _renderedToday)
        {
            _renderedToday = today;
            ShamsiDate ts = _calendar.ToShamsi(today);
            _viewYear = ts.Year;
            _viewMonth = ts.Month;
            _selectedDate = today;
            RenderMonthGrid();
        }

        ApplyFlyoutDockLayout(placement.Edge);
        ApplySeasonalEffectConfig();
        RefreshLiveClock();
        SyncSettingsControls();
        UpdateNotesNavBadge();
        SwitchTab(initialTab);

        Rect work = SystemParameters.WorkArea;
        bool hasMonBounds = placement.MonitorRightDip > placement.MonitorLeftDip + 200 &&
                            placement.MonitorBottomDip > placement.MonitorTopDip + 200;
        double monLeft = hasMonBounds ? placement.MonitorLeftDip : work.Left;
        double monTop = hasMonBounds ? placement.MonitorTopDip : work.Top;
        double monRight = hasMonBounds ? placement.MonitorRightDip : work.Right;
        double monBottom = hasMonBounds ? placement.MonitorBottomDip : work.Bottom;

        // Responsive scaling for high DPI (150%/175%/200%) or low resolutions (1366x768, 1280x720) so cards NEVER clip!
        double monW = monRight - monLeft;
        double monH = monBottom - monTop;
        double tbW = Math.Max(0, placement.TaskbarRightDip - placement.TaskbarLeftDip);
        double tbH = Math.Max(0, placement.TaskbarBottomDip - placement.TaskbarTopDip);
        double availW = placement.Edge is TaskbarEdge.Left or TaskbarEdge.Right ? Math.Max(320, monW - tbW - 4) : Math.Max(320, monW - 4);
        double availH = placement.Edge is TaskbarEdge.Top or TaskbarEdge.Bottom ? Math.Max(320, monH - tbH - 4) : Math.Max(320, monH - 4);

        double fitScale = ComputeFlyoutFitScale(availW, availH);
        ApplyResponsiveScale(fitScale);

        double edgeSlack = Math.Round(4.0 * fitScale);
        double targetLeft;
        double targetTop;
        switch (placement.Edge)
        {
            case TaskbarEdge.Top:
                targetLeft = monRight - Width + 2;
                targetTop = (placement.TaskbarBottomDip > monTop ? placement.TaskbarBottomDip : work.Top) - edgeSlack;
                break;

            case TaskbarEdge.Right:
                targetLeft = (placement.TaskbarLeftDip > monLeft + 200 ? placement.TaskbarLeftDip : work.Right) - Width + edgeSlack;
                targetTop = monBottom - Height + edgeSlack;
                break;

            case TaskbarEdge.Left:
                targetLeft = (placement.TaskbarRightDip > monLeft ? placement.TaskbarRightDip : work.Left) - edgeSlack;
                targetTop = monBottom - Height + edgeSlack;
                break;

            default: // Bottom
                targetLeft = monRight - Width + 2;
                targetTop = (placement.TaskbarTopDip > monTop + 200 ? placement.TaskbarTopDip : work.Bottom) - Height + edgeSlack;
                break;
        }

        double maxLeft = Math.Max(monLeft - edgeSlack, monRight - Width + edgeSlack);
        double maxTop = Math.Max(monTop - edgeSlack, monBottom - Height + edgeSlack);
        Left = Math.Clamp(targetLeft, monLeft - edgeSlack, maxLeft);
        Top = Math.Clamp(targetTop, monTop - edgeSlack, maxTop);

        // Clear any prior axis animations cleanly before gliding in from the docked taskbar edge
        FlyoutSlideTransform.BeginAnimation(TranslateTransform.XProperty, null);
        FlyoutSlideTransform.BeginAnimation(TranslateTransform.YProperty, null);
        FlyoutSlideTransform.X = 0;
        FlyoutSlideTransform.Y = 0;

        if (!GraphicsPerformanceService.ShouldAnimateWindows)
        {
            BeginAnimation(OpacityProperty, null);
            Opacity = 1;
            Show();
            if (_hwnd != IntPtr.Zero)
                NativeMethods.SetForegroundWindow(_hwnd);
            Activate();
            SeasonalEffects.Start();
            FlyoutVisibilityChanged?.Invoke(true);
            return;
        }

        Opacity = 0;
        Show();

        if (_hwnd != IntPtr.Zero)
            NativeMethods.SetForegroundWindow(_hwnd);
        Activate();

        var easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };
        switch (placement.Edge)
        {
            case TaskbarEdge.Top:
                FlyoutSlideTransform.Y = -30;
                FlyoutSlideTransform.BeginAnimation(TranslateTransform.YProperty,
                    new DoubleAnimation(-30, 0, TimeSpan.FromMilliseconds(230)) { EasingFunction = easeOut });
                break;

            case TaskbarEdge.Right:
                // In RTL, negative X starts toward the right edge and glides leftward into view
                FlyoutSlideTransform.X = -28;
                FlyoutSlideTransform.BeginAnimation(TranslateTransform.XProperty,
                    new DoubleAnimation(-28, 0, TimeSpan.FromMilliseconds(230)) { EasingFunction = easeOut });
                break;

            case TaskbarEdge.Left:
                // In RTL, positive X starts toward the left edge and glides rightward into view
                FlyoutSlideTransform.X = 28;
                FlyoutSlideTransform.BeginAnimation(TranslateTransform.XProperty,
                    new DoubleAnimation(28, 0, TimeSpan.FromMilliseconds(230)) { EasingFunction = easeOut });
                break;

            default:
                FlyoutSlideTransform.Y = 36;
                FlyoutSlideTransform.BeginAnimation(TranslateTransform.YProperty,
                    new DoubleAnimation(36, 0, TimeSpan.FromMilliseconds(240)) { EasingFunction = easeOut });
                break;
        }

        var fadeAnim = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(185))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        };
        BeginAnimation(OpacityProperty, fadeAnim);

        SeasonalEffects.Start();
        FlyoutVisibilityChanged?.Invoke(true);
    }

    public void ApplyResponsiveScale(double fitScale)
    {
        double clamped = Math.Clamp(fitScale, 0.65, 1.0);
        if (clamped < 0.995)
        {
            RootHost.LayoutTransform = new ScaleTransform(clamped, clamped);
            Width = Math.Ceiling(BaseFlyoutWidth * clamped);
            Height = Math.Ceiling(BaseFlyoutHeight * clamped);
        }
        else
        {
            RootHost.LayoutTransform = Transform.Identity;
            Width = BaseFlyoutWidth;
            Height = BaseFlyoutHeight;
        }
    }

    public void ApplyFlyoutDockLayout(TaskbarEdge edge)
    {
        _activeDockEdge = edge;

        bool dockLeft = edge == TaskbarEdge.Left;
        bool dockTop = edge == TaskbarEdge.Top;

        if (dockLeft)
        {
            // In RTL, Column 2 is visually Left (next to Left taskbar) and Column 0 is visually Right (expands inward)
            RightSlotCol.Width = new GridLength(300);
            LeftSlotCol.Width = new GridLength(386);
            Grid.SetColumn(MainCardBorder, 2);
            Grid.SetColumn(SideCardBorder, 0);
        }
        else
        {
            RightSlotCol.Width = new GridLength(386);
            LeftSlotCol.Width = new GridLength(300);
            Grid.SetColumn(MainCardBorder, 0);
            Grid.SetColumn(SideCardBorder, 2);
        }

        VerticalAlignment vAlign = dockTop ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        MainCardBorder.VerticalAlignment = vAlign;
        SideCardBorder.VerticalAlignment = vAlign;
    }

    public void CloseFlyout()
    {
        if (!IsVisible || _isClosingAnim) return;
        _isClosingAnim = true;
        _isRecordingHotkey = false;
        _searchDebounceTimer.Stop();
        UpdateRecordingVisual();
        _lastClosedUtc = DateTime.UtcNow;

        SeasonalEffects.Stop();

        if (!GraphicsPerformanceService.ShouldAnimateWindows)
        {
            Hide();
            _isClosingAnim = false;
            FlyoutVisibilityChanged?.Invoke(false);
            return;
        }

        var easeIn = new CubicEase { EasingMode = EasingMode.EaseIn };
        switch (_activeDockEdge)
        {
            case TaskbarEdge.Top:
                FlyoutSlideTransform.BeginAnimation(TranslateTransform.YProperty,
                    new DoubleAnimation(0, -18, TimeSpan.FromMilliseconds(140)) { EasingFunction = easeIn });
                break;
            case TaskbarEdge.Right:
                FlyoutSlideTransform.BeginAnimation(TranslateTransform.XProperty,
                    new DoubleAnimation(0, -20, TimeSpan.FromMilliseconds(140)) { EasingFunction = easeIn });
                break;
            case TaskbarEdge.Left:
                FlyoutSlideTransform.BeginAnimation(TranslateTransform.XProperty,
                    new DoubleAnimation(0, 20, TimeSpan.FromMilliseconds(140)) { EasingFunction = easeIn });
                break;
            default:
                FlyoutSlideTransform.BeginAnimation(TranslateTransform.YProperty,
                    new DoubleAnimation(0, 22, TimeSpan.FromMilliseconds(140)) { EasingFunction = easeIn });
                break;
        }

        var fadeAnim = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(140))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
        };
        fadeAnim.Completed += (_, _) =>
        {
            if (_isClosingAnim)
            {
                Hide();
                _isClosingAnim = false;
                FlyoutVisibilityChanged?.Invoke(false);
            }
        };

        BeginAnimation(OpacityProperty, fadeAnim);
    }

    public void ApplySeasonalEffectConfig()
    {
        ThemePalette p = _themes.ActivePalette;
        ActiveThemeBadgeText.Text = p.DisplayName;
        SeasonalEffects.Configure(p.ActiveSeason, p.IsDark, _settings.Current.EnableSeasonalEffects);
        if (IsOpenVisible)
            SeasonalEffects.Start();
        else
            SeasonalEffects.Stop();
    }

    private void OnMainClipGridSizeChanged(object sender, SizeChangedEventArgs e)
    {
        MainClipGrid.Clip = GraphicsPerformanceService.CreateFrozenRoundedClip(e.NewSize.Width, e.NewSize.Height, 15);
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        CloseFlyout();
    }

    // ==================== LIVE CLOCK & HEADER ====================

    public void RefreshLiveClock()
    {
        DateTime iranNow = _clock.GetIranNow();
        DateOnly iranToday = DateOnly.FromDateTime(iranNow);

        HeroClockHmText.Text = PersianCalendarEngine.FormatClockTime(iranNow.Hour, iranNow.Minute, includePeriod: false);
        HeroClockSecText.Text = PersianCalendarEngine.ToPersianDigits($"{iranNow.Second:00}");
        if (_settings.Current.Use24HourClock)
        {
            HeroClockPeriodText.Visibility = Visibility.Collapsed;
        }
        else
        {
            HeroClockPeriodText.Text = PersianCalendarEngine.GetClockPeriodLabel(iranNow.Hour);
            HeroClockPeriodText.Visibility = Visibility.Visible;
        }

        bool isDay = _clock.IsDaytime(iranNow);
        DayNightIcon.Data = isDay ? SunGeometry : MoonGeometry;
        if (isDay)
        {
            DayNightIcon.SetResourceReference(Shape.StrokeProperty, "AccentBrush");
            DayNightIcon.StrokeThickness = 1.7;
            DayNightIcon.Fill = Brushes.Transparent;
        }
        else
        {
            DayNightIcon.Stroke = null;
            DayNightIcon.StrokeThickness = 0;
            DayNightIcon.SetResourceReference(Shape.FillProperty, "AccentBrush");
        }

        IranPhaseText.Text = _clock.GetPhaseLabel(iranNow);
        string? diffLabel = _clock.GetLocalOffsetDiffLabel();
        LocalOffsetDiffText.Text = diffLabel ?? "هم‌زمان با ساعت سیستم";
        LocalOffsetDiffText.Visibility = Visibility.Visible;

        ShamsiDate shamsiToday = _calendar.ToShamsi(iranToday);
        HijriDate hijriToday = _calendar.ToHijri(iranToday, _settings.Current.HijriDayOffset);

        HeroTodayShamsiText.Text = _calendar.FormatShamsiLong(iranToday, shamsiToday);
        HeroTodayHijriText.Text = _calendar.FormatHijriLong(hijriToday);
        HeroTodayGregText.Text = _calendar.FormatGregorianLong(iranToday);

        RefreshMainPrayerStrip(hijriToday);

        if (iranToday != _renderedToday)
        {
            _renderedToday = iranToday;
            RenderMonthGrid();
            if (_isSideOpen) PopulateSideCard(_selectedDate);
        }
    }

    // ==================== NAVIGATION ====================

    private void SwitchTab(int tab)
    {
        _activeTab = tab;
        _isRecordingHotkey = false;
        UpdateRecordingVisual();

        CalendarViewPanel.Visibility = tab == 0 ? Visibility.Visible : Visibility.Collapsed;
        bool isToolsTab = tab is 1 or 2;
        ToolsViewPanel.Visibility = isToolsTab ? Visibility.Visible : Visibility.Collapsed;
        SettingsViewPanel.Visibility = tab == 3 ? Visibility.Visible : Visibility.Collapsed;
        NotesViewPanel.Visibility = tab == 4 ? Visibility.Visible : Visibility.Collapsed;

        NavCalendarBtn.Tag = tab == 0 ? "Active" : null;
        NavToolsBtn.Tag = isToolsTab ? "Active" : null;
        NavSettingsBtn.Tag = tab == 3 ? "Active" : null;
        NavNotesBtn.Tag = tab == 4 ? "Active" : null;

        if (tab != 0 && _isSideOpen && !(tab == 4 && _isComposerOpen))
            HideSideCard();

        if (tab == 1) SwitchToolsSubTab(_toolsSubTab);
        if (tab == 2) SwitchToolsSubTab(1);
        if (tab == 3)
        {
            SyncSettingsControls();
            SwitchSettingsSubTab(_settingsSubTab);
        }
        if (tab == 4)
        {
            RefreshDndVisuals();
            RenderAllNotesTab();
        }
    }

    private void SwitchToolsSubTab(int subTab)
    {
        _toolsSubTab = Math.Clamp(subTab, 0, 2);
        ToolSubConverterBtn.Tag = _toolsSubTab == 0 ? "Active" : null;
        ToolSubAgeBtn.Tag = _toolsSubTab == 1 ? "Active" : null;
        ToolSubDiffBtn.Tag = _toolsSubTab == 2 ? "Active" : null;

        ConverterSubPanel.Visibility = _toolsSubTab == 0 ? Visibility.Visible : Visibility.Collapsed;
        AgeDiffSubPanel.Visibility = _toolsSubTab != 0 ? Visibility.Visible : Visibility.Collapsed;
        ToolsBodyScroller.ScrollToTop();

        if (_toolsSubTab == 0)
        {
            RecalculateConverter();
        }
        else
        {
            _ageDiffIsAgeMode = _toolsSubTab == 1;
            UpdateAgeDiffModeButtons();
            if (_ageDiffIsAgeMode) RecalculateAge();
            else RecalculateDateDiff();
        }
    }

    private void SwitchSettingsSubTab(int subTab)
    {
        _settingsSubTab = Math.Clamp(subTab, 0, 3);
        SettingsSubAppearanceBtn.Tag = _settingsSubTab == 0 ? "Active" : null;
        SettingsSubCalendarBtn.Tag = _settingsSubTab == 1 ? "Active" : null;
        SettingsSubAlertsBtn.Tag = _settingsSubTab == 2 ? "Active" : null;
        SettingsSubSystemBtn.Tag = _settingsSubTab == 3 ? "Active" : null;

        SettingsAppearancePanel.Visibility = _settingsSubTab == 0 ? Visibility.Visible : Visibility.Collapsed;
        SettingsCalendarPanel.Visibility = _settingsSubTab == 1 ? Visibility.Visible : Visibility.Collapsed;
        SettingsAlertsPanel.Visibility = _settingsSubTab == 2 ? Visibility.Visible : Visibility.Collapsed;
        SettingsSystemPanel.Visibility = _settingsSubTab == 3 ? Visibility.Visible : Visibility.Collapsed;
        SettingsBodyScroller.ScrollToTop();
    }

    private void OnNavCalendar(object sender, RoutedEventArgs e) => SwitchTab(0);
    private void OnNavNotes(object sender, RoutedEventArgs e) => SwitchTab(4);
    private void OnNavTools(object sender, RoutedEventArgs e) => SwitchTab(1);
    private void OnNavThemeSettings(object sender, RoutedEventArgs e)
    {
        _settingsSubTab = 0;
        SwitchTab(3);
    }

    private void OnNavSettings(object sender, RoutedEventArgs e)
    {
        if (_pendingUpdate is not null || _updates.AvailableUpdate is not null)
            _settingsSubTab = 3;
        SwitchTab(3);
    }

    private void OnToolSubConverter(object sender, RoutedEventArgs e) => SwitchToolsSubTab(0);
    private void OnToolSubAge(object sender, RoutedEventArgs e) => SwitchToolsSubTab(1);
    private void OnToolSubDiff(object sender, RoutedEventArgs e) => SwitchToolsSubTab(2);

    private void OnSettingsSubAppearance(object sender, RoutedEventArgs e) => SwitchSettingsSubTab(0);
    private void OnSettingsSubCalendar(object sender, RoutedEventArgs e) => SwitchSettingsSubTab(1);
    private void OnSettingsSubAlerts(object sender, RoutedEventArgs e) => SwitchSettingsSubTab(2);
    private void OnSettingsSubSystem(object sender, RoutedEventArgs e) => SwitchSettingsSubTab(3);

    // ==================== MONTHLY CALENDAR GRID ====================

    public void RenderMonthGrid()
    {
        CurrentMonthYearText.Text = $"{PersianCalendarEngine.PersianMonths[_viewMonth]} {PersianCalendarEngine.ToPersianDigits(_viewYear)}";

        DateOnly today = _clock.GetIranToday();
        ShamsiDate todayShamsi = _calendar.ToShamsi(today);
        bool isCurrentMonthView = _viewYear == todayShamsi.Year && _viewMonth == todayShamsi.Month;
        GoTodayBtn.Visibility = (!isCurrentMonthView || _selectedDate != today) ? Visibility.Visible : Visibility.Collapsed;

        DateOnly firstOfMonth = _calendar.FromShamsi(_viewYear, _viewMonth, 1);
        int startCol = PersianCalendarEngine.GetPersianWeekdayIndex(firstOfMonth.DayOfWeek);
        DateOnly gridStart = firstOfMonth.AddDays(-startCol);

        CalendarDaysGrid.Children.Clear();

        for (int i = 0; i < 42; i++)
        {
            DateOnly cellDate = gridStart.AddDays(i);
            ShamsiDate shamsi = _calendar.ToShamsi(cellDate);
            HijriDate hijri = _calendar.ToHijri(cellDate, _settings.Current.HijriDayOffset);
            var dayEvents = _events.GetEventsForDate(
                cellDate,
                _settings.Current.HijriDayOffset,
                _settings.Current.ShowAncientEvents,
                _settings.Current.ShowInternationalEvents);

            bool isCurrentMonth = shamsi.Year == _viewYear && shamsi.Month == _viewMonth;
            bool isToday = cellDate == today;
            bool isSelected = cellDate == _selectedDate && _isSideOpen && !_isSearchOpen;
            bool isFriday = cellDate.DayOfWeek == DayOfWeek.Friday;
            bool isOfficialHoliday = dayEvents.Any(ev => ev.IsHoliday);
            bool isHoliday = isFriday || isOfficialHoliday;

            var cell = new CalendarDayCell
            {
                GregorianDate = cellDate,
                Shamsi = shamsi,
                Hijri = hijri,
                IsCurrentMonth = isCurrentMonth,
                IsToday = isToday,
                IsFriday = isFriday,
                IsOfficialHoliday = isOfficialHoliday,
                IsSelected = isSelected,
                Events = dayEvents,
                PersianDayText = PersianCalendarEngine.ToPersianDigits(shamsi.Day)
            };

            CalendarDaysGrid.Children.Add(BuildDayCellElement(cell));
        }
    }

    private UIElement BuildDayCellElement(CalendarDayCell cell)
    {
        var border = new Border
        {
            CornerRadius = new CornerRadius(11),
            Width = 41,
            Height = 37,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = Cursors.Hand,
            BorderThickness = new Thickness(1.35),
            Tag = cell
        };

        // Visual priority: Today > Selected > Official Holiday tint > Default
        if (cell.IsToday)
        {
            border.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
            border.SetResourceReference(Border.BorderBrushProperty, cell.IsSelected ? "TextPrimaryBrush" : "AccentBrush");
        }
        else if (cell.IsSelected)
        {
            border.SetResourceReference(Border.BackgroundProperty, "AccentSoftBrush");
            border.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
        }
        else if (cell.IsOfficialHoliday && cell.IsCurrentMonth)
        {
            border.SetResourceReference(Border.BackgroundProperty, "HolidaySoftBrush");
            border.BorderBrush = Brushes.Transparent;
        }
        else
        {
            border.Background = Brushes.Transparent;
            border.BorderBrush = Brushes.Transparent;
        }

        if (!cell.IsCurrentMonth)
            border.Opacity = 0.46;

        var stack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };

        var numText = new TextBlock
        {
            Text = cell.PersianDayText,
            FontSize = 15,
            FontWeight = cell.IsToday || cell.IsSelected ? FontWeights.Bold : FontWeights.SemiBold,
            LineHeight = 18.5,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            HorizontalAlignment = HorizontalAlignment.Center
        };

        if (cell.IsToday)
            numText.SetResourceReference(TextBlock.ForegroundProperty, "AccentOnFillBrush");
        else if (cell.IsHoliday)
            numText.SetResourceReference(TextBlock.ForegroundProperty, "HolidayTextBrush");
        else
            numText.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");

        stack.Children.Add(numText);

        // Subtle indicator dots (event dot + distinct warm-gold personal note/reminder dot)
        bool hasNotes = _notes.HasAnyOnDate(cell.Shamsi);
        if (cell.HasEvents || hasNotes)
        {
            var dotsRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 2, 0, 0)
            };

            if (cell.HasEvents)
            {
                var dot = new Ellipse
                {
                    Width = 3.5,
                    Height = 3.5,
                    Margin = hasNotes ? new Thickness(1, 0, 1, 0) : new Thickness(0)
                };
                if (cell.IsToday)
                    dot.SetResourceReference(Shape.FillProperty, "AccentOnFillBrush");
                else if (cell.IsOfficialHoliday)
                    dot.SetResourceReference(Shape.FillProperty, "HolidayTextBrush");
                else
                    dot.SetResourceReference(Shape.FillProperty, "AccentBrush");
                dotsRow.Children.Add(dot);
            }

            if (hasNotes)
            {
                var noteDot = new Ellipse
                {
                    Width = 4.2,
                    Height = 4.2,
                    Margin = cell.HasEvents ? new Thickness(1, 0, 1, 0) : new Thickness(0),
                    Fill = cell.IsToday ? AmberTodayDotBrush : AmberSolidBrush
                };
                dotsRow.Children.Add(noteDot);
            }

            stack.Children.Add(dotsRow);
        }

        border.Child = stack;

        // Tooltip preview on hover (personal notes/reminders first, then occasions)
        var tipLines = new List<string>(2);
        if (hasNotes)
        {
            var dayNotes = _notes.GetForDate(cell.Shamsi);
            if (dayNotes.Count > 0)
            {
                var n0 = dayNotes[0];
                string prefix = n0.HasReminder
                    ? $"یادآور {PersianCalendarEngine.FormatClockTime(n0.ReminderHour, n0.ReminderMinute)}: "
                    : "یادداشت: ";
                string extra = dayNotes.Count > 1 ? $" (+{PersianCalendarEngine.ToPersianDigits(dayNotes.Count - 1)})" : "";
                tipLines.Add(prefix + n0.Title + extra);
            }
        }
        if (cell.Events.Count > 0)
        {
            tipLines.Add(cell.Events[0].Title + (cell.Events.Count > 1 ? $" (+{PersianCalendarEngine.ToPersianDigits(cell.Events.Count - 1)})" : ""));
        }
        if (tipLines.Count > 0)
            border.ToolTip = string.Join("\n", tipLines);

        border.MouseEnter += (_, _) =>
        {
            if (!cell.IsToday && !cell.IsSelected)
                border.SetResourceReference(Border.BackgroundProperty, "SurfaceHoverBrush");
        };
        border.MouseLeave += (_, _) =>
        {
            if (!cell.IsToday && !cell.IsSelected)
            {
                if (cell.IsOfficialHoliday && cell.IsCurrentMonth)
                    border.SetResourceReference(Border.BackgroundProperty, "HolidaySoftBrush");
                else
                    border.Background = Brushes.Transparent;
            }
        };
        border.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            OnDayCellClicked(cell);
        };

        return border;
    }

    private void OnDayCellClicked(CalendarDayCell cell)
    {
        if (_isSideOpen && !_isSearchOpen && _selectedDate == cell.GregorianDate)
        {
            HideSideCard();
            RenderMonthGrid();
            return;
        }

        _selectedDate = cell.GregorianDate;

        // If user clicked an adjacent-month day, jump smoothly to that month
        if (!cell.IsCurrentMonth)
        {
            _viewYear = cell.Shamsi.Year;
            _viewMonth = cell.Shamsi.Month;
        }

        ShowSideCard(cell.GregorianDate);
        RenderMonthGrid();
    }

    private void OnPrevMonthClicked(object sender, RoutedEventArgs e) => ShiftMonth(-1);
    private void OnNextMonthClicked(object sender, RoutedEventArgs e) => ShiftMonth(1);

    private void ShiftMonth(int delta)
    {
        _viewMonth += delta;
        if (_viewMonth < 1)
        {
            _viewMonth = 12;
            _viewYear--;
        }
        else if (_viewMonth > 12)
        {
            _viewMonth = 1;
            _viewYear++;
        }
        RenderMonthGrid();
    }

    private void OnGoTodayClicked(object sender, RoutedEventArgs e)
    {
        DateOnly today = _clock.GetIranToday();
        ShamsiDate s = _calendar.ToShamsi(today);
        _viewYear = s.Year;
        _viewMonth = s.Month;
        _selectedDate = today;
        if (_isMonthPickerOpen) ToggleMonthPicker(false);
        RenderMonthGrid();
        if (_isSideOpen) PopulateSideCard(today);
    }

    private void OnCalendarMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_isMonthPickerOpen) return;
        ShiftMonth(e.Delta > 0 ? -1 : 1);
        e.Handled = true;
    }

    // ==================== QUICK MONTH / YEAR PICKER ====================

    private void OnToggleMonthYearPicker(object sender, RoutedEventArgs e)
    {
        ToggleMonthPicker(!_isMonthPickerOpen);
    }

    private void ToggleMonthPicker(bool open)
    {
        _isMonthPickerOpen = open;
        QuickPickerOverlay.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        MonthGridContainer.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
        if (open)
        {
            _pickerYear = _viewYear;
            RenderQuickPicker();
        }
    }

    private void RenderQuickPicker()
    {
        PickerYearText.Text = PersianCalendarEngine.ToPersianDigits(_pickerYear);
        PickerMonthsGrid.Children.Clear();
        for (int m = 1; m <= 12; m++)
        {
            int monthNum = m;
            var btn = new Button
            {
                Style = (Style)FindResource("SoftPillButton"),
                Content = PersianCalendarEngine.PersianMonths[m],
                Margin = new Thickness(4),
                FontSize = 14,
                Tag = (_pickerYear == _viewYear && m == _viewMonth) ? "Active" : null
            };
            btn.Click += (_, _) =>
            {
                _viewYear = _pickerYear;
                _viewMonth = monthNum;
                ToggleMonthPicker(false);
                RenderMonthGrid();
            };
            PickerMonthsGrid.Children.Add(btn);
        }
    }

    private void OnPickerPrevYear(object sender, RoutedEventArgs e)
    {
        _pickerYear = Math.Max(1300, _pickerYear - 1);
        RenderQuickPicker();
    }

    private void OnPickerNextYear(object sender, RoutedEventArgs e)
    {
        _pickerYear = Math.Min(1500, _pickerYear + 1);
        RenderQuickPicker();
    }

    // ==================== COLLAPSIBLE SIDE EVENTS CARD ====================

    private void ShowSideCard(DateOnly date)
    {
        _isSearchOpen = false;
        SearchOpenBtn.Tag = null;
        SideSearchView.Visibility = Visibility.Collapsed;
        PopulateSideCard(date);

        EnsureSideCardOpen();
    }

    private void EnsureSideCardOpen()
    {
        if (!_isSideOpen)
        {
            _isSideOpen = true;
            SideCardBorder.Visibility = Visibility.Visible;
            SideCardBorder.IsHitTestVisible = true;

            double startX = _activeDockEdge == TaskbarEdge.Left ? 26 : -26;
            var slide = new DoubleAnimation(startX, 0, TimeSpan.FromMilliseconds(220))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180));
            SideCardTranslate.BeginAnimation(TranslateTransform.XProperty, slide);
            SideCardBorder.BeginAnimation(OpacityProperty, fade);
        }
    }

    private void HideSideCard()
    {
        if (!_isSideOpen) return;
        _isSideOpen = false;
        _isComposerOpen = false;
        _isSearchOpen = false;
        _searchDebounceTimer.Stop();
        SearchOpenBtn.Tag = null;
        SideComposerView.Visibility = Visibility.Collapsed;
        SideSearchView.Visibility = Visibility.Collapsed;
        SideDetailsView.Visibility = Visibility.Visible;
        SideCardBorder.IsHitTestVisible = false;

        double endX = _activeDockEdge == TaskbarEdge.Left ? 20 : -20;
        var slide = new DoubleAnimation(0, endX, TimeSpan.FromMilliseconds(150))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        var fade = new DoubleAnimation(SideCardBorder.Opacity, 0, TimeSpan.FromMilliseconds(140));
        fade.Completed += (_, _) =>
        {
            if (!_isSideOpen)
                SideCardBorder.Visibility = Visibility.Collapsed;
        };
        SideCardTranslate.BeginAnimation(TranslateTransform.XProperty, slide);
        SideCardBorder.BeginAnimation(OpacityProperty, fade);
    }

    private void OnCloseSideCard(object sender, RoutedEventArgs e)
    {
        HideSideCard();
        RenderMonthGrid();
    }

    private void PopulateSideCard(DateOnly date)
    {
        _isComposerOpen = false;
        SideComposerView.Visibility = Visibility.Collapsed;
        SideDetailsView.Visibility = Visibility.Visible;

        ShamsiDate s = _calendar.ToShamsi(date);
        HijriDate h = _calendar.ToHijri(date, _settings.Current.HijriDayOffset);
        var dayEvents = _events.GetEventsForDate(
            date,
            _settings.Current.HijriDayOffset,
            _settings.Current.ShowAncientEvents,
            _settings.Current.ShowInternationalEvents);

        bool isFriday = date.DayOfWeek == DayOfWeek.Friday;
        bool isOfficialHoliday = dayEvents.Any(ev => ev.IsHoliday);

        SideDayNumberText.Text = PersianCalendarEngine.ToPersianDigits(s.Day);
        SideMonthYearText.Text = $"{PersianCalendarEngine.PersianMonths[s.Month]} {PersianCalendarEngine.ToPersianDigits(s.Year)}";
        SideWeekdayText.Text = PersianCalendarEngine.GetPersianWeekday(date.DayOfWeek);

        if (isOfficialHoliday || isFriday)
        {
            SideDayBadge.SetResourceReference(Border.BackgroundProperty, "HolidaySoftBrush");
            SideDayBadge.SetResourceReference(Border.BorderBrushProperty, "HolidayBorderBrush");
            SideDayNumberText.SetResourceReference(TextBlock.ForegroundProperty, "HolidayTextBrush");
        }
        else
        {
            SideDayBadge.SetResourceReference(Border.BackgroundProperty, "AccentSoftBrush");
            SideDayBadge.SetResourceReference(Border.BorderBrushProperty, "SubtleBorderBrush");
            SideDayNumberText.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        }

        SideHolidayPill.Visibility = isOfficialHoliday ? Visibility.Visible : Visibility.Collapsed;

        // Relative info + day of year
        DateOnly today = _clock.GetIranToday();
        int diffDays = date.DayNumber - today.DayNumber;
        string rel = diffDays switch
        {
            0 => "امروز",
            1 => "فردا",
            -1 => "دیروز",
            > 1 => $"{PersianCalendarEngine.ToPersianDigits(diffDays)} روز دیگر",
            _ => $"{PersianCalendarEngine.ToPersianDigits(-diffDays)} روز پیش"
        };
        int dayOfYear = _calendar.GetDayOfShamsiYear(s);
        int yearDays = _calendar.GetDaysInShamsiYear(s.Year);
        SideRelativeInfoText.Text = $"{rel}  •  روز {PersianCalendarEngine.ToPersianDigits(dayOfYear)} از {PersianCalendarEngine.ToPersianDigits(yearDays)}";

        // Equivalents
        SideShamsiNumText.Text = _calendar.FormatShamsiNumeric(s);
        SideGregText.Text = $"{date.Day} {PersianCalendarEngine.GregorianMonthsShortEnglish[date.Month]} {date.Year}  ({date:yyyy-MM-dd})";
        SideHijriText.Text = _calendar.FormatHijriLong(h);

        // Collapsible Prayer Times Card (1-line summary by default -> expands cleanly to 3x2 grid)
        PopulateSidePrayerCard(date);

        // Personal notes & reminders for this day
        PopulateSideNotesList(s);

        // Events list
        SideEventsListPanel.Children.Clear();
        if (dayEvents.Count == 0)
        {
            var empty = new Border
            {
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 16, 12, 16),
                Margin = new Thickness(0, 2, 0, 0)
            };
            empty.SetResourceReference(Border.BackgroundProperty, "SurfaceBgBrush");
            var txt = new TextBlock
            {
                Text = "مناسبت ثبت‌شده‌ای برای این روز وجود ندارد.",
                FontSize = 13,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            };
            txt.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            empty.Child = txt;
            SideEventsListPanel.Children.Add(empty);
            return;
        }

        foreach (CalendarEvent ev in dayEvents)
        {
            var card = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 0, 0, 8),
                BorderThickness = new Thickness(1)
            };

            if (ev.IsHoliday)
            {
                card.SetResourceReference(Border.BackgroundProperty, "HolidaySoftBrush");
                card.SetResourceReference(Border.BorderBrushProperty, "HolidayBorderBrush");
            }
            else
            {
                card.SetResourceReference(Border.BackgroundProperty, "SurfaceBgBrush");
                card.SetResourceReference(Border.BorderBrushProperty, "SubtleBorderBrush");
            }

            var content = new StackPanel();

            var badge = new Border
            {
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(6, 1.5, 6, 1.5),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 0, 0, 4)
            };

            var badgeText = new TextBlock
            {
                Text = ev.CategoryLabel,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold
            };

            if (ev.IsHoliday)
            {
                badge.SetResourceReference(Border.BackgroundProperty, "HolidaySoftBrush");
                badgeText.SetResourceReference(TextBlock.ForegroundProperty, "HolidayTextBrush");
            }
            else if (ev.Type == "AncientIran")
            {
                badge.SetResourceReference(Border.BackgroundProperty, "BadgeAncientBgBrush");
                badgeText.SetResourceReference(TextBlock.ForegroundProperty, "BadgeAncientFgBrush");
            }
            else if (ev.Type == "International")
            {
                badge.SetResourceReference(Border.BackgroundProperty, "BadgeIntlBgBrush");
                badgeText.SetResourceReference(TextBlock.ForegroundProperty, "BadgeIntlFgBrush");
            }
            else
            {
                badge.SetResourceReference(Border.BackgroundProperty, "BadgeIranBgBrush");
                badgeText.SetResourceReference(TextBlock.ForegroundProperty, "BadgeIranFgBrush");
            }

            badge.Child = badgeText;

            var title = new TextBlock
            {
                Text = ev.Title,
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 18
            };
            title.SetResourceReference(TextBlock.ForegroundProperty, ev.IsHoliday ? "HolidayTextBrush" : "TextPrimaryBrush");
            if (ev.IsHoliday) title.FontWeight = FontWeights.SemiBold;

            content.Children.Add(badge);
            content.Children.Add(title);
            card.Child = content;
            SideEventsListPanel.Children.Add(card);
        }
    }

    // ==================== DEDICATED SIDE-CARD SEARCH ====================

    private void OnToggleSearchSideCard(object sender, RoutedEventArgs e)
    {
        if (_isSideOpen && _isSearchOpen)
        {
            HideSideCard();
            RenderMonthGrid();
            return;
        }
        ShowSideSearch();
    }

    public void ShowSideSearch()
    {
        _isSearchOpen = true;
        _isComposerOpen = false;
        SearchOpenBtn.Tag = "Active";
        SideDetailsView.Visibility = Visibility.Collapsed;
        SideComposerView.Visibility = Visibility.Collapsed;
        SideSearchView.Visibility = Visibility.Visible;

        EnsureSideCardOpen();
        RenderMonthGrid();
        RunSearch();

        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            SearchQueryBox.Focus();
            SearchQueryBox.SelectAll();
        });
    }

    private void BuildSearchSuggestionChips()
    {
        SearchSuggestionsPanel.Children.Clear();
        foreach (string label in SearchService.QuickSuggestions)
        {
            string captured = label;
            var btn = new Button
            {
                Style = (Style)FindResource("SoftPillButton"),
                Content = captured,
                FontSize = 11,
                Padding = new Thickness(8, 3, 8, 3),
                Margin = new Thickness(0, 0, 5, 5)
            };
            btn.Click += (_, _) =>
            {
                SearchQueryBox.Text = captured;
                SearchQueryBox.Focus();
                SearchQueryBox.CaretIndex = captured.Length;
            };
            SearchSuggestionsPanel.Children.Add(btn);
        }
    }

    private void OnSearchScopeAll(object s, RoutedEventArgs e) => SetSearchScope(SearchScope.All);
    private void OnSearchScopeEvents(object s, RoutedEventArgs e) => SetSearchScope(SearchScope.Events);
    private void OnSearchScopeNotes(object s, RoutedEventArgs e) => SetSearchScope(SearchScope.Notes);

    private void SetSearchScope(SearchScope scope)
    {
        _searchScope = scope;
        RunSearch();
    }

    private void OnSearchQueryChanged(object sender, TextChangedEventArgs e)
    {
        bool hasText = !string.IsNullOrEmpty(SearchQueryBox.Text);
        SearchPlaceholderText.Visibility = hasText ? Visibility.Collapsed : Visibility.Visible;
        SearchClearBtn.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;

        _searchDebounceTimer.Stop();
        _searchDebounceTimer.Start();
    }

    private void OnSearchQueryKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _searchDebounceTimer.Stop();
            RunSearch();
            e.Handled = true;
        }
    }

    private void OnSearchClearClicked(object sender, RoutedEventArgs e)
    {
        SearchQueryBox.Text = "";
        SearchQueryBox.Focus();
    }

    private void RunSearch()
    {
        SearchScopeAllBtn.Tag = _searchScope == SearchScope.All ? "Active" : null;
        SearchScopeEventsBtn.Tag = _searchScope == SearchScope.Events ? "Active" : null;
        SearchScopeNotesBtn.Tag = _searchScope == SearchScope.Notes ? "Active" : null;

        string query = SearchQueryBox.Text ?? "";
        bool isEmpty = string.IsNullOrWhiteSpace(query);
        SearchSuggestionsPanel.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;

        DateOnly today = _clock.GetIranToday();
        SearchQueryOutput output = _search.Search(
            query,
            _searchScope,
            today,
            _settings.Current.HijriDayOffset,
            _settings.Current.ShowAncientEvents,
            _settings.Current.ShowInternationalEvents);

        if (output.IsShowingSuggestions)
        {
            SearchSummaryText.Text = _searchScope switch
            {
                SearchScope.Notes => "یادداشت‌ها و یادآورهای پیشِ رو",
                SearchScope.Events => "تعطیلات رسمی پیشِ رو",
                _ => "پیشنهادهای سریع و تعطیلات پیشِ رو"
            };
        }
        else if (output.TotalMatchCount == 0)
        {
            SearchSummaryText.Text = "نتیجه‌ای پیدا نشد";
        }
        else if (output.TotalMatchCount > output.Items.Count)
        {
            SearchSummaryText.Text = $"نمایش {PersianCalendarEngine.ToPersianDigits(output.Items.Count)} از {PersianCalendarEngine.ToPersianDigits(output.TotalMatchCount)} نتیجه";
        }
        else
        {
            SearchSummaryText.Text = $"{PersianCalendarEngine.ToPersianDigits(output.TotalMatchCount)} نتیجه";
        }

        SearchResultsListPanel.Children.Clear();
        if (output.Items.Count == 0)
        {
            var empty = new Border
            {
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(12, 20, 12, 20),
                BorderThickness = new Thickness(1)
            };
            empty.SetResourceReference(Border.BackgroundProperty, "SurfaceBgBrush");
            empty.SetResourceReference(Border.BorderBrushProperty, "SubtleBorderBrush");
            var msg = new TextBlock
            {
                Text = isEmpty
                    ? (_searchScope == SearchScope.Notes
                        ? "هنوز یادداشت یا یادآوری ثبت نشده است."
                        : "موردی برای نمایش وجود ندارد.")
                    : "موردی با این عبارت پیدا نشد. کلمه کوتاه‌تری امتحان کنید یا فیلتر بالا را تغییر دهید.",
                FontSize = 13,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 18
            };
            msg.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            empty.Child = msg;
            SearchResultsListPanel.Children.Add(empty);
            return;
        }

        foreach (SearchResultItem item in output.Items)
        {
            SearchResultsListPanel.Children.Add(BuildSearchResultCard(item));
        }

        SearchResultsScroller.ScrollToTop();
    }

    private Border BuildSearchResultCard(SearchResultItem item)
    {
        var card = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(0, 0, 0, 8),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand
        };

        if (item.IsHoliday)
        {
            card.SetResourceReference(Border.BackgroundProperty, "HolidaySoftBrush");
            card.SetResourceReference(Border.BorderBrushProperty, "HolidayBorderBrush");
        }
        else if (item.BadgeKind == "reminder")
        {
            card.Background = AmberSearchCardBgBrush;
            card.BorderBrush = AmberSearchCardBorderBrush;
        }
        else
        {
            card.SetResourceReference(Border.BackgroundProperty, "SurfaceBgBrush");
            card.SetResourceReference(Border.BorderBrushProperty, "SubtleBorderBrush");
        }

        var content = new StackPanel();
        var topRow = new Grid { Margin = new Thickness(0, 0, 0, 3) };
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        Border badge = item.BadgeKind switch
        {
            "holiday" => MakeSmallPill(item.BadgeText, "HolidaySoftBrush", "HolidayTextBrush"),
            "ancient" => MakeSmallPill(item.BadgeText, "BadgeAncientBgBrush", "BadgeAncientFgBrush"),
            "intl" => MakeSmallPill(item.BadgeText, "BadgeIntlBgBrush", "BadgeIntlFgBrush"),
            "reminder" => MakeAmberPill(item.BadgeText),
            "note" => MakeSmallPill(item.BadgeText, "AccentSoftBrush", "AccentBrush"),
            _ => MakeSmallPill(item.BadgeText, "BadgeIranBgBrush", "BadgeIranFgBrush")
        };
        Grid.SetColumn(badge, 0);
        topRow.Children.Add(badge);

        var title = new TextBlock
        {
            Text = item.Title,
            FontSize = 13,
            FontWeight = item.IsHoliday || item.IsNote ? FontWeights.SemiBold : FontWeights.Normal,
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 36,
            TextTrimming = TextTrimming.CharacterEllipsis,
            LineHeight = 17.5
        };
        title.SetResourceReference(TextBlock.ForegroundProperty, item.IsHoliday ? "HolidayTextBrush" : "TextPrimaryBrush");

        var sub = new TextBlock
        {
            Text = item.Subtitle,
            FontSize = 11,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 2.5, 0, 0)
        };
        sub.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");

        content.Children.Add(topRow);
        content.Children.Add(title);
        content.Children.Add(sub);
        card.Child = content;

        card.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            _selectedDate = item.GregorianDate;
            _viewYear = item.ShamsiDate.Year;
            _viewMonth = item.ShamsiDate.Month;
            ShowSideCard(item.GregorianDate);
            RenderMonthGrid();
        };

        return card;
    }

    // ==================== PERSONAL NOTES & TEHRAN REMINDERS ====================

    private void UpdateNotesNavBadge()
    {
        ShamsiDate todayShamsi = _calendar.ToShamsi(_clock.GetIranToday());
        int missed = _notes.MissedUnreadCount;
        if (missed > 0)
        {
            NavNotesBadgeDot.SetResourceReference(Shape.FillProperty, "DndAccentBrush");
            NavNotesBadgeDot.Visibility = Visibility.Visible;
            NavNotesBtn.ToolTip = $"یادداشت‌ها و یادآورها ({PersianCalendarEngine.ToPersianDigits(missed)} یادآور خوانده‌نشده در حالت سکوت)";
        }
        else if (_notes.HasActiveTodayItems(todayShamsi))
        {
            NavNotesBadgeDot.Fill = AmberSolidBrush;
            NavNotesBadgeDot.Visibility = Visibility.Visible;
            NavNotesBtn.ToolTip = "یادداشت‌ها و یادآورها (به وقت تهران)";
        }
        else
        {
            NavNotesBadgeDot.Visibility = Visibility.Collapsed;
            NavNotesBtn.ToolTip = "یادداشت‌ها و یادآورها (به وقت تهران)";
        }
    }

    public void RefreshNotesIndicators()
    {
        UpdateNotesNavBadge();
        RenderMonthGrid();
        if (_isSideOpen && !_isComposerOpen)
        {
            if (_isSearchOpen)
                RunSearch();
            else
                PopulateSideNotesList(_calendar.ToShamsi(_selectedDate));
        }
        if (_activeTab == 4)
            RenderAllNotesTab();
    }

    private void PopulateSideNotesList(ShamsiDate date)
    {
        var list = _notes.GetForDate(date);
        SideNotesListPanel.Children.Clear();

        if (list.Count == 0)
        {
            SideNotesListPanel.Visibility = Visibility.Collapsed;
            SideNotesCountPill.Visibility = Visibility.Collapsed;
            return;
        }

        SideNotesListPanel.Visibility = Visibility.Visible;
        SideNotesCountPill.Visibility = Visibility.Visible;
        SideNotesCountText.Text = PersianCalendarEngine.ToPersianDigits(list.Count);

        foreach (DateNoteItem note in list)
        {
            SideNotesListPanel.Children.Add(BuildNoteItemCard(note, date, showDateChip: false));
        }
    }

    private Border BuildNoteItemCard(DateNoteItem note, ShamsiDate contextShamsi, bool showDateChip, int daysFromToday = 0)
    {
        bool done = note.IsCompletedForDate(contextShamsi);

        var card = new Border
        {
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(9, 8, 9, 8),
            Margin = new Thickness(0, 0, 0, 6),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            Opacity = done ? 0.56 : 1.0
        };

        if (note.IsMissedUnread)
        {
            card.SetResourceReference(Border.BackgroundProperty, "DndSoftBrush");
            card.SetResourceReference(Border.BorderBrushProperty, "DndBorderBrush");
        }
        else if (note.HasReminder && !done)
        {
            card.Background = AmberReminderCardBgBrush;
            card.BorderBrush = AmberReminderCardBorderBrush;
        }
        else
        {
            card.SetResourceReference(Border.BackgroundProperty, "SurfaceBgBrush");
            card.SetResourceReference(Border.BorderBrushProperty, "SubtleBorderBrush");
        }

        var rootGrid = new Grid();
        rootGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        rootGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        rootGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // Completion circle toggle
        var checkBtn = new Button
        {
            Width = 20,
            Height = 20,
            Margin = new Thickness(0, 1, 8, 0),
            VerticalAlignment = VerticalAlignment.Top,
            Cursor = Cursors.Hand,
            ToolTip = done ? "برگرداندن به انجام‌نشده" : "علامت‌گذاری به‌عنوان انجام‌شده"
        };
        var checkBorder = new Border
        {
            Width = 18,
            Height = 18,
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(1.5),
            Background = done ? AmberSolidBrush : Brushes.Transparent,
            BorderBrush = AmberSolidBrush
        };
        if (done)
        {
            checkBorder.Child = new TextBlock
            {
                Text = "✓",
                FontSize = 12,
                FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = AmberDarkTextBrush
            };
        }
        checkBtn.Template = new ControlTemplate(typeof(Button))
        {
            VisualTree = new FrameworkElementFactory(typeof(ContentPresenter))
        };
        checkBtn.Content = checkBorder;
        checkBtn.Click += (_, e) =>
        {
            e.Handled = true;
            _notes.SetCompleted(note.Id, contextShamsi, !done);
        };
        Grid.SetColumn(checkBtn, 0);
        rootGrid.Children.Add(checkBtn);

        // Text + Meta pills
        var content = new StackPanel();
        var titleTxt = new TextBlock
        {
            Text = note.Title,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            TextDecorations = done ? TextDecorations.Strikethrough : null
        };
        titleTxt.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        content.Children.Add(titleTxt);

        if (!string.IsNullOrWhiteSpace(note.Body))
        {
            var bodyTxt = new TextBlock
            {
                Text = note.Body,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                MaxHeight = 36,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 2, 0, 0)
            };
            bodyTxt.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            content.Children.Add(bodyTxt);
        }

        // Metadata badges row
        var metaRow = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        if (showDateChip)
        {
            string rel = daysFromToday switch
            {
                0 => "امروز",
                1 => "فردا",
                -1 => "دیروز",
                > 1 => $"{PersianCalendarEngine.ToPersianDigits(daysFromToday)} روز دیگر",
                _ => $"{PersianCalendarEngine.ToPersianDigits(-daysFromToday)} روز پیش"
            };
            metaRow.Children.Add(MakeSmallPill(
                $"{rel} • {_calendar.FormatShamsiShort(contextShamsi)}",
                "AccentSoftBrush",
                "AccentBrush"));
        }

        if (note.HasReminder)
        {
            string timeText = PersianCalendarEngine.FormatClockTime(note.ReminderHour, note.ReminderMinute);
            metaRow.Children.Add(MakeAmberPill($"{timeText} تهران"));
        }

        if (note.RepeatYearly)
        {
            metaRow.Children.Add(MakeSmallPill("سالانه", "BadgeAncientBgBrush", "BadgeAncientFgBrush"));
        }

        if (note.IsMissedUnread)
        {
            metaRow.Children.Add(MakeSmallPill("در حالت سکوت", "DndSoftBrush", "DndAccentBrush"));
        }

        if (metaRow.Children.Count > 0)
            content.Children.Add(metaRow);

        Grid.SetColumn(content, 1);
        rootGrid.Children.Add(content);

        // Delete button
        var delBtn = new Button
        {
            Style = (Style)FindResource("IconPillButton"),
            Width = 22,
            Height = 22,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(4, 0, 0, 0),
            ToolTip = "حذف",
            Content = new Path
            {
                Width = 8,
                Height = 8,
                Stretch = Stretch.Uniform,
                StrokeThickness = 1.7,
                StrokeStartLineCap = PenLineCap.Round,
                Data = DeleteCrossGeometry
            }
        };
        ((Path)delBtn.Content).SetResourceReference(Shape.StrokeProperty, "TextMutedBrush");
        delBtn.Click += (_, e) =>
        {
            e.Handled = true;
            _notes.Delete(note.Id);
            ShowMiniToast("حذف شد");
        };
        Grid.SetColumn(delBtn, 2);
        rootGrid.Children.Add(delBtn);

        card.Child = rootGrid;
        card.MouseLeftButtonUp += (_, e) =>
        {
            if (e.Handled) return;
            if (showDateChip)
            {
                // Jump from Overview Tab to Calendar + Side Card on that date
                if (_calendar.TryFromShamsi(contextShamsi.Year, contextShamsi.Month, contextShamsi.Day, out DateOnly target))
                {
                    _selectedDate = target;
                    _viewYear = contextShamsi.Year;
                    _viewMonth = contextShamsi.Month;
                    SwitchTab(0);
                    ShowSideCard(target);
                    RenderMonthGrid();
                }
            }
            else
            {
                OpenSideComposer(note.HasReminder, note);
            }
        };

        return card;
    }

    private static Border MakeSmallPill(string text, string bgResKey, string fgResKey)
    {
        var b = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(6, 2, 6, 2),
            Margin = new Thickness(0, 0, 4, 2)
        };
        b.SetResourceReference(Border.BackgroundProperty, bgResKey);
        var tb = new TextBlock { Text = text, FontSize = 11, FontWeight = FontWeights.SemiBold };
        tb.SetResourceReference(TextBlock.ForegroundProperty, fgResKey);
        b.Child = tb;
        return b;
    }

    private static Border MakeAmberPill(string text)
    {
        var b = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(6, 2, 6, 2),
            Margin = new Thickness(0, 0, 4, 2),
            Background = AmberPillBgBrush
        };
        b.Child = new TextBlock
        {
            Text = text,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = AmberSolidBrush
        };
        return b;
    }

    // --- Inline Side Card Composer ---

    private void OnSideNewNoteClicked(object sender, RoutedEventArgs e) =>
        OpenSideComposer(asReminder: false, editing: null);

    private void OnSideNewReminderClicked(object sender, RoutedEventArgs e) =>
        OpenSideComposer(asReminder: true, editing: null);

    private void OpenSideComposer(bool asReminder, DateNoteItem? editing)
    {
        _editingNote = editing;
        _isComposerOpen = true;

        ShamsiDate s = _calendar.ToShamsi(_selectedDate);
        ComposerDateSubtitle.Text = _calendar.FormatShamsiLong(_selectedDate, s);
        ComposerErrorText.Visibility = Visibility.Collapsed;

        if (editing is not null)
        {
            ComposerHeaderTitle.Text = editing.HasReminder ? "ویرایش یادآور" : "ویرایش یادداشت";
            ComposerTitleBox.Text = editing.Title;
            ComposerBodyBox.Text = editing.Body;
            ComposerHasReminderToggle.IsChecked = editing.HasReminder;
            ComposerHourBox.Text = PersianCalendarEngine.ToPersianDigits(editing.ReminderHour, "00");
            ComposerMinuteBox.Text = PersianCalendarEngine.ToPersianDigits(editing.ReminderMinute, "00");
            ComposerRepeatToggle.IsChecked = editing.RepeatYearly;
            ComposerDeleteBtn.Visibility = Visibility.Visible;
        }
        else
        {
            ComposerHeaderTitle.Text = asReminder ? "یادآور جدید" : "یادداشت جدید";
            ComposerTitleBox.Text = "";
            ComposerBodyBox.Text = "";
            ComposerHasReminderToggle.IsChecked = asReminder;

            DateTime nextTehranHour = _clock.GetIranNow().AddHours(1);
            ComposerHourBox.Text = PersianCalendarEngine.ToPersianDigits(nextTehranHour.Hour, "00");
            ComposerMinuteBox.Text = PersianCalendarEngine.ToPersianDigits(0, "00");
            ComposerRepeatToggle.IsChecked = false;
            ComposerDeleteBtn.Visibility = Visibility.Collapsed;
        }

        UpdateComposerReminderFields();
        SideDetailsView.Visibility = Visibility.Collapsed;
        SideComposerView.Visibility = Visibility.Visible;

        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            ComposerTitleBox.Focus();
            ComposerTitleBox.CaretIndex = ComposerTitleBox.Text.Length;
        });
    }

    private void UpdateComposerReminderFields()
    {
        bool on = ComposerHasReminderToggle.IsChecked == true;
        ComposerTimePanel.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        ComposerSaveBtn.Content = on ? "ذخیره یادآور" : "ذخیره یادداشت";
    }

    private void OnComposerReminderToggled(object sender, RoutedEventArgs e) => UpdateComposerReminderFields();

    private void OnPresetTime09(object s, RoutedEventArgs e) => SetComposerTime(9, 0);
    private void OnPresetTime12(object s, RoutedEventArgs e) => SetComposerTime(12, 0);
    private void OnPresetTime18(object s, RoutedEventArgs e) => SetComposerTime(18, 0);
    private void OnPresetTime21(object s, RoutedEventArgs e) => SetComposerTime(21, 0);

    private void SetComposerTime(int h, int m)
    {
        ComposerHourBox.Text = PersianCalendarEngine.ToPersianDigits(h, "00");
        ComposerMinuteBox.Text = PersianCalendarEngine.ToPersianDigits(m, "00");
    }

    private void OnComposerTitleKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            SaveComposerNote();
        }
    }

    private void OnComposerCancelClicked(object sender, RoutedEventArgs e)
    {
        _isComposerOpen = false;
        _editingNote = null;
        SideComposerView.Visibility = Visibility.Collapsed;
        SideDetailsView.Visibility = Visibility.Visible;
    }

    private void OnComposerSaveClicked(object sender, RoutedEventArgs e) => SaveComposerNote();

    private void SaveComposerNote()
    {
        string title = ComposerTitleBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(title))
        {
            ComposerErrorText.Text = "لطفاً یک عنوان کوتاه وارد کنید.";
            ComposerErrorText.Visibility = Visibility.Visible;
            ComposerTitleBox.Focus();
            return;
        }

        bool hasReminder = ComposerHasReminderToggle.IsChecked == true;
        int hour = 9, minute = 0;
        if (hasReminder)
        {
            if (!TryParseInt(ComposerHourBox.Text, out hour) || hour is < 0 or > 23 ||
                !TryParseInt(ComposerMinuteBox.Text, out minute) || minute is < 0 or > 59)
            {
                ComposerErrorText.Text = "ساعت باید بین ۰ تا ۲۳ و دقیقه بین ۰ تا ۵۹ باشد.";
                ComposerErrorText.Visibility = Visibility.Visible;
                return;
            }
        }

        ShamsiDate s = _calendar.ToShamsi(_selectedDate);
        DateNoteItem item = _editingNote ?? new DateNoteItem
        {
            ShamsiYear = s.Year,
            ShamsiMonth = s.Month,
            ShamsiDay = s.Day
        };

        item.Title = title;
        item.Body = ComposerBodyBox.Text.Trim();
        item.HasReminder = hasReminder;
        item.ReminderHour = hour;
        item.ReminderMinute = minute;
        item.RepeatYearly = ComposerRepeatToggle.IsChecked == true;
        if (hasReminder)
            item.LastTriggeredKey = ""; // Allow re-triggering if user edited time

        _notes.AddOrUpdate(item);
        _editingNote = null;
        _isComposerOpen = false;
        PopulateSideCard(_selectedDate);
        ShowMiniToast(hasReminder ? "یادآور ذخیره شد" : "یادداشت ذخیره شد");
    }

    private void OnComposerDeleteClicked(object sender, RoutedEventArgs e)
    {
        if (_editingNote is not null)
        {
            _notes.Delete(_editingNote.Id);
            _editingNote = null;
        }
        _isComposerOpen = false;
        PopulateSideCard(_selectedDate);
        ShowMiniToast("حذف شد");
    }

    // --- Tab 4: Overview Notes & Reminders ---

    private void OnNotesFilterToday(object s, RoutedEventArgs e) { _notesFilterMode = 0; RenderAllNotesTab(); }
    private void OnNotesFilterUpcoming(object s, RoutedEventArgs e) { _notesFilterMode = 1; RenderAllNotesTab(); }
    private void OnNotesFilterAll(object s, RoutedEventArgs e) { _notesFilterMode = 2; RenderAllNotesTab(); }

    private void OnQuickAddTodayReminder(object sender, RoutedEventArgs e)
    {
        DateOnly today = _clock.GetIranToday();
        ShamsiDate s = _calendar.ToShamsi(today);
        _selectedDate = today;
        _viewYear = s.Year;
        _viewMonth = s.Month;
        SwitchTab(0);
        ShowSideCard(today);
        RenderMonthGrid();
        OpenSideComposer(asReminder: true, editing: null);
    }

    private void RenderAllNotesTab()
    {
        NotesFilterTodayBtn.Tag = _notesFilterMode == 0 ? "Active" : null;
        NotesFilterUpcomingBtn.Tag = _notesFilterMode == 1 ? "Active" : null;
        NotesFilterAllBtn.Tag = _notesFilterMode == 2 ? "Active" : null;

        UpdateNotesNavBadge();

        int missedCount = _notes.MissedUnreadCount;
        if (missedCount > 0)
        {
            NotesMissedBanner.Visibility = Visibility.Visible;
            NotesMissedBannerText.Text = $"{PersianCalendarEngine.ToPersianDigits(missedCount)} یادآور در حالت سکوت ثبت شد";
        }
        else
        {
            NotesMissedBanner.Visibility = Visibility.Collapsed;
        }

        RefreshDndVisuals();

        AllNotesListPanel.Children.Clear();
        DateOnly today = _clock.GetIranToday();
        var entries = _notes.GetFilteredEntries(today, _calendar, _notesFilterMode);

        if (entries.Count == 0)
        {
            var emptyBox = new Border
            {
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(16, 26, 16, 26),
                Margin = new Thickness(0, 12, 0, 0),
                BorderThickness = new Thickness(1)
            };
            emptyBox.SetResourceReference(Border.BackgroundProperty, "SurfaceBgBrush");
            emptyBox.SetResourceReference(Border.BorderBrushProperty, "SubtleBorderBrush");

            var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            var msg = new TextBlock
            {
                Text = _notesFilterMode == 0
                    ? "برای امروز یادداشت یا یادآوری ثبت نشده است."
                    : "هنوز یادداشت یا یادآوری ثبت نشده است.",
                FontSize = 13,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            };
            msg.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");

            var hint = new TextBlock
            {
                Text = "روی هر روز در تقویم کلیک کنید یا از دکمه بالا یک یادآور جدید بسازید",
                FontSize = 12,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 0)
            };
            hint.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");

            sp.Children.Add(msg);
            sp.Children.Add(hint);
            emptyBox.Child = sp;
            AllNotesListPanel.Children.Add(emptyBox);
            return;
        }

        foreach (UpcomingNoteEntry entry in entries)
        {
            AllNotesListPanel.Children.Add(
                BuildNoteItemCard(entry.Note, entry.NextShamsiDate, showDateChip: true, daysFromToday: entry.DaysFromToday));
        }
    }

    private void OnClearAllMissedClicked(object sender, RoutedEventArgs e)
    {
        _notes.ClearMissedUnread();
        ShowMiniToast("علامت‌گذاری خوانده‌شده انجام شد");
    }

    // ==================== DO NOT DISTURB / QUIET HOURS ====================

    private void OnToggleNotesDndPanel(object sender, RoutedEventArgs e)
    {
        _isDndBarExpanded = !_isDndBarExpanded;
        NotesDndQuickBar.Visibility = _isDndBarExpanded ? Visibility.Visible : Visibility.Collapsed;
        RefreshDndVisuals();
    }

    private void OnQuickDndOff(object sender, RoutedEventArgs e)
    {
        QuietModeService.Disable(_settings.Current);
        SaveAndNotifySettings();
        ShowMiniToast("حالت مزاحم نشو خاموش شد");
    }

    private void OnQuickDnd1Hour(object sender, RoutedEventArgs e)
    {
        QuietModeService.EnableForMinutes(_settings.Current, DateTime.UtcNow, 60);
        SaveAndNotifySettings();
        ShowMiniToast(PersianCalendarEngine.ToPersianDigits("سکوت به مدت 1 ساعت فعال شد"));
    }

    private void OnQuickDndMorning(object sender, RoutedEventArgs e)
    {
        QuietModeService.EnableUntilTehranMorning(_settings.Current, _clock.GetIranNow(), morningHour: 8);
        SaveAndNotifySettings();
        ShowMiniToast($"سکوت تا ساعت {PersianCalendarEngine.FormatClockTime(8, 0)} تهران فعال شد");
    }

    private void OnQuickDndOn(object sender, RoutedEventArgs e)
    {
        QuietModeService.EnableIndefinite(_settings.Current);
        SaveAndNotifySettings();
        ShowMiniToast("حالت مزاحم نشو فعال شد");
    }

    private void OnDndManualToggled(object sender, RoutedEventArgs e)
    {
        if (DndManualToggle.IsChecked == true)
            QuietModeService.EnableIndefinite(_settings.Current);
        else
            QuietModeService.Disable(_settings.Current);
        SaveAndNotifySettings();
    }

    private void OnQuietHoursToggled(object sender, RoutedEventArgs e)
    {
        _settings.Current.QuietHoursEnabled = QuietHoursToggle.IsChecked == true;
        QuietHoursPanel.Visibility = _settings.Current.QuietHoursEnabled ? Visibility.Visible : Visibility.Collapsed;
        SaveAndNotifySettings();
    }

    private void OnQuietHoursInputChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressInputEvents) return;
        if (!TryParseInt(QuietStartHourBox.Text, out int sh) || sh is < 0 or > 23 ||
            !TryParseInt(QuietStartMinBox.Text, out int sm) || sm is < 0 or > 59 ||
            !TryParseInt(QuietEndHourBox.Text, out int eh) || eh is < 0 or > 23 ||
            !TryParseInt(QuietEndMinBox.Text, out int em) || em is < 0 or > 59)
        {
            QuietHoursHintText.Text = "ساعت باید بین ۰ تا ۲۳ و دقیقه بین ۰ تا ۵۹ باشد.";
            QuietHoursHintText.SetResourceReference(TextBlock.ForegroundProperty, "HolidayTextBrush");
            return;
        }

        _settings.Current.QuietHoursStartHour = sh;
        _settings.Current.QuietHoursStartMinute = sm;
        _settings.Current.QuietHoursEndHour = eh;
        _settings.Current.QuietHoursEndMinute = em;
        _settings.Save();
        QuietHoursHintText.Text = sh == eh && sm == em
            ? "ساعت شروع و پایان نباید یکسان باشد."
            : "در این بازه یادآورها بی‌صدا و بدون پرش در تب زنگوله ثبت می‌شوند.";
        QuietHoursHintText.SetResourceReference(TextBlock.ForegroundProperty, sh == eh && sm == em ? "HolidayTextBrush" : "TextMutedBrush");
        RefreshDndVisuals();
        SettingsChanged?.Invoke();
    }

    public void RefreshDndVisuals()
    {
        QuietModeState q = _quietMode.Evaluate(
            _settings.Current,
            DateTime.UtcNow,
            _clock.GetIranNow(),
            out bool expired);
        if (expired) _settings.Save();

        NotesDndBtn.Tag = q.IsActive ? "Active" : null;
        NotesDndBtn.ToolTip = q.IsActive
            ? $"حالت مزاحم نشو فعال — {q.Label}"
            : "حالت مزاحم نشو (سکوت اعلان‌ها)";
        NotesDndStatusText.Text = q.Label;
        DndEffectiveStatusText.Text = $"وضعیت فعلی: {q.Label}";
        DndEffectiveStatusText.SetResourceReference(
            TextBlock.ForegroundProperty,
            q.IsActive ? "DndAccentBrush" : "TextMutedBrush");

        bool isMorningPreset = q.Reason == QuietModeReason.ManualTimed &&
                               q.UntilIranTime is DateTime u && u.Hour == 8 && u.Minute == 0;
        QuickDndOffBtn.Tag = !_settings.Current.DndEnabled ? "Active" : null;
        QuickDndOnBtn.Tag = _settings.Current.DndEnabled && _settings.Current.DndUntilUtc is null ? "Active" : null;
        QuickDndMorningBtn.Tag = isMorningPreset ? "Active" : null;
        QuickDnd1hBtn.Tag = q.Reason == QuietModeReason.ManualTimed && !isMorningPreset ? "Active" : null;
        DndManualToggle.IsChecked = _settings.Current.DndEnabled;
    }

    private void SyncQuietHoursControls()
    {
        AppSettings s = _settings.Current;
        AutoWindowsDndToggle.IsChecked = s.AutoRespectWindowsDnd;
        QuietHoursToggle.IsChecked = s.QuietHoursEnabled;
        QuietHoursPanel.Visibility = s.QuietHoursEnabled ? Visibility.Visible : Visibility.Collapsed;

        _suppressInputEvents = true;
        QuietStartHourBox.Text = PersianCalendarEngine.ToPersianDigits(s.QuietHoursStartHour, "00");
        QuietStartMinBox.Text = PersianCalendarEngine.ToPersianDigits(s.QuietHoursStartMinute, "00");
        QuietEndHourBox.Text = PersianCalendarEngine.ToPersianDigits(s.QuietHoursEndHour, "00");
        QuietEndMinBox.Text = PersianCalendarEngine.ToPersianDigits(s.QuietHoursEndMinute, "00");
        _suppressInputEvents = false;

        RefreshDndVisuals();
    }

    // ==================== OFFLINE PRAYER TIMES (UT GEOPHYSICS) ====================

    public void RefreshMainPrayerStrip(HijriDate? hijriToday = null)
    {
        if (!_settings.Current.ShowPrayerTimes)
        {
            MainPrayerStripBtn.Visibility = Visibility.Collapsed;
            return;
        }

        MainPrayerStripBtn.Visibility = Visibility.Visible;
        NextPrayerInfo next = _prayers.GetNextPrayer(DateTime.UtcNow, _settings.Current);
        string label = next.Label;
        if (hijriToday is HijriDate h && h.Month == 9)
        {
            if (next.Key == "fajr") label = "سحر (اذان صبح)";
            else if (next.Key == "maghrib") label = "افطار (اذان مغرب)";
        }

        MainNextPrayerText.Text = $"{label} {PrayerTimesService.FormatTimePersian(next.Time)}";
        MainNextPrayerCountdownText.Text = PrayerTimesService.FormatCountdownPersian(next.Remaining);
    }

    private void OnMainPrayerStripClicked(object sender, RoutedEventArgs e)
    {
        DateOnly today = _clock.GetIranToday();
        ShamsiDate s = _calendar.ToShamsi(today);
        _viewYear = s.Year;
        _viewMonth = s.Month;
        _selectedDate = today;
        _isSidePrayerExpanded = true;
        if (_isMonthPickerOpen) ToggleMonthPicker(false);
        ShowSideCard(today);
        RenderMonthGrid();
    }

    private void OnToggleSidePrayerExpanded(object sender, RoutedEventArgs e)
    {
        _isSidePrayerExpanded = !_isSidePrayerExpanded;
        UpdateSidePrayerExpandedVisual();
    }

    private void UpdateSidePrayerExpandedVisual()
    {
        SidePrayerExpandedPanel.Visibility = _isSidePrayerExpanded ? Visibility.Visible : Visibility.Collapsed;
        SidePrayerChevron.Data = _isSidePrayerExpanded ? ChevronUpGeometry : ChevronDownGeometry;
    }

    private void PopulateSidePrayerCard(DateOnly date)
    {
        if (!_settings.Current.ShowPrayerTimes)
        {
            SidePrayerCard.Visibility = Visibility.Collapsed;
            return;
        }

        SidePrayerCard.Visibility = Visibility.Visible;
        DailyPrayerTimes pt = _prayers.GetPrayerTimes(date, _settings.Current);
        DateOnly iranToday = _clock.GetIranToday();

        SidePrayerHeaderText.Text = $"اوقات شرعی {pt.CityName}";

        string? highlightKey = null;
        if (date == iranToday)
        {
            NextPrayerInfo next = _prayers.GetNextPrayer(DateTime.UtcNow, _settings.Current);
            if (!next.IsTomorrow) highlightKey = next.Key;
        }

        SidePrayerGrid.Children.Clear();
        (string Key, string Label, TimeOnly Time)[] cells =
        [
            ("fajr", "اذان صبح", pt.Fajr),
            ("sunrise", "طلوع آفتاب", pt.Sunrise),
            ("dhuhr", "اذان ظهر", pt.Dhuhr),
            ("sunset", "غروب آفتاب", pt.Sunset),
            ("maghrib", "اذان مغرب", pt.Maghrib),
            ("midnight", "نیمه‌شب شرعی", pt.Midnight)
        ];

        for (int i = 0; i < cells.Length; i++)
        {
            var c = cells[i];
            bool isNext = c.Key == highlightKey;
            var tile = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(2, 6, 2, 6),
                Margin = new Thickness(2),
                BorderThickness = new Thickness(1)
            };
            tile.SetResourceReference(Border.BackgroundProperty, isNext ? "AccentSoftBrush" : "InputBgBrush");
            tile.SetResourceReference(Border.BorderBrushProperty, isNext ? "AccentBrush" : "SubtleBorderBrush");

            var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            var lbl = new TextBlock
            {
                Text = c.Label,
                FontSize = 11,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            lbl.SetResourceReference(TextBlock.ForegroundProperty, isNext ? "AccentBrush" : "TextMutedBrush");

            var tm = new TextBlock
            {
                Text = PrayerTimesService.FormatTimePersian(c.Time),
                FontSize = _settings.Current.Use24HourClock ? 13 : 12,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 2, 0, 0)
            };
            System.Windows.Documents.Typography.SetNumeralAlignment(tm, FontNumeralAlignment.Tabular);
            tm.SetResourceReference(TextBlock.ForegroundProperty, isNext ? "AccentBrush" : "TextPrimaryBrush");

            sp.Children.Add(lbl);
            sp.Children.Add(tm);
            tile.Child = sp;
            SidePrayerGrid.Children.Add(tile);
        }

        SidePrayerExtraText.Text = $"عصر {PrayerTimesService.FormatTimePersian(pt.Asr)}  •  عشاء {PrayerTimesService.FormatTimePersian(pt.Isha)}";
        UpdateSidePrayerExpandedVisual();
    }

    private void SyncPrayerSettingsControls()
    {
        AppSettings s = _settings.Current;
        ShowPrayerTimesToggle.IsChecked = s.ShowPrayerTimes;
        PrayerSettingsDetailPanel.Visibility = s.ShowPrayerTimes ? Visibility.Visible : Visibility.Collapsed;

        IranCityInfo city = PrayerTimesService.FindCity(s.PrayerCityId);
        PrayerSelectedCityText.Text = $"{city.Name} ({city.Province})";
        PrayerCityRow.Visibility = s.UseCustomPrayerCoords ? Visibility.Collapsed : Visibility.Visible;
        if (s.UseCustomPrayerCoords)
        {
            _isCityPickerOpen = false;
            PrayerCityDropdownPanel.Visibility = Visibility.Collapsed;
        }

        PrayerMethodTehranBtn.Tag = s.PrayerMethod == PrayerCalculationMethod.Tehran ? "Active" : null;
        PrayerMethodJafariBtn.Tag = s.PrayerMethod == PrayerCalculationMethod.Jafari ? "Active" : null;
        PrayerMethodMwlBtn.Tag = s.PrayerMethod == PrayerCalculationMethod.Mwl ? "Active" : null;

        CustomPrayerCoordsToggle.IsChecked = s.UseCustomPrayerCoords;
        CustomPrayerCoordsPanel.Visibility = s.UseCustomPrayerCoords ? Visibility.Visible : Visibility.Collapsed;

        _suppressInputEvents = true;
        CustomLatBox.Text = s.CustomLatitude.ToString("0.####", CultureInfo.InvariantCulture);
        CustomLonBox.Text = s.CustomLongitude.ToString("0.####", CultureInfo.InvariantCulture);
        CustomUtcBox.Text = s.CustomUtcOffsetHours.ToString("0.##", CultureInfo.InvariantCulture);
        CustomCityNameBox.Text = s.CustomCityName;
        _suppressInputEvents = false;

        AdhanNotifyToggle.IsChecked = s.EnableAdhanNotification;
        AdhanSoundRow.Visibility = s.EnableAdhanNotification ? Visibility.Visible : Visibility.Collapsed;
        AdhanSoundToggle.IsChecked = s.EnableAdhanSound;
    }

    private void OnPrayerSettingToggled(object sender, RoutedEventArgs e)
    {
        AppSettings s = _settings.Current;
        s.ShowPrayerTimes = ShowPrayerTimesToggle.IsChecked == true;
        s.UseCustomPrayerCoords = CustomPrayerCoordsToggle.IsChecked == true;
        s.EnableAdhanNotification = AdhanNotifyToggle.IsChecked == true;
        s.EnableAdhanSound = AdhanSoundToggle.IsChecked == true;
        SaveAndNotifySettings(rerenderCalendar: true);
    }

    private void OnSelectPrayerMethodTehran(object s, RoutedEventArgs e) { _settings.Current.PrayerMethod = PrayerCalculationMethod.Tehran; SaveAndNotifySettings(rerenderCalendar: true); }
    private void OnSelectPrayerMethodJafari(object s, RoutedEventArgs e) { _settings.Current.PrayerMethod = PrayerCalculationMethod.Jafari; SaveAndNotifySettings(rerenderCalendar: true); }
    private void OnSelectPrayerMethodMwl(object s, RoutedEventArgs e) { _settings.Current.PrayerMethod = PrayerCalculationMethod.Mwl; SaveAndNotifySettings(rerenderCalendar: true); }

    private void OnTogglePrayerCityPicker(object sender, RoutedEventArgs e)
    {
        _isCityPickerOpen = !_isCityPickerOpen;
        PrayerCityDropdownPanel.Visibility = _isCityPickerOpen ? Visibility.Visible : Visibility.Collapsed;
        if (_isCityPickerOpen)
        {
            PrayerCitySearchBox.Text = "";
            RenderPrayerCityPickerList("");
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () => PrayerCitySearchBox.Focus());
        }
    }

    private void OnPrayerCitySearchChanged(object sender, TextChangedEventArgs e)
    {
        string q = PrayerCitySearchBox.Text ?? "";
        PrayerCitySearchPlaceholder.Visibility = string.IsNullOrEmpty(q) ? Visibility.Visible : Visibility.Collapsed;
        RenderPrayerCityPickerList(q);
    }

    private void RenderPrayerCityPickerList(string query)
    {
        PrayerCitiesListPanel.Children.Clear();
        var cities = PrayerTimesService.SearchCities(query);
        string activeId = _settings.Current.PrayerCityId;

        if (cities.Count == 0)
        {
            var empty = new TextBlock
            {
                Text = "شهری پیدا نشد؛ می‌توانید مختصات دلخواه وارد کنید.",
                FontSize = 11,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(4, 10, 4, 10)
            };
            empty.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            PrayerCitiesListPanel.Children.Add(empty);
            return;
        }

        for (int i = 0; i < cities.Count; i++)
        {
            IranCityInfo c = cities[i];
            var btn = new Button
            {
                Style = (Style)FindResource("SoftPillButton"),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(8, 4.5, 8, 4.5),
                Margin = new Thickness(0, 0, 0, 3),
                Tag = string.Equals(c.Id, activeId, StringComparison.OrdinalIgnoreCase) ? "Active" : null
            };
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var nameTxt = new TextBlock { Text = c.Name, FontSize = 12, FontWeight = FontWeights.SemiBold };
            var provTxt = new TextBlock { Text = c.Province, FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
            provTxt.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");

            Grid.SetColumn(nameTxt, 0);
            Grid.SetColumn(provTxt, 1);
            row.Children.Add(nameTxt);
            row.Children.Add(provTxt);
            btn.Content = row;

            btn.Click += (_, _) =>
            {
                _settings.Current.PrayerCityId = c.Id;
                _isCityPickerOpen = false;
                PrayerCityDropdownPanel.Visibility = Visibility.Collapsed;
                SaveAndNotifySettings(rerenderCalendar: true);
                ShowMiniToast($"افق شرعی: {c.Name}");
            };
            PrayerCitiesListPanel.Children.Add(btn);
        }
    }

    private void OnCustomPrayerCoordsChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressInputEvents) return;
        string latRaw = PersianCalendarEngine.ToEnglishDigits((CustomLatBox.Text ?? "").Trim()).Replace(',', '.');
        string lonRaw = PersianCalendarEngine.ToEnglishDigits((CustomLonBox.Text ?? "").Trim()).Replace(',', '.');
        string utcRaw = PersianCalendarEngine.ToEnglishDigits((CustomUtcBox.Text ?? "").Trim()).Replace(',', '.');

        if (!double.TryParse(latRaw, NumberStyles.Float, CultureInfo.InvariantCulture, out double lat) || lat is < -66 or > 66 ||
            !double.TryParse(lonRaw, NumberStyles.Float, CultureInfo.InvariantCulture, out double lon) || lon is < -180 or > 180 ||
            !double.TryParse(utcRaw, NumberStyles.Float, CultureInfo.InvariantCulture, out double utc) || utc is < -12 or > 14)
        {
            CustomCoordsErrorText.Text = "مختصات نامعتبر است (عرض ۶۶±، طول ۱۸۰±، UTC بین ۱۲− تا ۱۴+).";
            CustomCoordsErrorText.Visibility = Visibility.Visible;
            return;
        }

        CustomCoordsErrorText.Visibility = Visibility.Collapsed;
        _settings.Current.CustomLatitude = lat;
        _settings.Current.CustomLongitude = lon;
        _settings.Current.CustomUtcOffsetHours = utc;
        _settings.Current.CustomCityName = string.IsNullOrWhiteSpace(CustomCityNameBox.Text) ? "مکان دلخواه" : CustomCityNameBox.Text.Trim();
        _settings.Save();
        RefreshLiveClock();
        if (_isSideOpen && !_isSearchOpen && !_isComposerOpen)
            PopulateSidePrayerCard(_selectedDate);
    }

    private void ShowMiniToast(string message)
    {
        ToastText.Text = message;
        AnimateOpacity(ToastBanner, 1, 140);
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    // ==================== COPY & TOAST ====================

    private void CopyToClipboardWithToast(string text, string label = "کپی شد")
    {
        try
        {
            Clipboard.SetText(text);
            ToastText.Text = $"{label}: {text}";
            AnimateOpacity(ToastBanner, 1, 140);
            _toastTimer.Stop();
            _toastTimer.Start();
        }
        catch { }
    }

    private static void AnimateOpacity(UIElement el, double to, int ms)
    {
        el.BeginAnimation(OpacityProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)));
    }

    private void OnCopyTodayClicked(object sender, RoutedEventArgs e)
    {
        DateOnly today = _clock.GetIranToday();
        ShamsiDate s = _calendar.ToShamsi(today);
        CopyToClipboardWithToast(_calendar.FormatShamsiNumeric(s), "کپی شد");
    }

    private void OnSideCopyShamsiNum(object sender, RoutedEventArgs e) =>
        CopyToClipboardWithToast(_calendar.FormatShamsiNumeric(_calendar.ToShamsi(_selectedDate)));

    private void OnSideCopyShamsiLong(object sender, RoutedEventArgs e) =>
        CopyToClipboardWithToast(_calendar.FormatShamsiShort(_calendar.ToShamsi(_selectedDate)));

    private void OnSideCopyGreg(object sender, RoutedEventArgs e) =>
        CopyToClipboardWithToast(_calendar.FormatGregorianNumeric(_selectedDate));

    private void OnSideCopyHijri(object sender, RoutedEventArgs e) =>
        CopyToClipboardWithToast(_calendar.FormatHijriLong(_calendar.ToHijri(_selectedDate, _settings.Current.HijriDayOffset)));

    // ==================== TAB 1: DATE CONVERTER ====================

    private void InitializeDefaultToolInputs(DateOnly today)
    {
        ShamsiDate s = _calendar.ToShamsi(today);
        _suppressInputEvents = true;

        // Converter defaults to today (Shamsi)
        _convSourceCal = 0;
        ConvYearBox.Text = PersianCalendarEngine.ToPersianDigits(s.Year);
        ConvMonthBox.Text = PersianCalendarEngine.ToPersianDigits(s.Month);
        ConvDayBox.Text = PersianCalendarEngine.ToPersianDigits(s.Day);

        // Age calculator default example (1375/01/01)
        AgeYearBox.Text = PersianCalendarEngine.ToPersianDigits(1375);
        AgeMonthBox.Text = PersianCalendarEngine.ToPersianDigits(1);
        AgeDayBox.Text = PersianCalendarEngine.ToPersianDigits(1);

        // Date diff default: Start of current Shamsi year -> Today
        DiffStartY.Text = PersianCalendarEngine.ToPersianDigits(s.Year);
        DiffStartM.Text = PersianCalendarEngine.ToPersianDigits(1);
        DiffStartD.Text = PersianCalendarEngine.ToPersianDigits(1);

        DiffEndY.Text = PersianCalendarEngine.ToPersianDigits(s.Year);
        DiffEndM.Text = PersianCalendarEngine.ToPersianDigits(s.Month);
        DiffEndD.Text = PersianCalendarEngine.ToPersianDigits(s.Day);

        _suppressInputEvents = false;
        UpdateConverterModeButtons();
        UpdateAgeDiffModeButtons();
        RecalculateConverter();
        RecalculateAge();
        RecalculateDateDiff();
    }

    private void UpdateConverterModeButtons()
    {
        ConvSrcShamsiBtn.Tag = _convSourceCal == 0 ? "Active" : null;
        ConvSrcGregBtn.Tag = _convSourceCal == 1 ? "Active" : null;
        ConvSrcHijriBtn.Tag = _convSourceCal == 2 ? "Active" : null;
    }

    private void SetConverterSource(int src)
    {
        _convSourceCal = src;
        UpdateConverterModeButtons();
        DateOnly anchor = _lastConvResult?.Gregorian ?? _clock.GetIranToday();
        FillConverterFieldsFromDate(anchor);
        RecalculateConverter();
    }

    private void FillConverterFieldsFromDate(DateOnly g)
    {
        _suppressInputEvents = true;
        if (_convSourceCal == 0)
        {
            ShamsiDate s = _calendar.ToShamsi(g);
            ConvYearBox.Text = PersianCalendarEngine.ToPersianDigits(s.Year);
            ConvMonthBox.Text = PersianCalendarEngine.ToPersianDigits(s.Month);
            ConvDayBox.Text = PersianCalendarEngine.ToPersianDigits(s.Day);
        }
        else if (_convSourceCal == 1)
        {
            ConvYearBox.Text = g.Year.ToString(CultureInfo.InvariantCulture);
            ConvMonthBox.Text = g.Month.ToString(CultureInfo.InvariantCulture);
            ConvDayBox.Text = g.Day.ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            HijriDate h = _calendar.ToHijri(g, _settings.Current.HijriDayOffset);
            ConvYearBox.Text = PersianCalendarEngine.ToPersianDigits(h.Year);
            ConvMonthBox.Text = PersianCalendarEngine.ToPersianDigits(h.Month);
            ConvDayBox.Text = PersianCalendarEngine.ToPersianDigits(h.Day);
        }
        _suppressInputEvents = false;
    }

    private void OnConvSrcShamsi(object sender, RoutedEventArgs e) => SetConverterSource(0);
    private void OnConvSrcGreg(object sender, RoutedEventArgs e) => SetConverterSource(1);
    private void OnConvSrcHijri(object sender, RoutedEventArgs e) => SetConverterSource(2);

    private void OnConvFillToday(object sender, RoutedEventArgs e)
    {
        FillConverterFieldsFromDate(_clock.GetIranToday());
        RecalculateConverter();
    }

    private void OnConverterInputChanged(object sender, TextChangedEventArgs e)
    {
        if (!_suppressInputEvents) RecalculateConverter();
    }

    private void RecalculateConverter()
    {
        if (!TryParseInt(ConvYearBox.Text, out int y) ||
            !TryParseInt(ConvMonthBox.Text, out int m) ||
            !TryParseInt(ConvDayBox.Text, out int d))
        {
            ConvStatusText.Text = "لطفاً سال، ماه و روز معتبر وارد کنید.";
            ConvStatusText.Visibility = Visibility.Visible;
            ConvResultsPanel.Opacity = 0.45;
            return;
        }

        DateOnly g;
        bool valid;
        if (_convSourceCal == 0)
        {
            valid = _calendar.TryFromShamsi(y, m, d, out g);
        }
        else if (_convSourceCal == 1)
        {
            valid = TryBuildGregorian(y, m, d, out g);
        }
        else
        {
            valid = _calendar.TryFromHijri(y, m, d, _settings.Current.HijriDayOffset, out g);
        }

        if (!valid)
        {
            ConvStatusText.Text = "تاریخ واردشده در این تقویم نامعتبر است.";
            ConvStatusText.Visibility = Visibility.Visible;
            ConvResultsPanel.Opacity = 0.45;
            return;
        }

        ConvStatusText.Text = "";
        ConvStatusText.Visibility = Visibility.Collapsed;
        ConvResultsPanel.Opacity = 1.0;

        DateConversionResult res = _calendar.ConvertFromGregorian(g, _settings.Current.HijriDayOffset);
        _lastConvResult = res;

        ConvOutShamsiLong.Text = res.ShamsiLong;
        ConvOutShamsiNum.Text = res.ShamsiNumeric;
        ConvOutGregLong.Text = $"{res.WeekdayEnglish}, {res.GregorianLong}";
        ConvOutGregNum.Text = res.GregorianNumeric;
        ConvOutHijriLong.Text = res.HijriLong;
        ConvOutHijriNum.Text = res.HijriNumeric;
        ConvMetaText.Text = PersianCalendarEngine.ToPersianDigits(
            $"فصل {res.SeasonName}  •  سال شمسی {(res.IsShamsiLeapYear ? "کبیسه است (366 روز)" : "عادی است (365 روز)")}");
    }

    private void OnCopyConvShamsi(object sender, RoutedEventArgs e)
    {
        if (_lastConvResult is not null) CopyToClipboardWithToast(_lastConvResult.ShamsiNumeric);
    }

    private void OnCopyConvGreg(object sender, RoutedEventArgs e)
    {
        if (_lastConvResult is not null) CopyToClipboardWithToast(_lastConvResult.GregorianNumeric);
    }

    private void OnCopyConvHijri(object sender, RoutedEventArgs e)
    {
        if (_lastConvResult is not null) CopyToClipboardWithToast(_lastConvResult.HijriLong);
    }

    // ==================== TAB 2: AGE & DATE DIFFERENCE ====================

    private void UpdateAgeDiffModeButtons()
    {
        AgeCalcPanel.Visibility = _ageDiffIsAgeMode ? Visibility.Visible : Visibility.Collapsed;
        DateDiffPanel.Visibility = !_ageDiffIsAgeMode ? Visibility.Visible : Visibility.Collapsed;

        CalcCalShamsiBtn.Tag = _calcInputIsShamsi ? "Active" : null;
        CalcCalGregBtn.Tag = !_calcInputIsShamsi ? "Active" : null;
    }

    private void OnCalcCalShamsi(object sender, RoutedEventArgs e)
    {
        if (_calcInputIsShamsi) return;
        ConvertAgeDiffInputsToCalendar(toShamsi: true);
    }

    private void OnCalcCalGreg(object sender, RoutedEventArgs e)
    {
        if (!_calcInputIsShamsi) return;
        ConvertAgeDiffInputsToCalendar(toShamsi: false);
    }

    private void ConvertAgeDiffInputsToCalendar(bool toShamsi)
    {
        bool hadAge = TryReadInputDate(AgeYearBox, AgeMonthBox, AgeDayBox, _calcInputIsShamsi, out DateOnly ageD);
        bool hadS = TryReadInputDate(DiffStartY, DiffStartM, DiffStartD, _calcInputIsShamsi, out DateOnly startD);
        bool hadE = TryReadInputDate(DiffEndY, DiffEndM, DiffEndD, _calcInputIsShamsi, out DateOnly endD);

        _calcInputIsShamsi = toShamsi;
        UpdateAgeDiffModeButtons();

        _suppressInputEvents = true;
        if (hadAge) WriteDateToInputs(ageD, AgeYearBox, AgeMonthBox, AgeDayBox, toShamsi);
        if (hadS) WriteDateToInputs(startD, DiffStartY, DiffStartM, DiffStartD, toShamsi);
        if (hadE) WriteDateToInputs(endD, DiffEndY, DiffEndM, DiffEndD, toShamsi);
        _suppressInputEvents = false;

        RecalculateAge();
        RecalculateDateDiff();
    }

    private void OnAgeInputChanged(object sender, TextChangedEventArgs e)
    {
        if (!_suppressInputEvents) RecalculateAge();
    }

    private void RecalculateAge()
    {
        if (!TryReadInputDate(AgeYearBox, AgeMonthBox, AgeDayBox, _calcInputIsShamsi, out DateOnly birth))
        {
            AgeErrorText.Text = "تاریخ تولد معتبر وارد کنید.";
            AgeErrorText.Visibility = Visibility.Visible;
            AgeResultPanel.Opacity = 0.4;
            return;
        }

        DateOnly today = _clock.GetIranToday();
        if (birth > today)
        {
            AgeErrorText.Text = "تاریخ تولد نمی‌تواند در آینده باشد.";
            AgeErrorText.Visibility = Visibility.Visible;
            AgeResultPanel.Opacity = 0.4;
            return;
        }

        AgeErrorText.Text = "";
        AgeErrorText.Visibility = Visibility.Collapsed;
        AgeResultPanel.Opacity = 1.0;

        AgeResult r = _calendar.CalculateAge(birth, today);
        AgeHeroText.Text =
            $"{PersianCalendarEngine.ToPersianDigits(r.Years)} سال و {PersianCalendarEngine.ToPersianDigits(r.Months)} ماه و {PersianCalendarEngine.ToPersianDigits(r.Days)} روز";
        AgeTotalDaysText.Text = PersianCalendarEngine.ToPersianDigits(r.TotalDays.ToString("N0", CultureInfo.InvariantCulture));
        AgeTotalMonthsText.Text = PersianCalendarEngine.ToPersianDigits(r.TotalMonths.ToString("N0", CultureInfo.InvariantCulture));
        AgeNextBdayDaysText.Text = PersianCalendarEngine.ToPersianDigits(r.DaysUntilNextBirthday);
        AgeBirthWeekdayText.Text = r.BirthWeekdayPersian;
        AgeNextBdayFullText.Text = $"{r.NextBirthdayWeekdayPersian}، {r.NextBirthdayShamsi}";
        AgeZodiacText.Text = $"{r.BirthSeason}  •  {r.PersianZodiac}";
    }

    private void OnDiffInputChanged(object sender, TextChangedEventArgs e)
    {
        if (!_suppressInputEvents) RecalculateDateDiff();
    }

    private void OnDiffStartToday(object sender, RoutedEventArgs e)
    {
        _suppressInputEvents = true;
        WriteDateToInputs(_clock.GetIranToday(), DiffStartY, DiffStartM, DiffStartD, _calcInputIsShamsi);
        _suppressInputEvents = false;
        RecalculateDateDiff();
    }

    private void OnDiffEndToday(object sender, RoutedEventArgs e)
    {
        _suppressInputEvents = true;
        WriteDateToInputs(_clock.GetIranToday(), DiffEndY, DiffEndM, DiffEndD, _calcInputIsShamsi);
        _suppressInputEvents = false;
        RecalculateDateDiff();
    }

    private void RecalculateDateDiff()
    {
        bool okS = TryReadInputDate(DiffStartY, DiffStartM, DiffStartD, _calcInputIsShamsi, out DateOnly start);
        bool okE = TryReadInputDate(DiffEndY, DiffEndM, DiffEndD, _calcInputIsShamsi, out DateOnly end);

        if (!okS || !okE)
        {
            DiffErrorText.Text = "هر دو تاریخ باید معتبر باشند.";
            DiffErrorText.Visibility = Visibility.Visible;
            DiffResultPanel.Opacity = 0.4;
            return;
        }

        DiffErrorText.Text = "";
        DiffErrorText.Visibility = Visibility.Collapsed;
        DiffResultPanel.Opacity = 1.0;

        DateDiffResult r = _calendar.CalculateDifference(start, end, _events, _settings.Current.HijriDayOffset);
        string dir = r.IsReversed ? " (معکوس)" : "";
        DiffHeroText.Text =
            $"{PersianCalendarEngine.ToPersianDigits(r.Years)} سال، {PersianCalendarEngine.ToPersianDigits(r.Months)} ماه و {PersianCalendarEngine.ToPersianDigits(r.Days)} روز{dir}";
        DiffTotalDaysText.Text = $"{PersianCalendarEngine.ToPersianDigits(r.TotalDays.ToString("N0", CultureInfo.InvariantCulture))} روز";
        DiffWeeksText.Text = $"{PersianCalendarEngine.ToPersianDigits(r.Weeks)} هفته و {PersianCalendarEngine.ToPersianDigits(r.RemainderDays)} روز";
        int totalOff = r.FridaysCount + r.OfficialHolidaysCount;
        DiffHolidaysText.Text = $"{PersianCalendarEngine.ToPersianDigits(totalOff)} روز ({PersianCalendarEngine.ToPersianDigits(r.FridaysCount)} جمعه)";
        DiffWorkDaysText.Text = $"{PersianCalendarEngine.ToPersianDigits(r.WorkingDaysEstimate.ToString("N0", CultureInfo.InvariantCulture))} روز";
    }

    private bool TryReadInputDate(TextBox yBox, TextBox mBox, TextBox dBox, bool isShamsi, out DateOnly date)
    {
        date = default;
        if (!TryParseInt(yBox.Text, out int y) || !TryParseInt(mBox.Text, out int m) || !TryParseInt(dBox.Text, out int d))
            return false;
        return isShamsi ? _calendar.TryFromShamsi(y, m, d, out date) : TryBuildGregorian(y, m, d, out date);
    }

    private void WriteDateToInputs(DateOnly date, TextBox yBox, TextBox mBox, TextBox dBox, bool asShamsi)
    {
        if (asShamsi)
        {
            ShamsiDate s = _calendar.ToShamsi(date);
            yBox.Text = PersianCalendarEngine.ToPersianDigits(s.Year);
            mBox.Text = PersianCalendarEngine.ToPersianDigits(s.Month);
            dBox.Text = PersianCalendarEngine.ToPersianDigits(s.Day);
        }
        else
        {
            yBox.Text = date.Year.ToString(CultureInfo.InvariantCulture);
            mBox.Text = date.Month.ToString(CultureInfo.InvariantCulture);
            dBox.Text = date.Day.ToString(CultureInfo.InvariantCulture);
        }
    }

    private static bool TryParseInt(string text, out int value)
    {
        string clean = PersianCalendarEngine.ToEnglishDigits(text.Trim());
        return int.TryParse(clean, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryBuildGregorian(int y, int m, int d, out DateOnly result)
    {
        result = default;
        if (y is < 1 or > 9999 || m is < 1 or > 12) return false;
        if (d < 1 || d > DateTime.DaysInMonth(y, m)) return false;
        result = new DateOnly(y, m, d);
        return true;
    }

    // ==================== TAB 3: SETTINGS & HOTKEY RECORDER ====================

    public void SyncSettingsControls()
    {
        AppSettings s = _settings.Current;

        ThemeAutoBtn.Tag = s.ThemeMode == WinGahThemeMode.AutoSeason ? "Active" : null;
        ThemeGlassBtn.Tag = s.ThemeMode == WinGahThemeMode.WindowsGlass ? "Active" : null;
        ThemeSpringBtn.Tag = s.ThemeMode == WinGahThemeMode.Spring ? "Active" : null;
        ThemeSummerBtn.Tag = s.ThemeMode == WinGahThemeMode.Summer ? "Active" : null;
        ThemeAutumnBtn.Tag = s.ThemeMode == WinGahThemeMode.Autumn ? "Active" : null;
        ThemeWinterBtn.Tag = s.ThemeMode == WinGahThemeMode.Winter ? "Active" : null;

        AppearSysBtn.Tag = s.BaseAppearance == BaseAppearance.System ? "Active" : null;
        AppearDarkBtn.Tag = s.BaseAppearance == BaseAppearance.Dark ? "Active" : null;
        AppearLightBtn.Tag = s.BaseAppearance == BaseAppearance.Light ? "Active" : null;

        DigitsPersianBtn.Tag = s.UsePersianDigits ? "Active" : null;
        DigitsLatinBtn.Tag = !s.UsePersianDigits ? "Active" : null;

        Clock24Btn.Tag = s.Use24HourClock ? "Active" : null;
        Clock12Btn.Tag = !s.Use24HourClock ? "Active" : null;
        Clock24Btn.Content = PersianCalendarEngine.ToPersianDigits("24 ساعته");
        Clock12Btn.Content = PersianCalendarEngine.ToPersianDigits("12 ساعته");

        PresetTime09Btn.Content = PersianCalendarEngine.ToPersianDigits("09:00");
        PresetTime12Btn.Content = PersianCalendarEngine.ToPersianDigits("12:00");
        PresetTime18Btn.Content = PersianCalendarEngine.ToPersianDigits("18:00");
        PresetTime21Btn.Content = PersianCalendarEngine.ToPersianDigits("21:00");
        QuickDnd1hBtn.Content = PersianCalendarEngine.ToPersianDigits("1 ساعت");
        QuickDndMorningBtn.Content = $"تا {PersianCalendarEngine.FormatClockTime(8, 0)}";

        EffectsToggle.IsChecked = s.EnableSeasonalEffects;
        TaskbarWidgetToggle.IsChecked = s.ShowTaskbarWidget;
        TaskbarSecondsToggle.IsChecked = s.ShowSecondsOnTaskbar;

        DateOnly today = _clock.GetIranToday();
        ShamsiDate todayShamsi = _calendar.ToShamsi(today);
        FmtNumericBtn.Content = _calendar.FormatTaskbarDate(today, todayShamsi, TaskbarDateFormat.NumericSlash);
        FmtShortBtn.Content = _calendar.FormatTaskbarDate(today, todayShamsi, TaskbarDateFormat.ShortPersian);
        FmtWeekdayBtn.Content = _calendar.FormatTaskbarDate(today, todayShamsi, TaskbarDateFormat.WeekdayAndShort);
        FmtNumericBtn.Tag = s.TaskbarDateFormat == TaskbarDateFormat.NumericSlash ? "Active" : null;
        FmtShortBtn.Tag = s.TaskbarDateFormat == TaskbarDateFormat.ShortPersian ? "Active" : null;
        FmtWeekdayBtn.Tag = s.TaskbarDateFormat == TaskbarDateFormat.WeekdayAndShort ? "Active" : null;
        TaskbarOffsetText.Text = $"{PersianCalendarEngine.ToPersianDigits(s.TaskbarHorizontalOffset)} پیکسل";

        HotkeyEnabledToggle.IsChecked = s.HotkeyEnabled;
        HotkeyCurrentText.Text = s.HotkeyEnabled
            ? GlobalHotkeyService.FormatShortcut(s.HotkeyModifiers, s.HotkeyVirtualKey)
            : "غیرفعال";

        StartupToggle.IsChecked = s.StartWithWindows;
        AncientEventsToggle.IsChecked = s.ShowAncientEvents;
        IntlEventsToggle.IsChecked = s.ShowInternationalEvents;
        ReminderSoundToggle.IsChecked = s.EnableReminderSound;
        AutoUpdateToggle.IsChecked = s.AutoCheckUpdates;
        SyncPrayerSettingsControls();
        SyncQuietHoursControls();

        FooterVersionText.Text = $"وین‌گاه {PersianCalendarEngine.ToPersianDigits(_updates.CurrentVersionDisplay)}";
        UpdateCurrentVersionText.Text = $"نسخه فعلی: {PersianCalendarEngine.ToPersianDigits(_updates.CurrentVersionDisplay)}";
        RefreshUpdateControls(_updates.AvailableUpdate ?? _pendingUpdate);

        string sign = s.HijriDayOffset > 0 ? "+" : (s.HijriDayOffset < 0 ? "−" : "");
        HijriOffsetText.Text = string.IsNullOrEmpty(sign)
            ? $"{PersianCalendarEngine.ToPersianDigits(0)} روز"
            : $"\u202A\u200E{sign}{PersianCalendarEngine.ToPersianDigits(Math.Abs(s.HijriDayOffset))}\u200E\u202C روز";
    }

    private void SaveAndNotifySettings(bool rerenderCalendar = false)
    {
        _settings.Save();
        SyncSettingsControls();
        SettingsChanged?.Invoke();
        ApplySeasonalEffectConfig();
        if (rerenderCalendar)
        {
            RefreshLiveClock();
            RenderMonthGrid();
            if (_isSideOpen) PopulateSideCard(_selectedDate);
        }
    }

    private void OnSelectThemeAuto(object s, RoutedEventArgs e) { _settings.Current.ThemeMode = WinGahThemeMode.AutoSeason; SaveAndNotifySettings(); }
    private void OnSelectThemeGlass(object s, RoutedEventArgs e) { _settings.Current.ThemeMode = WinGahThemeMode.WindowsGlass; SaveAndNotifySettings(); }
    private void OnSelectThemeSpring(object s, RoutedEventArgs e) { _settings.Current.ThemeMode = WinGahThemeMode.Spring; SaveAndNotifySettings(); }
    private void OnSelectThemeSummer(object s, RoutedEventArgs e) { _settings.Current.ThemeMode = WinGahThemeMode.Summer; SaveAndNotifySettings(); }
    private void OnSelectThemeAutumn(object s, RoutedEventArgs e) { _settings.Current.ThemeMode = WinGahThemeMode.Autumn; SaveAndNotifySettings(); }
    private void OnSelectThemeWinter(object s, RoutedEventArgs e) { _settings.Current.ThemeMode = WinGahThemeMode.Winter; SaveAndNotifySettings(); }

    private void OnSelectAppearSystem(object s, RoutedEventArgs e) { _settings.Current.BaseAppearance = BaseAppearance.System; SaveAndNotifySettings(); }
    private void OnSelectAppearDark(object s, RoutedEventArgs e) { _settings.Current.BaseAppearance = BaseAppearance.Dark; SaveAndNotifySettings(); }
    private void OnSelectAppearLight(object s, RoutedEventArgs e) { _settings.Current.BaseAppearance = BaseAppearance.Light; SaveAndNotifySettings(); }

    private void OnSelectDigitsPersian(object s, RoutedEventArgs e) => ApplyDigitStyleSetting(usePersian: true);
    private void OnSelectDigitsLatin(object s, RoutedEventArgs e) => ApplyDigitStyleSetting(usePersian: false);

    private void ApplyDigitStyleSetting(bool usePersian)
    {
        _settings.Current.UsePersianDigits = usePersian;
        PersianCalendarEngine.UsePersianDigits = usePersian;
        SaveAndNotifySettings(rerenderCalendar: true);
        RecalculateConverter();
        RecalculateAge();
        RecalculateDateDiff();
        RefreshDndVisuals();
        RenderAllNotesTab();
        if (_isSideOpen && _isSearchOpen)
            RunSearch();
    }

    private void OnSelectClock24(object s, RoutedEventArgs e) => ApplyClockFormatSetting(use24Hour: true);
    private void OnSelectClock12(object s, RoutedEventArgs e) => ApplyClockFormatSetting(use24Hour: false);

    private void ApplyClockFormatSetting(bool use24Hour)
    {
        _settings.Current.Use24HourClock = use24Hour;
        PersianCalendarEngine.Use24HourClock = use24Hour;
        SaveAndNotifySettings(rerenderCalendar: true);
        RefreshDndVisuals();
        RenderAllNotesTab();
        if (_isSideOpen && _isSearchOpen)
            RunSearch();
    }

    private void OnSelectFmtNumeric(object s, RoutedEventArgs e) { _settings.Current.TaskbarDateFormat = TaskbarDateFormat.NumericSlash; SaveAndNotifySettings(); }
    private void OnSelectFmtShort(object s, RoutedEventArgs e) { _settings.Current.TaskbarDateFormat = TaskbarDateFormat.ShortPersian; SaveAndNotifySettings(); }
    private void OnSelectFmtWeekday(object s, RoutedEventArgs e) { _settings.Current.TaskbarDateFormat = TaskbarDateFormat.WeekdayAndShort; SaveAndNotifySettings(); }

    private void OnOffsetMinus(object s, RoutedEventArgs e)
    {
        _settings.Current.TaskbarHorizontalOffset = Math.Max(0, _settings.Current.TaskbarHorizontalOffset - 4);
        SaveAndNotifySettings();
    }

    private void OnOffsetPlus(object s, RoutedEventArgs e)
    {
        _settings.Current.TaskbarHorizontalOffset = Math.Min(160, _settings.Current.TaskbarHorizontalOffset + 4);
        SaveAndNotifySettings();
    }

    private void OnHijriMinus(object s, RoutedEventArgs e)
    {
        _settings.Current.HijriDayOffset = Math.Max(-2, _settings.Current.HijriDayOffset - 1);
        SaveAndNotifySettings(rerenderCalendar: true);
    }

    private void OnHijriPlus(object s, RoutedEventArgs e)
    {
        _settings.Current.HijriDayOffset = Math.Min(2, _settings.Current.HijriDayOffset + 1);
        SaveAndNotifySettings(rerenderCalendar: true);
    }

    private void OnSettingToggled(object sender, RoutedEventArgs e)
    {
        AppSettings s = _settings.Current;
        s.EnableSeasonalEffects = EffectsToggle.IsChecked == true;
        s.ShowTaskbarWidget = TaskbarWidgetToggle.IsChecked == true;
        s.ShowSecondsOnTaskbar = TaskbarSecondsToggle.IsChecked == true;
        s.ShowAncientEvents = AncientEventsToggle.IsChecked == true;
        s.ShowInternationalEvents = IntlEventsToggle.IsChecked == true;
        s.EnableReminderSound = ReminderSoundToggle.IsChecked == true;
        s.AutoRespectWindowsDnd = AutoWindowsDndToggle.IsChecked == true;
        s.AutoCheckUpdates = AutoUpdateToggle.IsChecked == true;

        bool newHotkeyEnabled = HotkeyEnabledToggle.IsChecked == true;
        if (newHotkeyEnabled != s.HotkeyEnabled)
        {
            s.HotkeyEnabled = newHotkeyEnabled;
            var res = _hotkey.TryApply(s.HotkeyEnabled, s.HotkeyModifiers, s.HotkeyVirtualKey);
            HotkeyStatusText.Text = res.Message;
            HotkeyStatusText.SetResourceReference(TextBlock.ForegroundProperty, res.Success ? "AccentBrush" : "HolidayTextBrush");
        }

        SaveAndNotifySettings(rerenderCalendar: true);
    }

    private void OnStartupToggled(object sender, RoutedEventArgs e)
    {
        bool want = StartupToggle.IsChecked == true;
        bool ok = _settings.SetStartWithWindows(want);
        if (!ok)
        {
            StartupToggle.IsChecked = _settings.Current.StartWithWindows;
        }
        SettingsChanged?.Invoke();
    }

    private void OnRecordHotkeyClicked(object sender, RoutedEventArgs e)
    {
        _isRecordingHotkey = !_isRecordingHotkey;
        UpdateRecordingVisual();
    }

    private void UpdateRecordingVisual()
    {
        if (_isRecordingHotkey)
        {
            RecordHotkeyBtn.Content = "لغو";
            RecordHotkeyBtn.Tag = "Active";
            HotkeyDisplayPill.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
            HotkeyCurrentText.Text = "کلیدها را بزنید...";
            HotkeyStatusText.Text = "یک ترکیب ایمن مثل Ctrl + Alt + G فشار دهید (Esc برای لغو).";
            HotkeyStatusText.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        }
        else
        {
            RecordHotkeyBtn.Content = "تغییر";
            RecordHotkeyBtn.Tag = null;
            HotkeyDisplayPill.SetResourceReference(Border.BorderBrushProperty, "SubtleBorderBrush");
            HotkeyCurrentText.Text = _settings.Current.HotkeyEnabled
                ? GlobalHotkeyService.FormatShortcut(_settings.Current.HotkeyModifiers, _settings.Current.HotkeyVirtualKey)
                : "غیرفعال";
        }
    }

    private void OnResetHotkeyClicked(object sender, RoutedEventArgs e)
    {
        _isRecordingHotkey = false;
        _settings.Current.HotkeyEnabled = true;
        var res = _hotkey.TryApply(true, NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT, 0x47);
        if (res.Success)
        {
            _settings.Current.HotkeyModifiers = _hotkey.CurrentModifiers;
            _settings.Current.HotkeyVirtualKey = _hotkey.CurrentVirtualKey;
            _settings.Save();
        }
        HotkeyStatusText.Text = res.Message;
        HotkeyStatusText.SetResourceReference(TextBlock.ForegroundProperty, res.Success ? "AccentBrush" : "HolidayTextBrush");
        SyncSettingsControls();
        UpdateRecordingVisual();
    }

    public void NotifyUpdateAvailable(UpdateReleaseInfo? release)
    {
        _pendingUpdate = release;
        RefreshUpdateControls(release);
    }

    private void RefreshUpdateControls(UpdateReleaseInfo? release)
    {
        if (release is not null)
        {
            string verFa = PersianCalendarEngine.ToPersianDigits(release.TagName.TrimStart('v', 'V'));
            NavSettingsBadgeDot.Visibility = Visibility.Visible;
            InstallUpdateBtn.Visibility = Visibility.Visible;
            InstallUpdateBtn.Content = string.IsNullOrWhiteSpace(release.AssetDownloadUrl)
                ? $"مشاهده نسخه جدید {verFa}"
                : $"آپدیت خودکار به نسخه {verFa}";
            UpdateStatusText.Text = $"نسخه جدید {verFa} روی گیت‌هاب آماده است!";
            UpdateStatusText.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        }
        else
        {
            NavSettingsBadgeDot.Visibility = Visibility.Collapsed;
            InstallUpdateBtn.Visibility = Visibility.Collapsed;
        }
    }

    private async void OnCheckUpdateClicked(object sender, RoutedEventArgs e)
    {
        CheckUpdateBtn.IsEnabled = false;
        CheckUpdateBtn.Content = "در حال بررسی...";
        UpdateStatusText.Text = "در حال بررسی آخرین نسخه در گیت‌هاب...";
        UpdateStatusText.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");

        UpdateCheckResult result = await _updates.CheckForUpdateAsync();

        CheckUpdateBtn.IsEnabled = true;
        CheckUpdateBtn.Content = "بررسی آپدیت";
        UpdateStatusText.Text = result.StatusMessage;

        if (result.UpdateAvailable && result.Release is not null)
        {
            _pendingUpdate = result.Release;
            RefreshUpdateControls(result.Release);
        }
        else
        {
            _pendingUpdate = null;
            RefreshUpdateControls(null);
            UpdateStatusText.SetResourceReference(
                TextBlock.ForegroundProperty,
                result.Success ? "AccentBrush" : "HolidayTextBrush");
        }
    }

    private async void OnInstallUpdateClicked(object sender, RoutedEventArgs e)
    {
        UpdateReleaseInfo? release = _updates.AvailableUpdate ?? _pendingUpdate;
        if (release is null) return;

        if (UpdateInstallRequested is null)
        {
            UpdateService.OpenUrl(release.ReleaseUrl);
            return;
        }

        CheckUpdateBtn.IsEnabled = false;
        InstallUpdateBtn.IsEnabled = false;
        SettingsUpdateProgressPanel.Visibility = Visibility.Visible;
        SettingsUpdateProgressBar.Width = 0;
        UpdateStatusText.Text = $"در حال دانلود نسخه جدید... {PersianCalendarEngine.ToPersianDigits(0)}٪";
        UpdateStatusText.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");

        double maxW = Math.Max(140, SettingsUpdateProgressPanel.ActualWidth > 40 ? SettingsUpdateProgressPanel.ActualWidth : 300);
        var progress = new Progress<double>(pct =>
        {
            int p = (int)Math.Round(pct);
            UpdateStatusText.Text = $"در حال دانلود نسخه جدید... {PersianCalendarEngine.ToPersianDigits(p)}٪";
            SettingsUpdateProgressBar.Width = maxW * (pct / 100.0);
        });

        UpdateApplyResult result = await UpdateInstallRequested.Invoke(release, progress);
        UpdateStatusText.Text = result.Message;

        if (!result.StartedRestart)
        {
            SettingsUpdateProgressPanel.Visibility = Visibility.Collapsed;
            CheckUpdateBtn.IsEnabled = true;
            InstallUpdateBtn.IsEnabled = true;
            UpdateStatusText.SetResourceReference(TextBlock.ForegroundProperty, "HolidayTextBrush");
        }
    }

    private void OnOpenTelegramClicked(object sender, RoutedEventArgs e)
    {
        OpenExternalUrl("https://t.me/SirLotfi");
    }

    private void OnOpenGitHubClicked(object sender, RoutedEventArgs e)
    {
        OpenExternalUrl("https://github.com/MohammadHosseinLotfi/WinGah");
    }

    private static void OpenExternalUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url)
            {
                UseShellExecute = true
            });
        }
        catch { }
    }

    private void OnExitAppClicked(object sender, RoutedEventArgs e)
    {
        ExitRequested?.Invoke();
    }

    // ==================== KEYBOARD HANDLING ====================

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_isRecordingHotkey)
        {
            e.Handled = true;
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;

            if (key == Key.Escape)
            {
                _isRecordingHotkey = false;
                UpdateRecordingVisual();
                return;
            }

            // Ignore bare modifier presses while user holds them down
            if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
                or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
            {
                return;
            }

            uint mods = GlobalHotkeyService.ToWin32Modifiers(Keyboard.Modifiers);
            uint vk = (uint)KeyInterop.VirtualKeyFromKey(key);

            HotkeyRegistrationResult result = _hotkey.TryApply(true, mods, vk);
            _isRecordingHotkey = false;

            if (result.Success)
            {
                _settings.Current.HotkeyEnabled = true;
                _settings.Current.HotkeyModifiers = _hotkey.CurrentModifiers;
                _settings.Current.HotkeyVirtualKey = _hotkey.CurrentVirtualKey;
                _settings.Save();
            }

            HotkeyStatusText.Text = result.Message;
            HotkeyStatusText.SetResourceReference(TextBlock.ForegroundProperty, result.Success ? "AccentBrush" : "HolidayTextBrush");
            SyncSettingsControls();
            UpdateRecordingVisual();
            return;
        }

        if (e.Key == Key.F && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            if (_activeTab != 0) SwitchTab(0);
            ShowSideSearch();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape)
        {
            if (_isComposerOpen)
            {
                OnComposerCancelClicked(this, new RoutedEventArgs());
            }
            else if (_isSearchOpen)
            {
                HideSideCard();
                RenderMonthGrid();
            }
            else if (_isMonthPickerOpen)
            {
                ToggleMonthPicker(false);
            }
            else if (_isSideOpen)
            {
                HideSideCard();
                RenderMonthGrid();
            }
            else
            {
                CloseFlyout();
            }
            e.Handled = true;
            return;
        }

        // Calendar quick keyboard navigation when not typing in a TextBox
        if (_activeTab == 0 && Keyboard.FocusedElement is not TextBox && !_isMonthPickerOpen)
        {
            switch (e.Key)
            {
                case Key.Left:
                    NavigateSelectedDay(1); // RTL: Left arrow moves forward 1 day
                    e.Handled = true;
                    break;
                case Key.Right:
                    NavigateSelectedDay(-1);
                    e.Handled = true;
                    break;
                case Key.Down:
                    NavigateSelectedDay(7);
                    e.Handled = true;
                    break;
                case Key.Up:
                    NavigateSelectedDay(-7);
                    e.Handled = true;
                    break;
                case Key.Home:
                case Key.T:
                    OnGoTodayClicked(this, new RoutedEventArgs());
                    e.Handled = true;
                    break;
            }
        }
    }

    private void NavigateSelectedDay(int deltaDays)
    {
        _selectedDate = _selectedDate.AddDays(deltaDays);
        ShamsiDate s = _calendar.ToShamsi(_selectedDate);
        _viewYear = s.Year;
        _viewMonth = s.Month;
        ShowSideCard(_selectedDate);
        RenderMonthGrid();
    }
}
