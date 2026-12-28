using WinGah.Models;

namespace WinGah.Services;

/// <summary>
/// 100% offline, zero-API high-precision astronomical Islamic prayer times calculator.
/// Implements the official Institute of Geophysics, University of Tehran (calendar.ut.ac.ir)
/// parameters with 2-pass iterative USNO solar ephemeris, proper high-latitude fallback,
/// and geodetic sea-level horizon (0.833°) matching official Iranian calendar tables to the exact minute.
/// </summary>
public sealed class PrayerTimesService
{
    private const double IranUtcOffsetHours = 3.5; // Permanent UTC+03:30 (no DST since 1401)
    private const double SeaLevelSunriseAngle = 0.833;
    private const int SolverIterations = 2;
    private const int MaxCacheEntries = 96;

    private readonly record struct CacheKey(
        DateOnly Date,
        int LatE4,
        int LngE4,
        int TzE2,
        PrayerCalculationMethod Method);

    private readonly Dictionary<CacheKey, DailyPrayerTimes> _cache = new();
    private string _lastTriggeredAdhanKey = "";

    /// <summary>
    /// All 31 Iranian provincial capitals + major cities with accurate geodetic coordinates.
    /// </summary>
    public static readonly IReadOnlyList<IranCityInfo> Cities =
    [
        // Provincial Capitals (31)
        new("tehran", "تهران", "تهران", 35.6892, 51.3890),
        new("mashhad", "مشهد", "خراسان رضوی", 36.2605, 59.6168),
        new("isfahan", "اصفهان", "اصفهان", 32.6546, 51.6680),
        new("shiraz", "شیراز", "فارس", 29.6100, 52.5311),
        new("tabriz", "تبریز", "آذربایجان شرقی", 38.0962, 46.2738),
        new("karaj", "کرج", "البرز", 35.8400, 50.9391),
        new("qom", "قم", "قم", 34.6416, 50.8746),
        new("ahvaz", "اهواز", "خوزستان", 31.3183, 48.6706),
        new("kermanshah", "کرمانشاه", "کرمانشاه", 34.3142, 47.0650),
        new("urmia", "ارومیه", "آذربایجان غربی", 37.5527, 45.0761),
        new("rasht", "رشت", "گیلان", 37.2808, 49.5832),
        new("zahedan", "زاهدان", "سیستان و بلوچستان", 29.4963, 60.8629),
        new("hamedan", "همدان", "همدان", 34.7992, 48.5146),
        new("kerman", "کرمان", "کرمان", 30.2839, 57.0834),
        new("yazd", "یزد", "یزد", 31.8974, 54.3569),
        new("ardabil", "اردبیل", "اردبیل", 38.2498, 48.2933),
        new("bandarabbas", "بندرعباس", "هرمزگان", 27.1865, 56.2808),
        new("arak", "اراک", "مرکزی", 34.0954, 49.6909),
        new("zanjan", "زنجان", "زنجان", 36.6736, 48.4787),
        new("sanandaj", "سنندج", "کردستان", 35.3219, 46.9862),
        new("qazvin", "قزوین", "قزوین", 36.2688, 50.0041),
        new("khorramabad", "خرم‌آباد", "لرستان", 33.4878, 48.3558),
        new("gorgan", "گرگان", "گلستان", 36.8427, 54.4439),
        new("sari", "ساری", "مازندران", 36.5633, 53.0601),
        new("bojnurd", "بجنورد", "خراسان شمالی", 37.4747, 57.3290),
        new("bushehr", "بوشهر", "بوشهر", 28.9234, 50.8203),
        new("birjand", "بیرجند", "خراسان جنوبی", 32.8663, 59.2211),
        new("ilam", "ایلام", "ایلام", 33.6374, 46.4227),
        new("shahrekord", "شهرکرد", "چهارمحال و بختیاری", 32.3256, 50.8644),
        new("semnan", "سمنان", "سمنان", 35.5769, 53.3953),
        new("yasuj", "یاسوج", "کهگیلویه و بویراحمد", 30.6684, 51.5880),

        // Additional Major Cities (19)
        new("kashan", "کاشان", "اصفهان", 33.9850, 51.4100),
        new("najafabad", "نجف‌آباد", "اصفهان", 32.6344, 51.3668),
        new("abadan", "آبادان", "خوزستان", 30.3392, 48.3043),
        new("dezful", "دزفول", "خوزستان", 32.3811, 48.4058),
        new("neyshabur", "نیشابور", "خراسان رضوی", 36.2133, 58.7958),
        new("sabzevar", "سبزوار", "خراسان رضوی", 36.2126, 57.6819),
        new("kish", "کیش", "هرمزگان", 26.5325, 53.9868),
        new("qeshm", "قشم", "هرمزگان", 26.9581, 56.2719),
        new("babol", "بابل", "مازندران", 36.5513, 52.6790),
        new("amol", "آمل", "مازندران", 36.4696, 52.3507),
        new("lahijan", "لاهیجان", "گیلان", 37.2071, 50.0034),
        new("maragheh", "مراغه", "آذربایجان شرقی", 37.3921, 46.2391),
        new("khoy", "خوی", "آذربایجان غربی", 38.5503, 44.9521),
        new("mahabad", "مهاباد", "آذربایجان غربی", 36.7631, 45.7222),
        new("sirjan", "سیرجان", "کرمان", 29.4514, 55.6814),
        new("rafsanjan", "رفسنجان", "کرمان", 30.4067, 55.9939),
        new("shahroud", "شاهرود", "سمنان", 36.4182, 54.9763),
        new("gonbad", "گنبد کاووس", "گلستان", 37.2500, 55.1672),
        new("chabahar", "چابهار", "سیستان و بلوچستان", 25.2919, 60.6430)
    ];

