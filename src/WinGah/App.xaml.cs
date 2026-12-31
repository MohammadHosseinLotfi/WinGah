using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using WinGah.Interop;
using WinGah.Models;
using WinGah.Services;
using WinGah.Views;

namespace WinGah;

public partial class App : Application
{
    private const string MutexName = "WinGah_SingleInstance_Mutex_v1";
    private const string ActivateEventName = "WinGah_Activate_Event_v1";

    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _activateEvent;
    private CancellationTokenSource? _ipcCts;

    private SettingsService _settings = null!;
    private IranClockService _clock = null!;
    private PersianCalendarEngine _calendar = null!;
    private EventsRepository _events = null!;
    private NotesRepository _notes = null!;
    private ThemeService _themes = null!;
    private GlobalHotkeyService _hotkey = null!;
    private TrayIconService _tray = null!;
    private TaskbarPositionService _taskbarPos = null!;
    private UpdateService _updates = null!;
    private SearchService _search = null!;
    private QuietModeService _quietMode = null!;
    private PrayerTimesService _prayers = null!;

    private readonly Queue<(DateNoteItem Note, ShamsiDate Date)> _pendingReminderToasts = new();
    private readonly Queue<(DueAdhanAlert Alert, ShamsiDate Date)> _pendingAdhanToasts = new();
    private bool _isReminderToastShowing;

    private TaskbarClockWindow _taskbarWindow = null!;
    private CalendarFlyoutWindow? _flyoutWindow;
    private TrayMenuWindow? _trayMenu;
    private ReminderToastWindow? _reminderToast;
    private UpdateToastWindow? _updateToast;
    private UpdateReleaseInfo? _pendingUpdateRelease;

    private DispatcherTimer _tickTimer = null!;
    private DispatcherTimer _updateCheckTimer = null!;
    private NativeMethods.WinEventDelegate? _winEventDelegate;
    private IntPtr _fgHook = IntPtr.Zero;
    private IntPtr _captureHook = IntPtr.Zero;
    private IntPtr _locationHook = IntPtr.Zero;
    private bool _zOrderSyncQueued;

    private bool _lastTaskbarLightTheme;
    private bool _lastAppsLightTheme;
    private int _lastSeasonMonth = -1;
    private TaskbarPlacement _lastPlacement;
    private double _lastFullHorizontalWidthDip = 88;
    private double _lastInlineFullWidthDip = 148;

    // Zero-allocation idle tick caches (avoid rebuilding unchanged date/tooltip strings every 1s)
    private DateOnly _cachedTickDate;
    private ShamsiDate _cachedTickShamsi;
    private string _cachedLongDate = "";
    private TaskbarDateFormat _cachedDateFormat = (TaskbarDateFormat)(-1);
    private string _cachedTaskbarDateText = "";
    private string _cachedCompactDateText = "";
    private int _cachedTipHour = -1;
    private int _cachedTipMinute = -1;
    private string _cachedTooltip = "";
    private int _cachedClockHour = -1;
    private int _cachedClockMinute = -1;
    private int _cachedClockSecond = -1;
    private bool _cachedClockShowSeconds;
    private bool _cachedClockCompact;
    private bool _cachedClockUse24Hour = true;
    private bool _cachedClockIncludePeriod = true;
    private DateOnly _cachedClockDate;
    private TaskbarDateFormat _cachedClockDateFormat = (TaskbarDateFormat)(-1);

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Single-instance check: if WinGah is already running, pop open its calendar!
        _singleInstanceMutex = new Mutex(true, MutexName, out bool createdNew);
        if (!createdNew)
        {
            try
            {
                using var ev = EventWaitHandle.OpenExisting(ActivateEventName);
                ev.Set();
            }
            catch { }
            Shutdown();
            return;
        }

        _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
        StartSingleInstanceListener();

