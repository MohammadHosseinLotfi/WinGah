using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using WinGah.Models;

namespace WinGah.Services;

public sealed class EventsRepository
{
    private sealed class RawEvent
    {
        [JsonPropertyName("title")] public string Title { get; set; } = "";
        [JsonPropertyName("type")] public string Type { get; set; } = "";
        [JsonPropertyName("calendar")] public string Calendar { get; set; } = "";
        [JsonPropertyName("rule")] public string Rule { get; set; } = "simple";
        [JsonPropertyName("holiday")] public bool Holiday { get; set; }
        [JsonPropertyName("month")] public int Month { get; set; }
        [JsonPropertyName("day")] public int Day { get; set; }
        [JsonPropertyName("year")] public int Year { get; set; }
        [JsonPropertyName("nth")] public int Nth { get; set; }
        [JsonPropertyName("weekday")] public int Weekday { get; set; }
        [JsonPropertyName("offset")] public int Offset { get; set; }
    }

    private readonly PersianCalendarEngine _calendar;
    private readonly object _loadLock = new();
    private readonly Dictionary<(int Month, int Day), List<CalendarEvent>> _persianSimple = [];
    private readonly Dictionary<(int Month, int Day), List<CalendarEvent>> _hijriSimple = [];
    private readonly Dictionary<(int Month, int Day), List<CalendarEvent>> _gregorianSimple = [];
    private readonly List<RawEvent> _dynamicRules = [];
    private volatile bool _isLoaded;

    public EventsRepository(PersianCalendarEngine calendar)
    {
        _calendar = calendar;
    }

    private void EnsureLoaded()
    {
        if (_isLoaded) return;
        lock (_loadLock)
        {
            if (_isLoaded) return;
            LoadEmbeddedEvents();
            _isLoaded = true;
        }
    }

    private void LoadEmbeddedEvents()
    {
        Assembly asm = Assembly.GetExecutingAssembly();
        string? resName = asm.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith("iran_events.json", StringComparison.OrdinalIgnoreCase));
        if (resName is null) return;

        using Stream? stream = asm.GetManifestResourceStream(resName);
        if (stream is null) return;

        List<RawEvent>? items = JsonSerializer.Deserialize<List<RawEvent>>(stream);
        if (items is null) return;