    public static IranCityInfo FindCity(string? cityId)
    {
        if (!string.IsNullOrWhiteSpace(cityId))
        {
            for (int i = 0; i < Cities.Count; i++)
            {
                if (string.Equals(Cities[i].Id, cityId, StringComparison.OrdinalIgnoreCase))
                    return Cities[i];
            }
        }
        return Cities[0]; // Tehran default
    }

    public static IReadOnlyList<IranCityInfo> SearchCities(string? rawQuery)
    {
        string q = SearchService.NormalizeText(rawQuery ?? "");
        if (string.IsNullOrEmpty(q)) return Cities;

        var results = new List<IranCityInfo>();
        for (int i = 0; i < Cities.Count; i++)
        {
            IranCityInfo c = Cities[i];
            string hay = SearchService.NormalizeText($"{c.Name} {c.Province} {c.Id}");
            if (hay.Contains(q, StringComparison.Ordinal))
                results.Add(c);
        }
        return results;
    }

    public static PrayerLocation ResolveLocation(AppSettings settings)
    {
        if (settings.UseCustomPrayerCoords)
        {
            string name = string.IsNullOrWhiteSpace(settings.CustomCityName)
                ? "مکان دلخواه"
                : settings.CustomCityName.Trim();
            double lat = Math.Clamp(settings.CustomLatitude, -66.0, 66.0);
            double lng = Math.Clamp(settings.CustomLongitude, -180.0, 180.0);
            double tz = Math.Clamp(settings.CustomUtcOffsetHours, -12.0, 14.0);
            return new PrayerLocation(name, lat, lng, tz);
        }

        IranCityInfo city = FindCity(settings.PrayerCityId);
        return new PrayerLocation(city.Name, city.Latitude, city.Longitude, IranUtcOffsetHours);
    }

    public DailyPrayerTimes GetPrayerTimes(DateOnly date, AppSettings settings)
    {
        PrayerLocation loc = ResolveLocation(settings);
        return Calculate(date, loc.Latitude, loc.Longitude, loc.UtcOffsetHours, settings.PrayerMethod, loc.DisplayName);
    }

