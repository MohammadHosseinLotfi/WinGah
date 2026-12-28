namespace WinGah.Models;

public enum PrayerCalculationMethod
{
    /// <summary>Institute of Geophysics, University of Tehran (Official Iran standard: Fajr 17.7°, Maghrib 4.5°, Isha 14°, Jafari Midnight)</summary>
    Tehran = 0,
    /// <summary>Shia Ithna-Ashari, Leva Institute, Qum (Fajr 16°, Maghrib 4°, Isha 14°, Jafari Midnight)</summary>
    Jafari = 1,
    /// <summary>Muslim World League (Fajr 18°, Maghrib Sunset, Isha 17°, Standard Midnight)</summary>
    Mwl = 2
}

public sealed record IranCityInfo(
    string Id,
    string Name,
    string Province,
    double Latitude,
    double Longitude);

public sealed record PrayerLocation(
    string DisplayName,
    double Latitude,
    double Longitude,
    double UtcOffsetHours);

public sealed record DailyPrayerTimes(
    DateOnly Date,
    string CityName,
    PrayerCalculationMethod Method,
    TimeOnly Fajr,
    TimeOnly Sunrise,
    TimeOnly Dhuhr,
    TimeOnly Asr,
    TimeOnly Sunset,
    TimeOnly Maghrib,
    TimeOnly Isha,
    TimeOnly Midnight,
    double UtcOffsetHours);

public sealed record NextPrayerInfo(
    string Key,
    string Label,
    TimeOnly Time,
    TimeSpan Remaining,
    bool IsTomorrow,
    bool IsAdhan);

public sealed record DueAdhanAlert(
    string Key,
    string Label,
    TimeOnly Time,
    string CityName,
    DateOnly LocalDate);