        // Initialize core services
        _settings = new SettingsService();
        PersianCalendarEngine.UsePersianDigits = _settings.Current.UsePersianDigits;
        PersianCalendarEngine.Use24HourClock = _settings.Current.Use24HourClock;
        _clock = new IranClockService();
        _calendar = new PersianCalendarEngine();
        _events = new EventsRepository(_calendar);
        _notes = new NotesRepository();
        _themes = new ThemeService();
        _hotkey = new GlobalHotkeyService();
        _tray = new TrayIconService();
        _taskbarPos = new TaskbarPositionService();
        _updates = new UpdateService();
        _search = new SearchService(_calendar, _events, _notes);
        _quietMode = new QuietModeService();
        _prayers = new PrayerTimesService();

        // Apply initial theme
        DateOnly today = _clock.GetIranToday();
        ShamsiDate todayShamsi = _calendar.ToShamsi(today);
        _lastSeasonMonth = todayShamsi.Month;
        _lastTaskbarLightTheme = SettingsService.IsWindowsTaskbarLightTheme();
        _lastAppsLightTheme = SettingsService.IsWindowsAppsLightTheme();
        _themes.ApplyTheme(_settings.Current, todayShamsi.Month);

        // Register global hotkey with safe conflict fallback
        var hkResult = _hotkey.RegisterWithSafeFallback(
            _settings.Current.HotkeyEnabled,
            _settings.Current.HotkeyModifiers,
            _settings.Current.HotkeyVirtualKey);
        if (hkResult.Registered)
        {
            _settings.Current.HotkeyModifiers = hkResult.Mods;
            _settings.Current.HotkeyVirtualKey = hkResult.Vk;
            _settings.Save();
        }
        _hotkey.HotkeyPressed += () => Dispatcher.Invoke(() => ToggleFlyout(0));

        // Create ONLY the lightweight taskbar clock at boot; all secondary windows
        // (Flyout, TrayMenu, ReminderToast, UpdateToast) are lazily constructed on first use
        // to minimize startup time and idle RAM on low-end PCs.
        _taskbarWindow = new TaskbarClockWindow();

        // Wire taskbar & tray interactions
        _taskbarWindow.Clicked += () => ToggleFlyout(0);
        _taskbarWindow.RightClicked += OpenTrayMenuAt;
        _taskbarWindow.SizeChanged += (_, _) => SyncTaskbarWidgetPlacement();
        _taskbarWindow.DpiChanged += (_, _) =>
        {
            _taskbarPos.InvalidateObstacleCache();
            Dispatcher.BeginInvoke(SyncTaskbarWidgetPlacement);
        };

        _tray.LeftClicked += () => ToggleFlyout(0);
        _tray.RightClicked += OpenTrayMenuAt;
        _tray.TaskbarRecreated += () => Dispatcher.Invoke(() =>
        {
            _taskbarPos.InvalidateObstacleCache();
            RefreshAllVisuals();
        });
        _tray.SystemSettingsChanged += () => Dispatcher.Invoke(() =>
        {
            _taskbarPos.InvalidateObstacleCache();
            CheckWindowsThemeChange();
            SyncTaskbarWidgetPlacement();
        });
        _taskbarPos.ObstaclesChanged += () => Dispatcher.BeginInvoke(SyncTaskbarWidgetPlacement);

        SystemEvents.UserPreferenceChanged += OnSystemPreferenceChanged;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

        // Initial render & taskbar attachment
        _taskbarWindow.ApplyTaskbarAppearance(_lastTaskbarLightTheme, _themes.ActivePalette.Accent);
        RefreshTick();

        // Install lightweight event-driven WinEvent hooks for sub-millisecond Z-order stability
        InstallTaskbarWinEventHooks();

        // 1-second lightweight heartbeat timer
        _tickTimer = new DispatcherTimer(DispatcherPriority.Normal)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _tickTimer.Tick += (_, _) => RefreshTick();
        _tickTimer.Start();

