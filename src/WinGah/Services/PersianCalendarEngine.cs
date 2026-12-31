using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using WinGah.Models;

namespace WinGah.Services;

public sealed class PersianCalendarEngine
{
    private readonly PersianCalendar _persian = new();
    private readonly UmAlQuraCalendar _umAlQura = new();

    private readonly object _hijriLoadLock = new();
    private readonly List<HijriMonthEntry> _iranHijriTable = [];
    private readonly Dictionary<(int Year, int Month), int> _hijriLookup = [];
    private volatile bool _hijriTableLoaded;

    private readonly record struct HijriMonthEntry(int Year, int Month, DateOnly StartDate);

    public static readonly string[] PersianMonths =
    [
        "", "فروردین", "اردیبهشت", "خرداد", "تیر", "مرداد", "شهریور",
        "مهر", "آبان", "آذر", "دی", "بهمن", "اسفند"
    ];

    public static readonly string[] HijriMonths =
    [
        "", "محرم", "صفر", "ربیع‌الاول", "ربیع‌الثانی", "جمادی‌الاول", "جمادی‌الثانی",
        "رجب", "شعبان", "رمضان", "شوال", "ذی‌القعده", "ذی‌الحجه"
    ];

    public static readonly string[] GregorianMonthsEnglish =
    [
        "", "January", "February", "March", "April", "May", "June",
        "July", "August", "September", "October", "November", "December"
    ];

    public static readonly string[] GregorianMonthsShortEnglish =
    [
        "", "Jan", "Feb", "Mar", "Apr", "May", "Jun",
        "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"
    ];

    public static readonly string[] GregorianMonthsPersian =
    [
        "", "ژانویه", "فوریه", "مارس", "آوریل", "مه", "ژوئن",
        "ژوئیه", "اوت", "سپتامبر", "اکتبر", "نوامبر", "دسامبر"
    ];

    public static readonly string[] PersianZodiacs =
    [
        "", "فروردین (حمل)", "اردیبهشت (ثور)", "خرداد (جوزا)",
        "تیر (سرطان)", "مرداد (اسد)", "شهریور (سنبله)",
        "مهر (میزان)", "آبان (عقرب)", "آذر (قوس)",
        "دی (جدی)", "بهمن (دلو)", "اسفند (حوت)"
    ];

    public PersianCalendarEngine()
    {
        // Hijri table (qamari_iran.txt) is loaded lazily on first Hijri query to keep boot RAM minimal.
    }

    private void EnsureIranHijriTableLoaded()
    {
        if (_hijriTableLoaded) return;
        lock (_hijriLoadLock)
        {
            if (_hijriTableLoaded) return;
            LoadIranHijriTable();
            _hijriTableLoaded = true;
        }
    }

    private void LoadIranHijriTable()
    {
        Assembly asm = Assembly.GetExecutingAssembly();
        string? resName = asm.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith("qamari_iran.txt", StringComparison.OrdinalIgnoreCase));
        if (resName is null) return;

        using Stream? stream = asm.GetManifestResourceStream(resName);
        if (stream is null) return;
        using var reader = new StreamReader(stream, Encoding.UTF8);

