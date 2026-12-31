namespace WinGah.Services;

public enum IranDayPhase
{
    Dawn,      // ۰۵:۰۰ - ۰۶:۵۹
    Morning,   // ۰۷:۰۰ - ۱۱:۵۹
    Noon,      // ۱۲:۰۰ - ۱۵:۵۹
    Afternoon, // ۱۶:۰۰ - ۱۷:۵۹
    Dusk,      // ۱۸:۰۰ - ۱۹:۲۹
    Night      // ۱۹:۳۰ - ۰۴:۵۹
}

public sealed class IranClockService
{
    // Iran Standard Time is permanently UTC+03:30 (DST abolished in 2022 / 1401).
    private static readonly TimeSpan IranUtcOffset = TimeSpan.FromMinutes(210);

    public DateTime GetIranNow()
    {
        return DateTime.UtcNow + IranUtcOffset;
    }

    public DateOnly GetIranToday()
    {
        var now = GetIranNow();
        return DateOnly.FromDateTime(now);
    }

    public IranDayPhase GetDayPhase(DateTime iranNow)
    {
        double hour = iranNow.Hour + iranNow.Minute / 60.0;
        if (hour >= 5.0 && hour < 7.0) return IranDayPhase.Dawn;
        if (hour >= 7.0 && hour < 12.0) return IranDayPhase.Morning;
        if (hour >= 12.0 && hour < 16.0) return IranDayPhase.Noon;
        if (hour >= 16.0 && hour < 18.0) return IranDayPhase.Afternoon;
        if (hour >= 18.0 && hour < 19.5) return IranDayPhase.Dusk;
        return IranDayPhase.Night;
    }

    public bool IsDaytime(DateTime iranNow)
    {
        var phase = GetDayPhase(iranNow);
        return phase is IranDayPhase.Dawn or IranDayPhase.Morning or IranDayPhase.Noon or IranDayPhase.Afternoon;
    }

    public string GetPhaseLabel(DateTime iranNow) => GetDayPhase(iranNow) switch
    {
        IranDayPhase.Dawn => "سپیده‌دم در تهران",
        IranDayPhase.Morning => "صبح در تهران",
        IranDayPhase.Noon => "ظهر در تهران",
        IranDayPhase.Afternoon => "عصر در تهران",
        IranDayPhase.Dusk => "غروب در تهران",
        _ => "شب در تهران"
    };

    /// <summary>
    /// Returns a compact Persian difference badge between Iran time and local PC time,
    /// e.g. "+۲:۳۰ نسبت به سیستم", or null if the local machine is already in Iran's timezone.
    /// </summary>
    public string? GetLocalOffsetDiffLabel()
    {
        TimeSpan localOffset = TimeZoneInfo.Local.GetUtcOffset(DateTime.UtcNow);
        TimeSpan diff = IranUtcOffset - localOffset;
        if (Math.Abs(diff.TotalMinutes) < 1)
            return null;

        string sign = diff.TotalMinutes > 0 ? "+" : "−";
        TimeSpan abs = diff.Duration();
        // Embed signed offset LTR (UAX #9 LRE+LRM..PDF) so '+'/'−' stays strictly to the left of digits in WPF RTL TextBlock
        string signedNum = abs.Minutes == 0
            ? $"\u202A\u200E{sign}{PersianCalendarEngine.ToPersianDigits(abs.Hours.ToString())}\u200E\u202C ساعت"
            : $"\u202A\u200E{sign}{PersianCalendarEngine.ToPersianDigits(abs.Hours.ToString())}:{PersianCalendarEngine.ToPersianDigits(abs.Minutes.ToString("00"))}\u200E\u202C";
        return $"{signedNum} از ساعت محلی";
    }
}
