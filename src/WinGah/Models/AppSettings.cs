namespace WinGah.Models;

public enum TaskbarDateFormat
{
    NumericSlash = 0,     // ۱۴۰۵/۱۰/۰۶
    ShortPersian = 1,     // ۶ دی ۱۴۰۵
    WeekdayAndShort = 2   // یکشنبه ۶ دی
}

public sealed class AppSettings
{
    public WinGahThemeMode ThemeMode { get; set; } = WinGahThemeMode.AutoSeason;
    public BaseAppearance BaseAppearance { get; set; } = BaseAppearance.System;
    public bool EnableSeasonalEffects { get; set; } = true;
    public bool UsePersianDigits { get; set; } = true;
    public bool Use24HourClock { get; set; } = true;

    public bool ShowTaskbarWidget { get; set; } = true;
    public bool ShowSecondsOnTaskbar { get; set; } = true;
    public TaskbarDateFormat TaskbarDateFormat { get; set; } = TaskbarDateFormat.NumericSlash;
    public int TaskbarHorizontalOffset { get; set; } = 6;

    public bool StartWithWindows { get; set; } = false;

    public bool HotkeyEnabled { get; set; } = true;
    // Win32 MOD_ALT = 0x0001, MOD_CONTROL = 0x0002, MOD_SHIFT = 0x0004, MOD_WIN = 0x0008
    public uint HotkeyModifiers { get; set; } = 0x0002 | 0x0001; // Ctrl + Alt
    public uint HotkeyVirtualKey { get; set; } = 0x47;         // 'G'

    public int HijriDayOffset { get; set; } = 0;
    public bool ShowAncientEvents { get; set; } = true;
    public bool ShowInternationalEvents { get; set; } = true;
    public bool EnableReminderSound { get; set; } = true;

    public bool DndEnabled { get; set; } = false;
    public DateTime? DndUntilUtc { get; set; } = null;
    public bool AutoRespectWindowsDnd { get; set; } = true;
    public bool QuietHoursEnabled { get; set; } = false;
    public int QuietHoursStartHour { get; set; } = 23;
    public int QuietHoursStartMinute { get; set; } = 0;
    public int QuietHoursEndHour { get; set; } = 8;
    public int QuietHoursEndMinute { get; set; } = 0;

    public bool ShowPrayerTimes { get; set; } = true;
    public string PrayerCityId { get; set; } = "tehran";
    public PrayerCalculationMethod PrayerMethod { get; set; } = PrayerCalculationMethod.Tehran;
    public bool UseCustomPrayerCoords { get; set; } = false;
    public string CustomCityName { get; set; } = "مکان دلخواه";
    public double CustomLatitude { get; set; } = 35.6892;
    public double CustomLongitude { get; set; } = 51.3890;
    public double CustomUtcOffsetHours { get; set; } = 3.5;
    public bool EnableAdhanNotification { get; set; } = false;
    public bool EnableAdhanSound { get; set; } = true;

    public bool AutoCheckUpdates { get; set; } = true;
    public string DismissedUpdateVersion { get; set; } = "";
}
