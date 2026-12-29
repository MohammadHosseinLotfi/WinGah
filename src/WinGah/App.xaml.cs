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
    private CalendarFlyoutWindow _flyoutWindow = null!;
    private TrayMenuWindow _trayMenu = null!;
    private ReminderToastWindow _reminderToast = null!;
    private UpdateToastWindow _updateToast = null!;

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

        // Create windows
        _taskbarWindow = new TaskbarClockWindow();
        _flyoutWindow = new CalendarFlyoutWindow(_clock, _calendar, _events, _notes, _settings, _themes, _hotkey, _updates, _search, _quietMode, _prayers);
        _trayMenu = new TrayMenuWindow();
        _reminderToast = new ReminderToastWindow();
        _updateToast = new UpdateToastWindow();

        _reminderToast.CompletedRequested += (note, date) => _notes.SetCompleted(note.Id, date, true);
        _reminderToast.SnoozeRequested += note => _notes.Snooze(note.Id, _clock.GetIranNow(), 10);
        _reminderToast.Dismissed += OnReminderToastDismissed;

        _updateToast.InstallRequested += HandleInstallUpdateAsync;
        _updateToast.LaterRequested += tag =>
        {
            _settings.Current.DismissedUpdateVersion = tag;
            _settings.Save();
        };
        _flyoutWindow.UpdateInstallRequested += HandleInstallUpdateAsync;

        // Wire interactions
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

        _flyoutWindow.SettingsChanged += OnAppSettingsChanged;
        _flyoutWindow.ExitRequested += ShutdownApp;
        _flyoutWindow.FlyoutVisibilityChanged += isOpen => _taskbarWindow.SetFlyoutOpenState(isOpen);

        _trayMenu.OpenCalendarRequested += () => OpenFlyoutTab(0);
        _trayMenu.OpenSettingsRequested += () => OpenFlyoutTab(3);
        _trayMenu.CopyNumericRequested += CopyTodayNumeric;
        _trayMenu.CopyLongRequested += CopyTodayShort;
        _trayMenu.ToggleDndRequested += () =>
        {
            QuietModeState q = _quietMode.Evaluate(_settings.Current, DateTime.UtcNow, _clock.GetIranNow(), out _);
            if (_settings.Current.DndEnabled || q.Reason is QuietModeReason.Manual or QuietModeReason.ManualTimed)
                QuietModeService.Disable(_settings.Current);
            else
                QuietModeService.EnableIndefinite(_settings.Current);
            _settings.Save();
            _flyoutWindow.RefreshDndVisuals();
        };
        _trayMenu.ToggleTaskbarWidgetRequested += () =>
        {
            _settings.Current.ShowTaskbarWidget = !_settings.Current.ShowTaskbarWidget;
            _settings.Save();
            OnAppSettingsChanged();
        };
        _trayMenu.ToggleStartupRequested += () =>
        {
            _settings.SetStartWithWindows(!_settings.Current.StartWithWindows);
            _flyoutWindow.SyncSettingsControls();
        };
        _trayMenu.ExitRequested += ShutdownApp;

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

    private async Task RunBackgroundUpdateCheckAsync()
    {
        UpdateCheckResult res = await _updates.CheckForUpdateAsync();
        if (!res.UpdateAvailable || res.Release is null) return;

        _flyoutWindow.NotifyUpdateAvailable(res.Release);

        // Don't re-pop toast if user already clicked "Later" for this exact tag
        if (!string.Equals(_settings.Current.DismissedUpdateVersion, res.Release.TagName, StringComparison.OrdinalIgnoreCase))
        {
            _updateToast.ShowUpdate(res.Release);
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

    private void RefreshTick()
    {
        DateTime iranNow = _clock.GetIranNow();
        DateOnly iranToday = DateOnly.FromDateTime(iranNow);
        ShamsiDate s = _calendar.ToShamsi(iranToday);

        // If month rolled over in AutoSeason mode, update seasonal theme automatically!
        if (s.Month != _lastSeasonMonth)
        {
            _lastSeasonMonth = s.Month;
            _themes.ApplyTheme(_settings.Current, s.Month);
            _flyoutWindow.ApplySeasonalEffectConfig();
            _taskbarWindow.ApplyTaskbarAppearance(_lastTaskbarLightTheme, _themes.ActivePalette.Accent);
        }

        // Update System Tray icon + tooltip
        string longDate = _calendar.FormatShamsiLong(iranToday, s);
        string tipTime = PersianCalendarEngine.ToPersianDigits($"{iranNow.Hour:00}:{iranNow.Minute:00}");
        string tooltip = $"وین‌گاه — {longDate}\nتهران: {tipTime}";
        _tray.Update(s.Day, _themes.ActivePalette.Accent, tooltip);

        // Update text before first Show() (density transitions also re-sync inside SyncTaskbarWidgetPlacement)
        if (_settings.Current.ShowTaskbarWidget)
        {
            UpdateTaskbarClockText(iranNow, iranToday, s, tooltip, _lastPlacement.IsCompactText);
        }
        SyncTaskbarWidgetPlacement();

        // Update live flyout clock ONLY when flyout is open (saves CPU when closed)
        if (_flyoutWindow.IsOpenVisible)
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
        string timeText;
        string dateText;
        if (compactText)
        {
            // Match Windows compact clock density (HH:mm + MM/dd) for narrow vertical bars & high-DPI tight gaps
            timeText = PersianCalendarEngine.ToPersianDigits($"{iranNow.Hour:00}:{iranNow.Minute:00}");
            dateText = PersianCalendarEngine.ToPersianDigits($"{s.Month:00}/{s.Day:00}");
        }
        else
        {
            timeText = _settings.Current.ShowSecondsOnTaskbar
                ? PersianCalendarEngine.ToPersianDigits($"{iranNow.Hour:00}:{iranNow.Minute:00}:{iranNow.Second:00}")
                : PersianCalendarEngine.ToPersianDigits($"{iranNow.Hour:00}:{iranNow.Minute:00}");
            dateText = _calendar.FormatTaskbarDate(iranToday, s, _settings.Current.TaskbarDateFormat);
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

        // Remember real FullHorizontal width for oscillation-free hysteresis across DPI scales
        if (_taskbarWindow.CurrentDensity == TaskbarClockDensity.FullHorizontal && _taskbarWindow.ActualWidth >= 70)
        {
            _lastFullHorizontalWidthDip = _taskbarWindow.ActualWidth;
        }

        TaskbarPlacement placement = _taskbarPos.ComputePlacement(
            _lastFullHorizontalWidthDip,
            _settings.Current.TaskbarHorizontalOffset,
            _taskbarWindow.Handle,
            _flyoutWindow.Handle);
        bool compactTextChanged = placement.IsCompactText != _lastPlacement.IsCompactText;
        _lastPlacement = placement;

        if (placement.ShouldBeVisible)
        {
            _taskbarWindow.SetLayoutMode(placement.Density, placement.WidthDip);
            if (compactTextChanged)
            {
                DateTime iranNow = _clock.GetIranNow();
                DateOnly iranToday = DateOnly.FromDateTime(iranNow);
                ShamsiDate s = _calendar.ToShamsi(iranToday);
                string tooltip = $"وین‌گاه — {_calendar.FormatShamsiLong(iranToday, s)}\nتهران: {PersianCalendarEngine.ToPersianDigits($"{iranNow.Hour:00}:{iranNow.Minute:00}")}";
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
        if (_flyoutWindow.IsOpenVisible)
        {
            _flyoutWindow.CloseFlyout();
            return;
        }
        if (_flyoutWindow.WasJustClosed)
            return;

        OpenFlyoutTab(tab);
    }

    private void OpenFlyoutTab(int tab)
    {
        TaskbarPlacement placement = _taskbarPos.ComputePlacement(
            94,
            _settings.Current.TaskbarHorizontalOffset,
            _taskbarWindow.Handle,
            _flyoutWindow.Handle);
        _lastPlacement = placement;
        _flyoutWindow.OpenFlyout(placement, tab);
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

        _trayMenu.ShowAtScreenPoint(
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
            _reminderToast.ShowReminder(note, date, _calendar, _settings.Current.EnableReminderSound);
            return;
        }

        if (_pendingAdhanToasts.Count > 0)
        {
            var (adhan, date) = _pendingAdhanToasts.Dequeue();
            _isReminderToastShowing = true;
            _reminderToast.ShowAdhan(adhan, date, _calendar, _settings.Current.EnableAdhanSound);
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
        ShamsiDate s = _calendar.ToShamsi(_clock.GetIranToday());
        _themes.ApplyTheme(_settings.Current, s.Month);
        _flyoutWindow.ApplySeasonalEffectConfig();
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

        if (_singleInstanceMutex is not null)
        {
            try { _singleInstanceMutex.ReleaseMutex(); } catch { }
            _singleInstanceMutex.Dispose();
        }

        base.OnExit(e);
    }
}
