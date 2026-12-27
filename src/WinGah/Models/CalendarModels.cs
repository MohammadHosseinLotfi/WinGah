namespace WinGah.Models;

public readonly record struct ShamsiDate(int Year, int Month, int Day);

public readonly record struct HijriDate(int Year, int Month, int Day);

public sealed class CalendarEvent
{
    public required string Title { get; init; }
    public required string Type { get; init; }     // Iran, AncientIran, International
    public required string Calendar { get; init; } // Persian, Hijri, Gregorian
    public required bool IsHoliday { get; init; }

    public string CategoryLabel => IsHoliday
        ? "تعطیل رسمی"
        : Type switch
        {
            "Iran" => Calendar == "Hijri" ? "مناسبت قمری" : "مناسبت ایران",
            "AncientIran" => "ایران باستان",
            "International" => "جهانی",
            _ => "مناسبت"
        };
}

public sealed class CalendarDayCell
{
    public required DateOnly GregorianDate { get; init; }
    public required ShamsiDate Shamsi { get; init; }
    public required HijriDate Hijri { get; init; }
    public required bool IsCurrentMonth { get; init; }
    public required bool IsToday { get; init; }
    public required bool IsFriday { get; init; }
    public required bool IsOfficialHoliday { get; init; }
    public required IReadOnlyList<CalendarEvent> Events { get; init; }

    public bool IsHoliday => IsFriday || IsOfficialHoliday;
    public bool HasEvents => Events.Count > 0;
    public bool IsSelected { get; set; }
    public string PersianDayText { get; init; } = "";
}

public sealed class DateConversionResult
{
    public required DateOnly Gregorian { get; init; }
    public required ShamsiDate Shamsi { get; init; }
    public required HijriDate Hijri { get; init; }
    public required string ShamsiNumeric { get; init; }
    public required string ShamsiLong { get; init; }
    public required string GregorianNumeric { get; init; }
    public required string GregorianLong { get; init; }
    public required string HijriNumeric { get; init; }
    public required string HijriLong { get; init; }
    public required string WeekdayPersian { get; init; }
    public required string WeekdayEnglish { get; init; }
    public required bool IsShamsiLeapYear { get; init; }
    public required string SeasonName { get; init; }
}

public sealed class AgeResult
{
    public required int Years { get; init; }
    public required int Months { get; init; }
    public required int Days { get; init; }
    public required int TotalDays { get; init; }
    public required int TotalWeeks { get; init; }
    public required int TotalMonths { get; init; }
    public required long TotalHours { get; init; }
    public required int DaysUntilNextBirthday { get; init; }
    public required string BirthWeekdayPersian { get; init; }
    public required string NextBirthdayWeekdayPersian { get; init; }
    public required string NextBirthdayShamsi { get; init; }
    public required string BirthSeason { get; init; }
    public required string PersianZodiac { get; init; }
}

public sealed class DateDiffResult
{
    public required bool IsReversed { get; init; }
    public required int Years { get; init; }
    public required int Months { get; init; }
    public required int Days { get; init; }
    public required int TotalDays { get; init; }
    public required int Weeks { get; init; }
    public required int RemainderDays { get; init; }
    public required long TotalHours { get; init; }
    public required int FridaysCount { get; init; }
    public required int OfficialHolidaysCount { get; init; }
    public required int WorkingDaysEstimate { get; init; }
}