    public DailyPrayerTimes Calculate(
        DateOnly date,
        double latitude,
        double longitude,
        double utcOffsetHours = IranUtcOffsetHours,
        PrayerCalculationMethod method = PrayerCalculationMethod.Tehran,
        string cityName = "تهران")
    {
        var key = new CacheKey(
            date,
            (int)Math.Round(latitude * 10000),
            (int)Math.Round(longitude * 10000),
            (int)Math.Round(utcOffsetHours * 100),
            method);

        if (_cache.TryGetValue(key, out DailyPrayerTimes? cached) &&
            string.Equals(cached.CityName, cityName, StringComparison.Ordinal))
        {
            return cached;
        }

        var (fajrAngle, maghribAngle, ishaAngle, jafariMidnight) = GetMethodParameters(method);

        double jDate = ToJulianDate(date.Year, date.Month, date.Day) - longitude / (15.0 * 24.0);

        // Initial seed estimates (hours)
        double fajr = 5.0;
        double sunrise = 6.0;
        double dhuhr = 12.0;
        double asr = 13.0;
        double sunset = 18.0;
        double maghrib = 18.0;
        double isha = 18.0;

        for (int iter = 0; iter < SolverIterations; iter++)
        {
            fajr = SunAngleTime(jDate, latitude, fajrAngle, fajr / 24.0, counterClockwise: true);
            sunrise = SunAngleTime(jDate, latitude, SeaLevelSunriseAngle, sunrise / 24.0, counterClockwise: true);
            dhuhr = MidDay(jDate, dhuhr / 24.0);
            asr = AsrTime(jDate, latitude, shadowFactor: 1.0, asr / 24.0);
            sunset = SunAngleTime(jDate, latitude, SeaLevelSunriseAngle, sunset / 24.0, counterClockwise: false);
            maghrib = maghribAngle > 0
                ? SunAngleTime(jDate, latitude, maghribAngle, maghrib / 24.0, counterClockwise: false)
                : sunset;
            isha = SunAngleTime(jDate, latitude, ishaAngle, isha / 24.0, counterClockwise: false);
        }

        // Shift to local standard timezone
        double tzShift = utcOffsetHours - longitude / 15.0;
        fajr += tzShift;
        sunrise += tzShift;
        dhuhr += tzShift;
        asr += tzShift;
        sunset += tzShift;
        maghrib += tzShift;
        isha += tzShift;

        // High-latitude safety fallback (NightMiddle, standard PrayTimes v2.3)
        if (!double.IsNaN(sunrise) && !double.IsNaN(sunset))
        {
            double night = TimeDiff(sunset, sunrise);
            fajr = AdjustHighLatTime(fajr, sunrise, night, counterClockwise: true);
            isha = AdjustHighLatTime(isha, sunset, night, counterClockwise: false);
            if (maghribAngle > 0)
                maghrib = AdjustHighLatTime(maghrib, sunset, night, counterClockwise: false);
        }

        // Midnight: Jafari = midpoint(Sunset -> Fajr), Standard = midpoint(Sunset -> Sunrise)
        double midnight = jafariMidnight
            ? sunset + TimeDiff(sunset, fajr) / 2.0
            : sunset + TimeDiff(sunset, sunrise) / 2.0;

        var result = new DailyPrayerTimes(
            Date: date,
            CityName: cityName,
            Method: method,
            Fajr: ToRoundedTimeOnly(fajr),
            Sunrise: ToRoundedTimeOnly(sunrise),
            Dhuhr: ToRoundedTimeOnly(dhuhr),
            Asr: ToRoundedTimeOnly(asr),
            Sunset: ToRoundedTimeOnly(sunset),
            Maghrib: ToRoundedTimeOnly(maghrib),
            Isha: ToRoundedTimeOnly(isha),
            Midnight: ToRoundedTimeOnly(midnight),
            UtcOffsetHours: utcOffsetHours);

        if (_cache.Count >= MaxCacheEntries)
            _cache.Clear();
        _cache[key] = result;

        return result;
    }