        // Background GitHub Releases update check: 15s after startup, then every 12 hours
        _updateCheckTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(15)
        };
        _updateCheckTimer.Tick += async (_, _) =>
        {
            _updateCheckTimer.Interval = TimeSpan.FromHours(12);
            if (_settings.Current.AutoCheckUpdates)
                await RunBackgroundUpdateCheckAsync();
        };
        _updateCheckTimer.Start();
    }

    private CalendarFlyoutWindow EnsureFlyoutWindow()
    {
        if (_flyoutWindow is not null)
            return _flyoutWindow;

        var flyout = new CalendarFlyoutWindow(_clock, _calendar, _events, _notes, _settings, _themes, _hotkey, _updates, _search, _quietMode, _prayers);
        flyout.UpdateInstallRequested += HandleInstallUpdateAsync;
        flyout.SettingsChanged += OnAppSettingsChanged;
        flyout.ExitRequested += ShutdownApp;
        flyout.FlyoutVisibilityChanged += isOpen => _taskbarWindow.SetFlyoutOpenState(isOpen);

        if (_pendingUpdateRelease is not null)
            flyout.NotifyUpdateAvailable(_pendingUpdateRelease);

        _flyoutWindow = flyout;
        return flyout;
    }

    private TrayMenuWindow EnsureTrayMenu()
    {
        if (_trayMenu is not null)
            return _trayMenu;

        var menu = new TrayMenuWindow();
        menu.OpenCalendarRequested += () => OpenFlyoutTab(0);
        menu.OpenSettingsRequested += () => OpenFlyoutTab(3);
        menu.CopyNumericRequested += CopyTodayNumeric;
        menu.CopyLongRequested += CopyTodayShort;
        menu.ToggleDndRequested += () =>
        {
            QuietModeState q = _quietMode.Evaluate(_settings.Current, DateTime.UtcNow, _clock.GetIranNow(), out _);
            if (_settings.Current.DndEnabled || q.Reason is QuietModeReason.Manual or QuietModeReason.ManualTimed)
                QuietModeService.Disable(_settings.Current);
            else
                QuietModeService.EnableIndefinite(_settings.Current);
            _settings.Save();
            _flyoutWindow?.RefreshDndVisuals();
        };
        menu.ToggleTaskbarWidgetRequested += () =>
        {
            _settings.Current.ShowTaskbarWidget = !_settings.Current.ShowTaskbarWidget;
            _settings.Save();
            OnAppSettingsChanged();
        };
        menu.ToggleStartupRequested += () =>
        {
            _settings.SetStartWithWindows(!_settings.Current.StartWithWindows);
            _flyoutWindow?.SyncSettingsControls();
        };
        menu.ExitRequested += ShutdownApp;

        _trayMenu = menu;
        return menu;
    }

    private ReminderToastWindow EnsureReminderToast()
    {
        if (_reminderToast is not null)
            return _reminderToast;

        var toast = new ReminderToastWindow();
        toast.CompletedRequested += (note, date) => _notes.SetCompleted(note.Id, date, true);
        toast.SnoozeRequested += note => _notes.Snooze(note.Id, _clock.GetIranNow(), 10);
        toast.Dismissed += OnReminderToastDismissed;

        _reminderToast = toast;
        return toast;
    }

    private UpdateToastWindow EnsureUpdateToast()
    {
        if (_updateToast is not null)
            return _updateToast;

        var toast = new UpdateToastWindow();
        toast.InstallRequested += HandleInstallUpdateAsync;
        toast.LaterRequested += tag =>
        {
            _settings.Current.DismissedUpdateVersion = tag;
            _settings.Save();
        };

        _updateToast = toast;
        return toast;
    }

    private async Task RunBackgroundUpdateCheckAsync()
    {
        UpdateCheckResult res = await _updates.CheckForUpdateAsync();
        if (!res.UpdateAvailable || res.Release is null) return;

        _pendingUpdateRelease = res.Release;
        _flyoutWindow?.NotifyUpdateAvailable(res.Release);

        // Don't re-pop toast if user already clicked "Later" for this exact tag
        if (!string.Equals(_settings.Current.DismissedUpdateVersion, res.Release.TagName, StringComparison.OrdinalIgnoreCase))
        {
            EnsureUpdateToast().ShowUpdate(res.Release);
        }
    }

    private async Task<UpdateApplyResult> HandleInstallUpdateAsync(UpdateReleaseInfo release, IProgress<double> progress)
    {
        UpdateApplyResult result = await _updates.DownloadAndApplyUpdateAsync(release, progress);
        if (result.StartedRestart)
        {
            // Give UI a moment to show restart message, then cleanly exit so updater script swaps exe & relaunches
            await Task.Delay(350);
            ShutdownApp();
        }
        return result;
    }

    private void InstallTaskbarWinEventHooks()
    {
        _winEventDelegate = OnWinEventCallback;
        const uint flags = NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS;

        _fgHook = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_SYSTEM_FOREGROUND,
            NativeMethods.EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero, _winEventDelegate, 0, 0, flags);

        _captureHook = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_SYSTEM_CAPTURESTART,
            NativeMethods.EVENT_SYSTEM_CAPTUREEND,
            IntPtr.Zero, _winEventDelegate, 0, 0, flags);

        _locationHook = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_OBJECT_LOCATIONCHANGE,
            NativeMethods.EVENT_OBJECT_LOCATIONCHANGE,
            IntPtr.Zero, _winEventDelegate, 0, 0, flags);
    }

    private void OnWinEventCallback(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (!_settings.Current.ShowTaskbarWidget) return;

        if (eventType == NativeMethods.EVENT_OBJECT_LOCATIONCHANGE)
        {
            // Ignore all non-taskbar windows to maintain 0% idle overhead
            if (idObject != NativeMethods.OBJID_WINDOW) return;
            if (hwnd != _lastPlacement.TaskbarHwnd && hwnd != _lastPlacement.TrayNotifyHwnd)
                return;
            _taskbarPos.NotifyShellActivity();
        }
        else if (eventType == NativeMethods.EVENT_SYSTEM_FOREGROUND)
        {
            _taskbarPos.NotifyShellActivity();
        }

        if (_zOrderSyncQueued) return;
        _zOrderSyncQueued = true;

        Dispatcher.BeginInvoke(DispatcherPriority.Send, () =>
        {
            _zOrderSyncQueued = false;
            SyncTaskbarWidgetPlacement();
        });
    }

    private void StartSingleInstanceListener()
    {
        _ipcCts = new CancellationTokenSource();
        CancellationToken ct = _ipcCts.Token;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            WaitHandle[] handles = [_activateEvent!, ct.WaitHandle];
            while (!ct.IsCancellationRequested)
            {
                int idx = WaitHandle.WaitAny(handles);
                if (idx == 0)
                {
                    Dispatcher.BeginInvoke(() => OpenFlyoutTab(0));
                }
                else
                {
                    break;
                }
            }
        });
    }

    private (ShamsiDate Shamsi, string Tooltip) GetCachedTickDisplay(DateTime iranNow, DateOnly iranToday)
    {
        if (iranToday != _cachedTickDate)
        {
            _cachedTickDate = iranToday;
            _cachedTickShamsi = _calendar.ToShamsi(iranToday);
            _cachedLongDate = _calendar.FormatShamsiLong(iranToday, _cachedTickShamsi);
            _cachedCompactDateText = PersianCalendarEngine.ToPersianDigits($"{_cachedTickShamsi.Month:00}/{_cachedTickShamsi.Day:00}");
            _cachedDateFormat = (TaskbarDateFormat)(-1);
            _cachedTipMinute = -1;
        }

        if (iranNow.Hour != _cachedTipHour || iranNow.Minute != _cachedTipMinute || string.IsNullOrEmpty(_cachedTooltip))
        {
            _cachedTipHour = iranNow.Hour;
            _cachedTipMinute = iranNow.Minute;
            string tipTime = PersianCalendarEngine.FormatClockTime(iranNow.Hour, iranNow.Minute);
            _cachedTooltip = $"وین‌گاه — {_cachedLongDate}\nتهران: {tipTime}";
        }

        return (_cachedTickShamsi, _cachedTooltip);
    }

    private void RefreshTick()
    {
        DateTime iranNow = _clock.GetIranNow();
        DateOnly iranToday = DateOnly.FromDateTime(iranNow);
        (ShamsiDate s, string tooltip) = GetCachedTickDisplay(iranNow, iranToday);

        // If month rolled over in AutoSeason mode, update seasonal theme automatically!
        if (s.Month != _lastSeasonMonth)
        {
            _lastSeasonMonth = s.Month;
            _themes.ApplyTheme(_settings.Current, s.Month);
            _flyoutWindow?.ApplySeasonalEffectConfig();
            _taskbarWindow.ApplyTaskbarAppearance(_lastTaskbarLightTheme, _themes.ActivePalette.Accent);
        }

        // Update System Tray icon + tooltip (internal diff check skips Shell_NotifyIcon when unchanged)
        _tray.Update(s.Day, _themes.ActivePalette.Accent, tooltip);

        // Update text before first Show() (density transitions also re-sync inside SyncTaskbarWidgetPlacement)
        if (_settings.Current.ShowTaskbarWidget)
        {
            UpdateTaskbarClockText(iranNow, iranToday, s, tooltip, _lastPlacement.IsCompactText);
        }
        SyncTaskbarWidgetPlacement();

        // Update live flyout clock ONLY when flyout has been created and is open (saves CPU when closed)
        if (_flyoutWindow is { IsOpenVisible: true })
        {
            _flyoutWindow.RefreshLiveClock();
        }

        // Check Tehran-time reminders & active snoozes with 0% overhead when nothing is due and single atomic save!
        if (_notes.HasPotentialDueReminders(iranNow, s))
        {
            QuietModeState q = _quietMode.Evaluate(_settings.Current, DateTime.UtcNow, iranNow, out bool expired);
            if (expired) _settings.Save();

            var dueReminders = _notes.CheckDueReminders(iranNow, s, markAsMissedUnread: q.IsActive);
            if (dueReminders.Count > 0 && !q.IsActive)
            {
                foreach (DateNoteItem item in dueReminders)
                    _pendingReminderToasts.Enqueue((item, s));
                ShowNextQueuedReminderIfIdle();
            }
        }

        // Check optional Adhan alert (100% offline, respects Quiet Mode / DND!)
        DueAdhanAlert? dueAdhan = _prayers.CheckDueAdhan(DateTime.UtcNow, _settings.Current);
        if (dueAdhan is not null)
        {
            QuietModeState q = _quietMode.Evaluate(_settings.Current, DateTime.UtcNow, iranNow, out bool expired);
            if (expired) _settings.Save();

            if (!q.IsActive)
            {
                _pendingAdhanToasts.Enqueue((dueAdhan, _calendar.ToShamsi(dueAdhan.LocalDate)));
                ShowNextQueuedReminderIfIdle();
            }
        }
    }

    private void UpdateTaskbarClockText(DateTime iranNow, DateOnly iranToday, ShamsiDate s, string tooltip, bool compactText)
    {
        bool showSeconds = !compactText && _settings.Current.ShowSecondsOnTaskbar;
        bool use24Hour = _settings.Current.Use24HourClock;
        bool includePeriod = !compactText && !_taskbarWindow.IsVerticalMode;
        TaskbarDateFormat format = _settings.Current.TaskbarDateFormat;

        // Zero-allocation fast path when seconds are hidden and minute/date/layout have not changed
        if (!showSeconds &&
            _cachedClockHour == iranNow.Hour &&
            _cachedClockMinute == iranNow.Minute &&
            _cachedClockDate == iranToday &&
            _cachedClockCompact == compactText &&
            _cachedClockShowSeconds == showSeconds &&
            _cachedClockUse24Hour == use24Hour &&
            _cachedClockIncludePeriod == includePeriod &&
            _cachedClockDateFormat == format)
        {
            return;
        }

        if (showSeconds &&
            _cachedClockHour == iranNow.Hour &&
            _cachedClockMinute == iranNow.Minute &&
            _cachedClockSecond == iranNow.Second &&
            _cachedClockDate == iranToday &&
            _cachedClockCompact == compactText &&
            _cachedClockShowSeconds == showSeconds &&
            _cachedClockUse24Hour == use24Hour &&
            _cachedClockIncludePeriod == includePeriod &&
            _cachedClockDateFormat == format)
        {
            return;
        }

        _cachedClockHour = iranNow.Hour;
        _cachedClockMinute = iranNow.Minute;
        _cachedClockSecond = iranNow.Second;
        _cachedClockDate = iranToday;
        _cachedClockCompact = compactText;
        _cachedClockShowSeconds = showSeconds;
        _cachedClockUse24Hour = use24Hour;
        _cachedClockIncludePeriod = includePeriod;
        _cachedClockDateFormat = format;

        string timeText = showSeconds
            ? PersianCalendarEngine.FormatClockTime(iranNow.Hour, iranNow.Minute, iranNow.Second, includePeriod)
            : PersianCalendarEngine.FormatClockTime(iranNow.Hour, iranNow.Minute, includePeriod: includePeriod);

        string dateText;
        if (compactText)
        {
            dateText = _cachedCompactDateText;
        }
        else
        {
            if (_cachedDateFormat != format || string.IsNullOrEmpty(_cachedTaskbarDateText))
            {
                _cachedDateFormat = format;
                _cachedTaskbarDateText = _calendar.FormatTaskbarDate(iranToday, s, format);
            }
            dateText = _cachedTaskbarDateText;
        }

        _taskbarWindow.UpdateClock(timeText, dateText, tooltip);
    }

    private void SyncTaskbarWidgetPlacement()
    {
        if (!_settings.Current.ShowTaskbarWidget)
        {
            if (_taskbarWindow.IsVisible)
                _taskbarWindow.Hide();
            return;
        }

        // Remember real full horizontal widths for oscillation-free hysteresis across DPI scales & taskbar heights
        if (_taskbarWindow.CurrentDensity is TaskbarClockDensity.FullHorizontal or TaskbarClockDensity.MediumHorizontal &&
            _taskbarWindow.ActualWidth >= 70)
        {
            _lastFullHorizontalWidthDip = _taskbarWindow.ActualWidth;
        }
        else if (_taskbarWindow.CurrentDensity == TaskbarClockDensity.InlineFullHorizontal &&
                 _taskbarWindow.ActualWidth >= 100)
        {
            _lastInlineFullWidthDip = _taskbarWindow.ActualWidth;
        }

        TaskbarPlacement placement = _taskbarPos.ComputePlacement(
            _lastFullHorizontalWidthDip,
            _settings.Current.TaskbarHorizontalOffset,
            _taskbarWindow.Handle,
            _flyoutWindow?.Handle ?? IntPtr.Zero,
            _lastInlineFullWidthDip);
        bool layoutChanged = placement.IsCompactText != _lastPlacement.IsCompactText ||
                             placement.Density != _lastPlacement.Density;
        _lastPlacement = placement;

        if (placement.ShouldBeVisible)
        {
            _taskbarWindow.SetLayoutMode(placement.Density, placement.WidthDip);
            if (layoutChanged)
            {
                DateTime iranNow = _clock.GetIranNow();
                DateOnly iranToday = DateOnly.FromDateTime(iranNow);
                (ShamsiDate s, string tooltip) = GetCachedTickDisplay(iranNow, iranToday);
                UpdateTaskbarClockText(iranNow, iranToday, s, tooltip, placement.IsCompactText);
            }

            _taskbarWindow.ApplyPositionIfChanged(
                placement.LeftPx,
                placement.TopPx,
                placement.LeftDip,
                placement.TopDip,
                placement.WidthDip,
                placement.HeightDip);
            if (!_taskbarWindow.IsVisible)
                _taskbarWindow.Show();
            _taskbarWindow.EnsureAboveTaskbar(placement.TaskbarHwnd);
        }
        else if (_taskbarWindow.IsVisible)
        {
            _taskbarWindow.Hide();
        }
    }

    private void ToggleFlyout(int tab)
    {
        if (_flyoutWindow is { IsOpenVisible: true })
        {
            _flyoutWindow.CloseFlyout();
            return;
        }
        if (_flyoutWindow is { WasJustClosed: true })
            return;

        OpenFlyoutTab(tab);
    }

    private void OpenFlyoutTab(int tab)
    {
        CalendarFlyoutWindow flyout = EnsureFlyoutWindow();
        TaskbarPlacement placement = _taskbarPos.ComputePlacement(
            94,
            _settings.Current.TaskbarHorizontalOffset,
            _taskbarWindow.Handle,
            flyout.Handle);
        _lastPlacement = placement;
        flyout.OpenFlyout(placement, tab);
    }

    private void OpenTrayMenuAt(int screenX, int screenY)
    {
        DateOnly today = _clock.GetIranToday();
        ShamsiDate s = _calendar.ToShamsi(today);
        string hk = _settings.Current.HotkeyEnabled
            ? GlobalHotkeyService.FormatShortcut(_settings.Current.HotkeyModifiers, _settings.Current.HotkeyVirtualKey)
            : "";

        QuietModeState q = _quietMode.Evaluate(_settings.Current, DateTime.UtcNow, _clock.GetIranNow(), out bool expired);
        if (expired) _settings.Save();

        bool isManualDnd = q.Reason is QuietModeReason.Manual or QuietModeReason.ManualTimed;
        string dndHint = q.IsActive && q.Reason != QuietModeReason.Manual ? q.Label : "";

        EnsureTrayMenu().ShowAtScreenPoint(
            screenX,
            screenY,
            _calendar.FormatShamsiLong(today, s),
            _calendar.FormatShamsiNumeric(s),
            _calendar.FormatShamsiShort(s),
            hk,
            _settings.Current.ShowTaskbarWidget,
            _settings.Current.StartWithWindows,
            isManualDnd,
            dndHint);
    }

    private void ShowNextQueuedReminderIfIdle()
    {
        if (_isReminderToastShowing || (_pendingReminderToasts.Count == 0 && _pendingAdhanToasts.Count == 0)) return;

        // Re-check Quiet Mode before popping a queued toast (in case user enabled DND while toast #1 was open)
        QuietModeState q = _quietMode.Evaluate(_settings.Current, DateTime.UtcNow, _clock.GetIranNow(), out bool expired);
        if (expired) _settings.Save();

        if (q.IsActive)
        {
            var deferred = new List<DateNoteItem>(_pendingReminderToasts.Count);
            while (_pendingReminderToasts.Count > 0)
            {
                var (n, d) = _pendingReminderToasts.Dequeue();
                if (_notes.ContainsItem(n.Id) && !n.IsCompletedForDate(d))
                    deferred.Add(n);
            }
            _pendingAdhanToasts.Clear();
            if (deferred.Count > 0)
                _notes.MarkItemsAsMissedUnread(deferred);
            return;
        }

        while (_pendingReminderToasts.Count > 0)
        {
            var (note, date) = _pendingReminderToasts.Dequeue();
            if (!_notes.ContainsItem(note.Id) || note.IsCompletedForDate(date))
                continue;

            _isReminderToastShowing = true;
            EnsureReminderToast().ShowReminder(note, date, _calendar, _settings.Current.EnableReminderSound);
            return;
        }

        if (_pendingAdhanToasts.Count > 0)
        {
            var (adhan, date) = _pendingAdhanToasts.Dequeue();
            _isReminderToastShowing = true;
            EnsureReminderToast().ShowAdhan(adhan, date, _calendar, _settings.Current.EnableAdhanSound);
        }
    }

    private void OnReminderToastDismissed()
    {
        _isReminderToastShowing = false;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, ShowNextQueuedReminderIfIdle);
    }

    private void CopyTodayNumeric()
    {
        try
        {
            ShamsiDate s = _calendar.ToShamsi(_clock.GetIranToday());
            Clipboard.SetText(_calendar.FormatShamsiNumeric(s));
        }
        catch { }
    }

    private void CopyTodayShort()
    {
        try
        {
            ShamsiDate s = _calendar.ToShamsi(_clock.GetIranToday());
            Clipboard.SetText(_calendar.FormatShamsiShort(s));
        }
        catch { }
    }

    private void OnAppSettingsChanged()
    {
        PersianCalendarEngine.UsePersianDigits = _settings.Current.UsePersianDigits;
        PersianCalendarEngine.Use24HourClock = _settings.Current.Use24HourClock;
        // Invalidate cached tick strings & measured widths so digit/clock/date format changes apply cleanly
        _cachedTickDate = default;
        _cachedTipMinute = -1;
        _cachedClockMinute = -1;
        _lastFullHorizontalWidthDip = 88;
        _lastInlineFullWidthDip = 148;

        ShamsiDate s = _calendar.ToShamsi(_clock.GetIranToday());
        _themes.ApplyTheme(_settings.Current, s.Month);
        _flyoutWindow?.ApplySeasonalEffectConfig();
        _taskbarWindow.ApplyTaskbarAppearance(_lastTaskbarLightTheme, _themes.ActivePalette.Accent);
        RefreshTick();
    }

    private void CheckWindowsThemeChange()
    {
        bool tbLight = SettingsService.IsWindowsTaskbarLightTheme();
        bool appLight = SettingsService.IsWindowsAppsLightTheme();
        if (tbLight != _lastTaskbarLightTheme || appLight != _lastAppsLightTheme)
        {
            _lastTaskbarLightTheme = tbLight;
            _lastAppsLightTheme = appLight;
            OnAppSettingsChanged();
        }
    }

    private void RefreshAllVisuals()
    {
        CheckWindowsThemeChange();
        RefreshTick();
    }

    private void OnSystemPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.Desktop)
            Dispatcher.BeginInvoke(RefreshAllVisuals);
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        _taskbarPos.InvalidateObstacleCache();
        Dispatcher.BeginInvoke(SyncTaskbarWidgetPlacement);
    }

    private void ShutdownApp()
    {
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SystemEvents.UserPreferenceChanged -= OnSystemPreferenceChanged;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;

        if (_fgHook != IntPtr.Zero) NativeMethods.UnhookWinEvent(_fgHook);
        if (_captureHook != IntPtr.Zero) NativeMethods.UnhookWinEvent(_captureHook);
        if (_locationHook != IntPtr.Zero) NativeMethods.UnhookWinEvent(_locationHook);

        _tickTimer?.Stop();
        _updateCheckTimer?.Stop();
        _ipcCts?.Cancel();
        _ipcCts?.Dispose();
        _activateEvent?.Dispose();

        _tray?.Dispose();
        _hotkey?.Dispose();
        _updates?.Dispose();

        if (_singleInstanceMutex is not null)
        {
            try { _singleInstanceMutex.ReleaseMutex(); } catch { }
            _singleInstanceMutex.Dispose();
        }

        base.OnExit(e);
    }
}