        foreach (RawEvent raw in items)
        {
            if (raw.Rule == "simple")
            {
                var ev = new CalendarEvent
                {
                    Title = raw.Title,
                    Type = raw.Type,
                    Calendar = raw.Calendar,
                    IsHoliday = raw.Holiday
                };

                var dict = raw.Calendar switch
                {
                    "Persian" => _persianSimple,
                    "Hijri" => _hijriSimple,
                    "Gregorian" => _gregorianSimple,
                    _ => null
                };
                if (dict is null) continue;

                var key = (raw.Month, raw.Day);
                if (!dict.TryGetValue(key, out List<CalendarEvent>? list))
                {
                    list = [];
                    dict[key] = list;
                }
                list.Add(ev);
            }
            else
            {
                _dynamicRules.Add(raw);
            }
        }
    }

    public bool IsOfficialHoliday(DateOnly date, int hijriOffset = 0)
    {
        var events = GetEventsForDate(date, hijriOffset, includeAncient: false, includeInternational: false);
        for (int i = 0; i < events.Count; i++)
        {
            if (events[i].IsHoliday) return true;
        }
        return false;
    }

    public IReadOnlyList<CalendarEvent> GetEventsForDate(
        DateOnly date,
        int hijriOffset = 0,
        bool includeAncient = true,
        bool includeInternational = true)
    {
        EnsureLoaded();
        ShamsiDate shamsi = _calendar.ToShamsi(date);
        HijriDate hijri = _calendar.ToHijri(date, hijriOffset);
        var result = new List<CalendarEvent>(4);

        AddMatching(_persianSimple, (shamsi.Month, shamsi.Day), includeAncient, includeInternational, result);
        AddMatching(_hijriSimple, (hijri.Month, hijri.Day), includeAncient, includeInternational, result);
        AddMatching(_gregorianSimple, (date.Month, date.Day), includeAncient, includeInternational, result);

        foreach (RawEvent rule in _dynamicRules)
        {
            if (!IsTypeAllowed(rule.Type, includeAncient, includeInternational))
                continue;

            if (MatchesDynamicRule(rule, date, shamsi, hijri, hijriOffset))
            {
                result.Add(new CalendarEvent
                {
                    Title = rule.Title,
                    Type = rule.Type,
                    Calendar = rule.Calendar,
                    IsHoliday = rule.Holiday
                });
            }
        }

        // Holidays first, then Iran, then AncientIran, then International
        result.Sort((a, b) =>
        {
            int hc = b.IsHoliday.CompareTo(a.IsHoliday);
            if (hc != 0) return hc;
            return GetTypePriority(a.Type).CompareTo(GetTypePriority(b.Type));
        });

        return result;
    }

    private static int GetTypePriority(string type) => type switch
    {
        "Iran" => 0,
        "AncientIran" => 1,
        "International" => 2,
        _ => 3
    };

    private static bool IsTypeAllowed(string type, bool includeAncient, bool includeInternational) => type switch
    {
        "Iran" => true,
        "AncientIran" => includeAncient,
        "International" => includeInternational,
        _ => false
    };

    private static void AddMatching(
        Dictionary<(int Month, int Day), List<CalendarEvent>> source,
        (int Month, int Day) key,
        bool includeAncient,
        bool includeInternational,
        List<CalendarEvent> target)
    {
        if (!source.TryGetValue(key, out List<CalendarEvent>? list)) return;
        for (int i = 0; i < list.Count; i++)
        {
            CalendarEvent ev = list[i];
            if (IsTypeAllowed(ev.Type, includeAncient, includeInternational))
                target.Add(ev);
        }
    }

    private bool MatchesDynamicRule(RawEvent r, DateOnly g, ShamsiDate s, HijriDate h, int hijriOffset)
    {
        switch (r.Rule)
        {
            case "single event":
                return r.Calendar switch
                {
                    "Persian" => s.Year == r.Year && s.Month == r.Month && s.Day == r.Day,
                    "Hijri" => h.Year == r.Year && h.Month == r.Month && h.Day == r.Day,
                    "Gregorian" => g.Year == r.Year && g.Month == r.Month && g.Day == r.Day,
                    _ => false
                };

            case "end of month":
                return r.Calendar switch
                {
                    "Persian" => s.Month == r.Month && s.Day == _calendar.GetDaysInShamsiMonth(s.Year, s.Month),
                    "Hijri" => h.Month == r.Month && h.Day == _calendar.GetDaysInHijriMonth(h.Year, h.Month),
                    "Gregorian" => g.Month == r.Month && g.Day == DateTime.DaysInMonth(g.Year, g.Month),
                    _ => false
                };

            case "nth weekday of month":
                {
                    DateOnly check = r.Offset == 0 ? g : g.AddDays(-r.Offset);
                    // events.json weekday: 1=Sun..7=Sat == (int)DayOfWeek + 1
                    if (((int)check.DayOfWeek) + 1 != r.Weekday) return false;

                    int month, day;
                    if (r.Calendar == "Persian")
                    {
                        var cs = _calendar.ToShamsi(check);
                        month = cs.Month;
                        day = cs.Day;
                    }
                    else if (r.Calendar == "Hijri")
                    {
                        var ch = _calendar.ToHijri(check, hijriOffset);
                        month = ch.Month;
                        day = ch.Day;
                    }
                    else
                    {
                        month = check.Month;
                        day = check.Day;
                    }

                    if (month != r.Month) return false;
                    int occurrence = ((day - 1) / 7) + 1;
                    return occurrence == r.Nth;
                }

            case "last weekday of month":
                {
                    DateOnly check = r.Offset == 0 ? g : g.AddDays(-r.Offset);
                    if (((int)check.DayOfWeek) + 1 != r.Weekday) return false;

                    int month, day, daysInMonth;
                    if (r.Calendar == "Persian")
                    {
                        var cs = _calendar.ToShamsi(check);
                        month = cs.Month;
                        day = cs.Day;
                        daysInMonth = _calendar.GetDaysInShamsiMonth(cs.Year, cs.Month);
                    }
                    else if (r.Calendar == "Hijri")
                    {
                        var ch = _calendar.ToHijri(check, hijriOffset);
                        month = ch.Month;
                        day = ch.Day;
                        daysInMonth = _calendar.GetDaysInHijriMonth(ch.Year, ch.Month);
                    }
                    else
                    {
                        month = check.Month;
                        day = check.Day;
                        daysInMonth = DateTime.DaysInMonth(check.Year, check.Month);
                    }

                    return month == r.Month && day + 7 > daysInMonth;
                }

            case "nth day from":
                {
                    if (r.Calendar == "Gregorian")
                    {
                        DateOnly anchor = new DateOnly(g.Year, r.Month, r.Day).AddDays(r.Nth - 1);
                        return anchor == g;
                    }
                    if (r.Calendar == "Persian")
                    {
                        DateOnly anchor = _calendar.FromShamsi(s.Year, r.Month, r.Day).AddDays(r.Nth - 1);
                        return anchor == g;
                    }
                    return false;
                }

            default:
                return false;
        }
    }
}