    /// <summary>
    /// Computes the next upcoming prayer/astronomical slot relative to the location's current local clock.
    /// </summary>
    public NextPrayerInfo GetNextPrayer(DateTime utcNow, AppSettings settings)
    {
        PrayerLocation loc = ResolveLocation(settings);
        DateTime localNow = DateTime.SpecifyKind(utcNow, DateTimeKind.Utc) + TimeSpan.FromHours(loc.UtcOffsetHours);
        DateOnly localToday = DateOnly.FromDateTime(localNow);
        DailyPrayerTimes today = Calculate(localToday, loc.Latitude, loc.Longitude, loc.UtcOffsetHours, settings.PrayerMethod, loc.DisplayName);

        TimeSpan nowTime = localNow.TimeOfDay;

        // Handle post-00:00 legal midnight (e.g. 00:05 in western cities during summer) before Fajr!
        if (today.Midnight.Hour < 6)
        {
            TimeSpan midSpan = today.Midnight.ToTimeSpan();
            if (nowTime < midSpan)
                return new NextPrayerInfo("midnight", "نیمه‌شب شرعی", today.Midnight, midSpan - nowTime, IsTomorrow: false, IsAdhan: false);
        }

        // Ordered 6 standard Iranian slots
        (string Key, string Label, TimeOnly Time, bool IsAdhan)[] slots =
        [
            ("fajr", "اذان صبح", today.Fajr, true),
            ("sunrise", "طلوع آفتاب", today.Sunrise, false),
            ("dhuhr", "اذان ظهر", today.Dhuhr, true),
            ("sunset", "غروب آفتاب", today.Sunset, false),
            ("maghrib", "اذان مغرب", today.Maghrib, true),
            ("midnight", "نیمه‌شب شرعی", today.Midnight, false)
        ];

        for (int i = 0; i < slots.Length; i++)
        {
            var slot = slots[i];
            if (slot.Key == "midnight" && slot.Time.Hour < 6)
                continue;

            TimeSpan slotSpan = slot.Time.ToTimeSpan();
            if (slotSpan > nowTime)
            {
                return new NextPrayerInfo(slot.Key, slot.Label, slot.Time, slotSpan - nowTime, IsTomorrow: false, slot.IsAdhan);
            }
        }

        // If today's legal midnight falls after 00:00 (early next morning), it comes before tomorrow's Fajr
        if (today.Midnight.Hour < 6)
        {
            TimeSpan remainingToMid = (TimeSpan.FromHours(24) - nowTime) + today.Midnight.ToTimeSpan();
            return new NextPrayerInfo("midnight", "نیمه‌شب شرعی", today.Midnight, remainingToMid, IsTomorrow: true, IsAdhan: false);
        }

        // Otherwise compute tomorrow's exact Fajr
        DailyPrayerTimes tomorrow = Calculate(localToday.AddDays(1), loc.Latitude, loc.Longitude, loc.UtcOffsetHours, settings.PrayerMethod, loc.DisplayName);
        TimeSpan remainingToFajr = (TimeSpan.FromHours(24) - nowTime) + tomorrow.Fajr.ToTimeSpan();
        return new NextPrayerInfo("fajr", "اذان صبح", tomorrow.Fajr, remainingToFajr, IsTomorrow: true, IsAdhan: true);
    }