        while (reader.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;

            string[] ym = parts[0].Split('/');
            if (ym.Length != 2) continue;
            if (!int.TryParse(ym[0], out int hy) || !int.TryParse(ym[1], out int hm)) continue;
            if (!DateOnly.TryParseExact(parts[1], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly gDate))
                continue;

            int idx = _iranHijriTable.Count;
            _iranHijriTable.Add(new HijriMonthEntry(hy, hm, gDate));
            _hijriLookup[(hy, hm)] = idx;
        }
    }

    // --- Digit helpers ---

    /// <summary>
    /// Controls whether UI numbers across WinGah (clocks, dates, calendar grid, prayer times,
    /// taskbar clock, tray badge, and settings) render with Persian digits (۰-۹) or Latin digits (0-9).
    /// </summary>
    public static bool UsePersianDigits { get; set; } = true;

    /// <summary>
    /// Controls whether displayed clocks and times use 24-hour (17:32) or 12-hour (5:32 ب.ظ / 5:32 PM) format.
    /// </summary>
    public static bool Use24HourClock { get; set; } = true;

    public static string GetClockPeriodLabel(int hour24)
    {
        bool isPm = hour24 >= 12;
        return UsePersianDigits
            ? (isPm ? "ب.ظ" : "ق.ظ")
            : (isPm ? "PM" : "AM");
    }

    /// <summary>
    /// Formats a clock time honoring both Use24HourClock and UsePersianDigits.
    /// Set includePeriod = false for narrow vertical/compact taskbar modes or separate period badges.
    /// </summary>
    public static string FormatClockTime(int hour24, int minute, int? second = null, bool includePeriod = true)
    {
        if (Use24HourClock)
        {
            string raw = second.HasValue
                ? $"{hour24:00}:{minute:00}:{second.Value:00}"
                : $"{hour24:00}:{minute:00}";
            return ToPersianDigits(raw);
        }

        int hour12 = hour24 % 12;
        if (hour12 == 0) hour12 = 12;

        string digits = second.HasValue
            ? $"{hour12}:{minute:00}:{second.Value:00}"
            : $"{hour12}:{minute:00}";
        digits = ToPersianDigits(digits);

        if (!includePeriod)
            return digits;

        string period = GetClockPeriodLabel(hour24);
        return UsePersianDigits
            ? $"{digits} {period}"
            : $"\u202A\u200E{digits} {period}\u200E\u202C";
    }

    public static string ToPersianDigits(string input)
    {
        if (string.IsNullOrEmpty(input)) return input;
        if (!UsePersianDigits)
            return ToEnglishDigits(input);

        var sb = new StringBuilder(input.Length);
        foreach (char c in input)
        {
            sb.Append(c is >= '0' and <= '9' ? (char)(c - '0' + '\u06F0') : c);
        }
        return sb.ToString();
    }

    public static string ToPersianDigits(int value, string? format = null)
    {
        string s = format is null
            ? value.ToString(CultureInfo.InvariantCulture)
            : value.ToString(format, CultureInfo.InvariantCulture);
        return UsePersianDigits ? ToPersianDigits(s) : s;
    }

    public static string ToEnglishDigits(string input)
    {
        if (string.IsNullOrEmpty(input)) return input;
        bool hasNonLatinDigit = false;
        for (int i = 0; i < input.Length; i++)
        {
            char ch = input[i];
            if (ch is (>= '\u06F0' and <= '\u06F9') or (>= '\u0660' and <= '\u0669'))
            {
                hasNonLatinDigit = true;
                break;
            }
        }
        if (!hasNonLatinDigit) return input;

        var sb = new StringBuilder(input.Length);
        foreach (char c in input)
        {
            if (c is >= '\u06F0' and <= '\u06F9')
                sb.Append((char)(c - '\u06F0' + '0'));
            else if (c is >= '\u0660' and <= '\u0669')
                sb.Append((char)(c - '\u0660' + '0'));
            else
                sb.Append(c);
        }
        return sb.ToString();
    }

    // --- Persian / Shamsi conversions ---

    public ShamsiDate ToShamsi(DateOnly date)
    {
        DateTime dt = date.ToDateTime(TimeOnly.MinValue);
        return new ShamsiDate(_persian.GetYear(dt), _persian.GetMonth(dt), _persian.GetDayOfMonth(dt));
    }

    public DateOnly FromShamsi(int year, int month, int day)
    {
        DateTime dt = _persian.ToDateTime(year, month, day, 0, 0, 0, 0);
        return DateOnly.FromDateTime(dt);
    }

    public bool TryFromShamsi(int year, int month, int day, out DateOnly result)
    {
        result = default;
        if (year is < 1 or > 9377 || month is < 1 or > 12) return false;
        int maxDays = GetDaysInShamsiMonth(year, month);
        if (day < 1 || day > maxDays) return false;
        try
        {
            result = FromShamsi(year, month, day);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public int GetDaysInShamsiMonth(int year, int month) => _persian.GetDaysInMonth(year, month);

    public int GetDaysInShamsiYear(int year) => _persian.GetDaysInYear(year);

    public bool IsShamsiLeapYear(int year) => _persian.IsLeapYear(year);

    public int GetDayOfShamsiYear(ShamsiDate s)
    {
        int total = s.Day;
        for (int m = 1; m < s.Month; m++)
            total += GetDaysInShamsiMonth(s.Year, m);
        return total;
    }

    public static SeasonKind GetSeasonForShamsiMonth(int month) => month switch
    {
        >= 1 and <= 3 => SeasonKind.Spring,
        >= 4 and <= 6 => SeasonKind.Summer,
        >= 7 and <= 9 => SeasonKind.Autumn,
        _ => SeasonKind.Winter
    };

    public static string GetSeasonName(int shamsiMonth) => GetSeasonForShamsiMonth(shamsiMonth) switch
    {
        SeasonKind.Spring => "بهار",
        SeasonKind.Summer => "تابستان",
        SeasonKind.Autumn => "پاییز",
        _ => "زمستان"
    };

    public static string GetPersianWeekday(DayOfWeek dow) => dow switch
    {
        DayOfWeek.Saturday => "شنبه",
        DayOfWeek.Sunday => "یکشنبه",
        DayOfWeek.Monday => "دوشنبه",
        DayOfWeek.Tuesday => "سه‌شنبه",
        DayOfWeek.Wednesday => "چهارشنبه",
        DayOfWeek.Thursday => "پنجشنبه",
        DayOfWeek.Friday => "جمعه",
        _ => ""
    };

    public static string GetEnglishWeekday(DayOfWeek dow) => dow.ToString();

    /// <summary>
    /// Column index 0..6 in a Persian Saturday-first calendar week.
    /// </summary>
    public static int GetPersianWeekdayIndex(DayOfWeek dow) => dow switch
    {
        DayOfWeek.Saturday => 0,
        DayOfWeek.Sunday => 1,
        DayOfWeek.Monday => 2,
        DayOfWeek.Tuesday => 3,
        DayOfWeek.Wednesday => 4,
        DayOfWeek.Thursday => 5,
        DayOfWeek.Friday => 6,
        _ => 0
    };

    // --- Official Iranian Hijri conversions (table + UmAlQura fallback + offset) ---

    public HijriDate ToHijri(DateOnly gregorian, int dayOffset = 0)
    {
        EnsureIranHijriTableLoaded();
        DateOnly adjusted = gregorian.AddDays(dayOffset);

        if (_iranHijriTable.Count >= 2)
        {
            DateOnly first = _iranHijriTable[0].StartDate;
            DateOnly lastStart = _iranHijriTable[^1].StartDate;
            DateOnly lastEnd = lastStart.AddDays(29); // Last recorded month covers ~30 days

            if (adjusted >= first && adjusted <= lastEnd)
            {
                int lo = 0, hi = _iranHijriTable.Count - 1;
                while (lo <= hi)
                {
                    int mid = (lo + hi) >> 1;
                    if (_iranHijriTable[mid].StartDate <= adjusted)
                        lo = mid + 1;
                    else
                        hi = mid - 1;
                }

                if (hi >= 0)
                {
                    var entry = _iranHijriTable[hi];
                    int day = adjusted.DayNumber - entry.StartDate.DayNumber + 1;
                    if (day is >= 1 and <= 30)
                        return new HijriDate(entry.Year, entry.Month, day);
                }
            }
        }

        // Fallback to UmAlQuraCalendar (covering 1900..2077) or HijriCalendar
        try
        {
            DateTime dt = adjusted.ToDateTime(TimeOnly.MinValue);
            return new HijriDate(_umAlQura.GetYear(dt), _umAlQura.GetMonth(dt), _umAlQura.GetDayOfMonth(dt));
        }
        catch
        {
            var fallback = new HijriCalendar();
            DateTime dt = adjusted.ToDateTime(TimeOnly.MinValue);
            return new HijriDate(fallback.GetYear(dt), fallback.GetMonth(dt), fallback.GetDayOfMonth(dt));
        }
    }

    public int GetDaysInHijriMonth(int year, int month)
    {
        EnsureIranHijriTableLoaded();
        if (_hijriLookup.TryGetValue((year, month), out int idx) && idx + 1 < _iranHijriTable.Count)
        {
            int diff = _iranHijriTable[idx + 1].StartDate.DayNumber - _iranHijriTable[idx].StartDate.DayNumber;
            if (diff is 29 or 30) return diff;
        }

        try
        {
            return _umAlQura.GetDaysInMonth(year, month);
        }
        catch
        {
            return month % 2 == 1 ? 30 : 29;
        }
    }

    public bool TryFromHijri(int year, int month, int day, int dayOffset, out DateOnly result)
    {
        EnsureIranHijriTableLoaded();
        result = default;
        if (year is < 1 or > 2000 || month is < 1 or > 12 || day is < 1 or > 30) return false;

        int maxDays = GetDaysInHijriMonth(year, month);
        if (day > maxDays) return false;

        if (_hijriLookup.TryGetValue((year, month), out int idx))
        {
            result = _iranHijriTable[idx].StartDate.AddDays(day - 1 - dayOffset);
            return true;
        }

        try
        {
            DateTime dt = _umAlQura.ToDateTime(year, month, day, 0, 0, 0, 0);
            result = DateOnly.FromDateTime(dt).AddDays(-dayOffset);
            return true;
        }
        catch
        {
            try
            {
                var fallback = new HijriCalendar();
                DateTime dt = fallback.ToDateTime(year, month, day, 0, 0, 0, 0);
                result = DateOnly.FromDateTime(dt).AddDays(-dayOffset);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    // --- Formatting helpers ---

    public string FormatShamsiNumeric(ShamsiDate s) =>
        $"{ToPersianDigits(s.Year, "0000")}/{ToPersianDigits(s.Month, "00")}/{ToPersianDigits(s.Day, "00")}";

    public string FormatShamsiShort(ShamsiDate s) =>
        $"{ToPersianDigits(s.Day)} {PersianMonths[s.Month]} {ToPersianDigits(s.Year)}";

    public string FormatShamsiLong(DateOnly gregorian, ShamsiDate s) =>
        $"{GetPersianWeekday(gregorian.DayOfWeek)}، {ToPersianDigits(s.Day)} {PersianMonths[s.Month]} {ToPersianDigits(s.Year)}";

    public string FormatTaskbarDate(DateOnly gregorian, ShamsiDate s, TaskbarDateFormat fmt) => fmt switch
    {
        TaskbarDateFormat.ShortPersian => $"{ToPersianDigits(s.Day)} {PersianMonths[s.Month]} {ToPersianDigits(s.Year)}",
        TaskbarDateFormat.WeekdayAndShort => $"{GetPersianWeekday(gregorian.DayOfWeek)} {ToPersianDigits(s.Day)} {PersianMonths[s.Month]}",
        _ => FormatShamsiNumeric(s)
    };

    public string FormatHijriNumeric(HijriDate h) =>
        $"{ToPersianDigits(h.Year, "0000")}/{ToPersianDigits(h.Month, "00")}/{ToPersianDigits(h.Day, "00")}";

    public string FormatHijriLong(HijriDate h) =>
        $"{ToPersianDigits(h.Day)} {HijriMonths[h.Month]} {ToPersianDigits(h.Year)}";

    public string FormatGregorianNumeric(DateOnly g) =>
        g.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public string FormatGregorianLong(DateOnly g) =>
        $"{g.Day} {GregorianMonthsEnglish[g.Month]} {g.Year}";

    public DateConversionResult ConvertFromGregorian(DateOnly g, int hijriOffset = 0)
    {
        ShamsiDate s = ToShamsi(g);
        HijriDate h = ToHijri(g, hijriOffset);
        return new DateConversionResult
        {
            Gregorian = g,
            Shamsi = s,
            Hijri = h,
            ShamsiNumeric = FormatShamsiNumeric(s),
            ShamsiLong = FormatShamsiLong(g, s),
            GregorianNumeric = FormatGregorianNumeric(g),
            GregorianLong = FormatGregorianLong(g),
            HijriNumeric = FormatHijriNumeric(h),
            HijriLong = FormatHijriLong(h),
            WeekdayPersian = GetPersianWeekday(g.DayOfWeek),
            WeekdayEnglish = GetEnglishWeekday(g.DayOfWeek),
            IsShamsiLeapYear = IsShamsiLeapYear(s.Year),
            SeasonName = GetSeasonName(s.Month)
        };
    }

    // --- Age & Date Difference ---

    public AgeResult CalculateAge(DateOnly birthDate, DateOnly referenceDate)
    {
        if (birthDate > referenceDate)
            (birthDate, referenceDate) = (referenceDate, birthDate);

        ShamsiDate bShamsi = ToShamsi(birthDate);
        ShamsiDate rShamsi = ToShamsi(referenceDate);

        int years = rShamsi.Year - bShamsi.Year;
        int months = rShamsi.Month - bShamsi.Month;
        int days = rShamsi.Day - bShamsi.Day;

        if (days < 0)
        {
            months--;
            int prevMonth = rShamsi.Month == 1 ? 12 : rShamsi.Month - 1;
            int prevYear = rShamsi.Month == 1 ? rShamsi.Year - 1 : rShamsi.Year;
            days += GetDaysInShamsiMonth(prevYear, prevMonth);
        }

        if (months < 0)
        {
            years--;
            months += 12;
        }

        int totalDays = referenceDate.DayNumber - birthDate.DayNumber;

        // Next birthday in Shamsi calendar
        int nextBYear = rShamsi.Year;
        int bDayForYear = Math.Min(bShamsi.Day, GetDaysInShamsiMonth(nextBYear, bShamsi.Month));
        DateOnly nextBDate = FromShamsi(nextBYear, bShamsi.Month, bDayForYear);
        if (nextBDate <= referenceDate)
        {
            nextBYear++;
            bDayForYear = Math.Min(bShamsi.Day, GetDaysInShamsiMonth(nextBYear, bShamsi.Month));
            nextBDate = FromShamsi(nextBYear, bShamsi.Month, bDayForYear);
        }

        int daysUntil = nextBDate.DayNumber - referenceDate.DayNumber;
        ShamsiDate nextBShamsi = ToShamsi(nextBDate);

        return new AgeResult
        {
            Years = years,
            Months = months,
            Days = days,
            TotalDays = totalDays,
            TotalWeeks = totalDays / 7,
            TotalMonths = years * 12 + months,
            TotalHours = (long)totalDays * 24L,
            DaysUntilNextBirthday = daysUntil,
            BirthWeekdayPersian = GetPersianWeekday(birthDate.DayOfWeek),
            NextBirthdayWeekdayPersian = GetPersianWeekday(nextBDate.DayOfWeek),
            NextBirthdayShamsi = FormatShamsiShort(nextBShamsi),
            BirthSeason = GetSeasonName(bShamsi.Month),
            PersianZodiac = PersianZodiacs[bShamsi.Month]
        };
    }

    public DateDiffResult CalculateDifference(
        DateOnly start,
        DateOnly end,
        EventsRepository? eventsRepo = null,
        int hijriOffset = 0)
    {
        bool reversed = start > end;
        DateOnly a = reversed ? end : start;
        DateOnly b = reversed ? start : end;

        ShamsiDate sa = ToShamsi(a);
        ShamsiDate sb = ToShamsi(b);

        int years = sb.Year - sa.Year;
        int months = sb.Month - sa.Month;
        int days = sb.Day - sa.Day;

        if (days < 0)
        {
            months--;
            int prevMonth = sb.Month == 1 ? 12 : sb.Month - 1;
            int prevYear = sb.Month == 1 ? sb.Year - 1 : sb.Year;
            days += GetDaysInShamsiMonth(prevYear, prevMonth);
        }

        if (months < 0)
        {
            years--;
            months += 12;
        }

        int totalDays = b.DayNumber - a.DayNumber;
        int fridays = 0;
        int officialNonFridayHolidays = 0;

        // Fast-path exact Friday count; count official holidays if range <= 4000 days (~11 years)
        if (totalDays <= 4000)
        {
            for (int i = 0; i < totalDays; i++)
            {
                DateOnly cur = a.AddDays(i);
                if (cur.DayOfWeek == DayOfWeek.Friday)
                {
                    fridays++;
                }
                else if (eventsRepo is not null && eventsRepo.IsOfficialHoliday(cur, hijriOffset))
                {
                    officialNonFridayHolidays++;
                }
            }
        }
        else
        {
            fridays = totalDays / 7;
            int rem = totalDays % 7;
            for (int i = 0; i < rem; i++)
            {
                if (a.AddDays(i).DayOfWeek == DayOfWeek.Friday) fridays++;
            }
        }

        int workingDays = Math.Max(0, totalDays - fridays - officialNonFridayHolidays);

        return new DateDiffResult
        {
            IsReversed = reversed,
            Years = years,
            Months = months,
            Days = days,
            TotalDays = totalDays,
            Weeks = totalDays / 7,
            RemainderDays = totalDays % 7,
            TotalHours = (long)totalDays * 24L,
            FridaysCount = fridays,
            OfficialHolidaysCount = officialNonFridayHolidays,
            WorkingDaysEstimate = workingDays
        };
    }
}
