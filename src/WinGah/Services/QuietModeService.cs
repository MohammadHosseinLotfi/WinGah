using Microsoft.Win32;
using WinGah.Interop;
using WinGah.Models;

namespace WinGah.Services;

public enum QuietModeReason
{
    None = 0,
    Manual = 1,
    ManualTimed = 2,
    ScheduledQuietHours = 3,
    WindowsDnd = 4,
    WindowsFullscreenOrPresentation = 5
}

public sealed record QuietModeState(
    bool IsActive,
    QuietModeReason Reason,
    string Label,
    DateTime? UntilIranTime = null);

public sealed class QuietModeService
{
    private static readonly TimeSpan IranUtcOffset = TimeSpan.FromMinutes(210); // UTC+03:30 permanent

    /// <summary>
    /// Evaluates the effective Quiet / Do Not Disturb state without polluting the UI with unnecessary polling.
    /// Auto-clears expired timed DND when evaluated.
    /// </summary>
    public QuietModeState Evaluate(
        AppSettings settings,
        DateTime utcNow,
        DateTime iranNow,
        out bool settingsExpiredAndCleared,
        Func<QuietModeReason>? windowsDetector = null)
    {
        settingsExpiredAndCleared = false;

        // 1. Timed manual DND
        if (settings.DndUntilUtc is DateTime untilUtc)
        {
            if (utcNow < untilUtc)
            {
                DateTime untilIran = DateTime.SpecifyKind(untilUtc, DateTimeKind.Utc) + IranUtcOffset;
                string timeStr = PersianCalendarEngine.ToPersianDigits($"{untilIran.Hour:00}:{untilIran.Minute:00}");
                return new QuietModeState(true, QuietModeReason.ManualTimed, $"تا {timeStr} تهران", untilIran);
            }

            // Expired — reset cleanly
            settings.DndUntilUtc = null;
            settings.DndEnabled = false;
            settingsExpiredAndCleared = true;
        }

        // 2. Indefinite manual DND
        if (settings.DndEnabled)
        {
            return new QuietModeState(true, QuietModeReason.Manual, "سکوت دستی فعال");
        }

        // 3. Scheduled Quiet Hours (Tehran time)
        if (settings.QuietHoursEnabled)
        {
            var nowT = TimeOnly.FromDateTime(iranNow);
            var startT = new TimeOnly(
                Math.Clamp(settings.QuietHoursStartHour, 0, 23),
                Math.Clamp(settings.QuietHoursStartMinute, 0, 59));
            var endT = new TimeOnly(
                Math.Clamp(settings.QuietHoursEndHour, 0, 23),
                Math.Clamp(settings.QuietHoursEndMinute, 0, 59));

            if (IsWithinQuietHours(nowT, startT, endT))
            {
                string endStr = PersianCalendarEngine.ToPersianDigits($"{endT.Hour:00}:{endT.Minute:00}");
                return new QuietModeState(true, QuietModeReason.ScheduledQuietHours, $"ساعات سکوت (تا {endStr})");
            }
        }

        // 4. Automatic Windows 11 Do Not Disturb / Focus / Fullscreen / Presentation detection
        if (settings.AutoRespectWindowsDnd)
        {
            QuietModeReason winReason = (windowsDetector ?? DetectWindowsQuietReason)();
            if (winReason == QuietModeReason.WindowsFullscreenOrPresentation)
                return new QuietModeState(true, winReason, "تمام‌صفحه / ارائه ویندوز");
            if (winReason == QuietModeReason.WindowsDnd)
                return new QuietModeState(true, winReason, "مزاحم نشو ویندوز");
        }

        return new QuietModeState(false, QuietModeReason.None, "عادی");
    }

    public static bool IsWithinQuietHours(TimeOnly current, TimeOnly start, TimeOnly end)
    {
        if (start == end) return false;

        if (start < end)
        {
            // Same-day window (e.g. 13:00 -> 15:00)
            return current >= start && current < end;
        }

        // Wraps past midnight (e.g. 23:00 -> 08:00)
        return current >= start || current < end;
    }

    public static void EnableIndefinite(AppSettings settings)
    {
        settings.DndEnabled = true;
        settings.DndUntilUtc = null;
    }

    public static void EnableForMinutes(AppSettings settings, DateTime utcNow, int minutes)
    {
        settings.DndEnabled = true;
        settings.DndUntilUtc = DateTime.SpecifyKind(utcNow, DateTimeKind.Utc).AddMinutes(minutes);
    }

    public static void EnableUntilTehranMorning(AppSettings settings, DateTime iranNow, int morningHour = 8)
    {
        int clamped = Math.Clamp(morningHour, 0, 23);
        DateTime targetIran = iranNow.Hour < clamped
            ? iranNow.Date.AddHours(clamped)
            : iranNow.Date.AddDays(1).AddHours(clamped);

        DateTime targetUtc = DateTime.SpecifyKind(targetIran - IranUtcOffset, DateTimeKind.Utc);
        settings.DndEnabled = true;
        settings.DndUntilUtc = targetUtc;
    }

    public static void Disable(AppSettings settings)
    {
        settings.DndEnabled = false;
        settings.DndUntilUtc = null;
    }

    /// <summary>
    /// Detects Windows Do Not Disturb / Quiet Hours, fullscreen games/videos, or presentation mode.
    /// Uses the official SHQueryUserNotificationState API first, then checks the Windows 10/11 Quiet Hours
    /// WNF profile state safely (with graceful fallback), and finally the global toast setting.
    /// </summary>
    public static QuietModeReason DetectWindowsQuietReason()
    {
        // 1. Official Win32 notification state API (shell32.dll)
        try
        {
            int hr = NativeMethods.SHQueryUserNotificationState(out var state);
            if (hr == 0) // S_OK
            {
                if (state is NativeMethods.QUERY_USER_NOTIFICATION_STATE.QUNS_RUNNING_D3D_FULL_SCREEN
                    or NativeMethods.QUERY_USER_NOTIFICATION_STATE.QUNS_PRESENTATION_MODE
                    or NativeMethods.QUERY_USER_NOTIFICATION_STATE.QUNS_BUSY)
                {
                    return QuietModeReason.WindowsFullscreenOrPresentation;
                }

                if (state == NativeMethods.QUERY_USER_NOTIFICATION_STATE.QUNS_QUIET_TIME)
                {
                    return QuietModeReason.WindowsDnd;
                }
            }
        }
        catch { }

        // 2. Windows 10/11 Notification Center "Do Not Disturb" profile state (0=Off, 1=Priority, 2=Alarms)
        try
        {
            ulong stateName = NativeMethods.WNF_SHEL_QUIETHOURS_ACTIVE_PROFILE_CHANGED;
            byte[] buffer = new byte[4];
            uint bufSize = (uint)buffer.Length;
            int status = NativeMethods.NtQueryWnfStateData(
                ref stateName,
                IntPtr.Zero,
                IntPtr.Zero,
                out _,
                buffer,
                ref bufSize);

            if (status == 0 && bufSize >= 4)
            {
                int profile = BitConverter.ToInt32(buffer, 0);
                if (profile > 0)
                    return QuietModeReason.WindowsDnd;
            }
        }
        catch { }

        // 3. Fallback: global Windows toast notification master switch turned off
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Notifications\Settings");
            if (key?.GetValue("NOC_GLOBAL_SETTING_TOASTS_ENABLED") is int enabled && enabled == 0)
                return QuietModeReason.WindowsDnd;
        }
        catch { }

        return QuietModeReason.None;
    }
}