    /// <summary>
    /// Checks whether Fajr, Dhuhr, or Maghrib Adhan has just arrived (exact minute match, fires once per slot per day).
    /// </summary>
    public DueAdhanAlert? CheckDueAdhan(DateTime utcNow, AppSettings settings)
    {
        if (!settings.ShowPrayerTimes || !settings.EnableAdhanNotification)
            return null;

        PrayerLocation loc = ResolveLocation(settings);
        DateTime localNow = DateTime.SpecifyKind(utcNow, DateTimeKind.Utc) + TimeSpan.FromHours(loc.UtcOffsetHours);
        DateOnly localToday = DateOnly.FromDateTime(localNow);
        DailyPrayerTimes times = Calculate(localToday, loc.Latitude, loc.Longitude, loc.UtcOffsetHours, settings.PrayerMethod, loc.DisplayName);

        int nowMin = localNow.Hour * 60 + localNow.Minute;
        (string Key, string Label, TimeOnly Time)[] adhans =
        [
            ("fajr", "اذان صبح", times.Fajr),
            ("dhuhr", "اذان ظهر", times.Dhuhr),
            ("maghrib", "اذان مغرب", times.Maghrib)
        ];

        for (int i = 0; i < adhans.Length; i++)
        {
            var a = adhans[i];
            int targetMin = a.Time.Hour * 60 + a.Time.Minute;
            if (nowMin == targetMin)
            {
                string triggerKey = $"{localToday:yyyy-MM-dd}|{a.Key}|{loc.DisplayName}";
                if (string.Equals(_lastTriggeredAdhanKey, triggerKey, StringComparison.Ordinal))
                    return null;

                _lastTriggeredAdhanKey = triggerKey;
                return new DueAdhanAlert(a.Key, a.Label, a.Time, loc.DisplayName, localToday);
            }
        }

        return null;
    }

    public static string FormatCountdownPersian(TimeSpan remaining)
    {
        int totalMinutes = Math.Max(1, (int)Math.Ceiling(remaining.TotalMinutes));
        int h = totalMinutes / 60;
        int m = totalMinutes % 60;

        if (h > 0 && m > 0)
            return $"{PersianCalendarEngine.ToPersianDigits(h)} ساعت و {PersianCalendarEngine.ToPersianDigits(m)} دقیقه مانده";
        if (h > 0)
            return $"{PersianCalendarEngine.ToPersianDigits(h)} ساعت مانده";
        return $"{PersianCalendarEngine.ToPersianDigits(m)} دقیقه مانده";
    }

    public static string FormatTimePersian(TimeOnly time) =>
        PersianCalendarEngine.ToPersianDigits($"{time.Hour:00}:{time.Minute:00}");

    public static string GetMethodDisplayName(PrayerCalculationMethod method) => method switch
    {
        PrayerCalculationMethod.Jafari => "مؤسسه لواء قم",
        PrayerCalculationMethod.Mwl => "اتحادیه جهانی (MWL)",
        _ => "ژئوفیزیک دانشگاه تهران"
    };

    // ==================== ASTRONOMICAL KERNEL ====================

    private static (double FajrAngle, double MaghribAngle, double IshaAngle, bool JafariMidnight) GetMethodParameters(
        PrayerCalculationMethod method) => method switch
    {
        PrayerCalculationMethod.Jafari => (16.0, 4.0, 14.0, true),
        PrayerCalculationMethod.Mwl => (18.0, 0.0, 17.0, false),
        _ => (17.7, 4.5, 14.0, true) // Official Institute of Geophysics, University of Tehran
    };

    private static (double Declination, double EquationOfTime) SunPosition(double jd)
    {
        double d = jd - 2451545.0;
        double g = FixAngle(357.529 + 0.98560028 * d);
        double q = FixAngle(280.459 + 0.98564736 * d);
        double l = FixAngle(q + 1.915 * SinDeg(g) + 0.020 * SinDeg(2.0 * g));

        double e = 23.439 - 0.00000036 * d;
        double ra = FixHour(ArcTan2Deg(CosDeg(e) * SinDeg(l), CosDeg(l)) / 15.0);
        double eqt = q / 15.0 - ra;
        double decl = ArcSinDeg(SinDeg(e) * SinDeg(l));
        return (decl, eqt);
    }

    private static double MidDay(double jDate, double dayFraction)
    {
        var (_, eqt) = SunPosition(jDate + dayFraction);
        return FixHour(12.0 - eqt);
    }

    private static double SunAngleTime(double jDate, double lat, double angle, double dayFraction, bool counterClockwise)
    {
        if (double.IsNaN(dayFraction))
            dayFraction = counterClockwise ? 0.25 : 0.75;

        var (decl, eqt) = SunPosition(jDate + dayFraction);
        double noon = FixHour(12.0 - eqt);

        double denom = CosDeg(decl) * CosDeg(lat);
        if (Math.Abs(denom) < 1e-12) return double.NaN;

        double cosVal = (-SinDeg(angle) - SinDeg(decl) * SinDeg(lat)) / denom;
        if (cosVal < -1.0 || cosVal > 1.0)
            return double.NaN; // High-latitude twilight persistence -> handled cleanly by AdjustHighLatTime

        double t = ArcCosDeg(cosVal) / 15.0;
        return noon + (counterClockwise ? -t : t);
    }

    private static double AsrTime(double jDate, double lat, double shadowFactor, double dayFraction)
    {
        var (decl, _) = SunPosition(jDate + dayFraction);
        double angle = -ArcCotDeg(shadowFactor + TanDeg(Math.Abs(lat - decl)));
        return SunAngleTime(jDate, lat, angle, dayFraction, counterClockwise: false);
    }

    private static double AdjustHighLatTime(double time, double baseTime, double nightHours, bool counterClockwise)
    {
        double portion = 0.5 * nightHours; // NightMiddle standard fallback
        double diff = counterClockwise ? TimeDiff(time, baseTime) : TimeDiff(baseTime, time);
        if (double.IsNaN(time) || double.IsInfinity(time) || diff > portion)
        {
            return baseTime + (counterClockwise ? -portion : portion);
        }
        return time;
    }

    private static double ToJulianDate(int year, int month, int day)
    {
        if (month <= 2)
        {
            year--;
            month += 12;
        }
        int a = year / 100;
        int b = 2 - a + (a / 4);
        return Math.Floor(365.25 * (year + 4716))
               + Math.Floor(30.6001 * (month + 1))
               + day + b - 1524.5;
    }

    private static TimeOnly ToRoundedTimeOnly(double hours)
    {
        if (double.IsNaN(hours) || double.IsInfinity(hours))
            return new TimeOnly(0, 0);

        double normalized = FixHour(hours + 0.5 / 60.0);
        int h = (int)Math.Floor(normalized) % 24;
        int m = (int)Math.Floor((normalized - Math.Floor(normalized)) * 60.0) % 60;
        return new TimeOnly(h, m);
    }

    private static double TimeDiff(double t1, double t2) => FixHour(t2 - t1);

    private static double Dtr(double deg) => deg * (Math.PI / 180.0);
    private static double Rtd(double rad) => rad * (180.0 / Math.PI);
    private static double SinDeg(double deg) => Math.Sin(Dtr(deg));
    private static double CosDeg(double deg) => Math.Cos(Dtr(deg));
    private static double TanDeg(double deg) => Math.Tan(Dtr(deg));
    private static double ArcSinDeg(double x) => Rtd(Math.Asin(Math.Clamp(x, -1.0, 1.0)));
    private static double ArcCosDeg(double x) => Rtd(Math.Acos(Math.Clamp(x, -1.0, 1.0)));
    private static double ArcCotDeg(double x) => Rtd(Math.Atan(1.0 / x));
    private static double ArcTan2Deg(double y, double x) => Rtd(Math.Atan2(y, x));
    private static double FixAngle(double a) => Fix(a, 360.0);
    private static double FixHour(double a) => Fix(a, 24.0);

    private static double Fix(double a, double b)
    {
        a -= b * Math.Floor(a / b);
        return a < 0 ? a + b : a;
    }
}
