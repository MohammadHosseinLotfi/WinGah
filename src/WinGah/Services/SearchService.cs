using System.Text;
using WinGah.Models;

namespace WinGah.Services;

public enum SearchScope
{
    All = 0,
    Events = 1,
    Notes = 2
}

public sealed record SearchResultItem(
    bool IsNote,
    string Title,
    string Subtitle,
    string BadgeText,
    string BadgeKind, // "holiday" | "iran" | "ancient" | "intl" | "reminder" | "note"
    ShamsiDate ShamsiDate,
    DateOnly GregorianDate,
    int DaysFromToday,
    bool IsHoliday,
    DateNoteItem? Note = null);

public sealed record SearchQueryOutput(
    IReadOnlyList<SearchResultItem> Items,
    int TotalMatchCount,
    bool IsShowingSuggestions);

public sealed class SearchService
{
    private const int MaxResults = 60;
    private const int HorizonDays = 366;

    private readonly PersianCalendarEngine _calendar;
    private readonly EventsRepository _events;
    private readonly NotesRepository _notes;

    private readonly record struct IndexedEvent(
        DateOnly GregorianDate,
        ShamsiDate ShamsiDate,
        CalendarEvent Event,
        string NormalizedText,
        string CompactText,
        string NormalizedTitle,
        string CompactTitle);

    private DateOnly _cachedToday;
    private int _cachedHijriOffset;
    private bool _cachedIncludeAncient;
    private bool _cachedIncludeIntl;
    private bool _hasCache;
    private readonly List<IndexedEvent> _eventIndex = [];

    public static readonly string[] QuickSuggestions =
    [
        "تعطیل رسمی",
        "نوروز",
        "عید فطر",
        "یلدا",
        "تولد"
    ];

    public SearchService(
        PersianCalendarEngine calendar,
        EventsRepository events,
        NotesRepository notes)
    {
        _calendar = calendar;
        _events = events;
        _notes = notes;
    }

    public SearchQueryOutput Search(
        string? rawQuery,
        SearchScope scope,
        DateOnly iranToday,
        int hijriOffset,
        bool includeAncient,
        bool includeIntl)
    {
        EnsureEventIndex(iranToday, hijriOffset, includeAncient, includeIntl);

        string normQuery = NormalizeText(rawQuery ?? "");
        bool isEmpty = string.IsNullOrEmpty(normQuery);

        // When query is empty: show upcoming official holidays / notes neatly as an instant overview
        if (isEmpty)
        {
            var suggested = new List<SearchResultItem>(24);

            if (scope is SearchScope.All or SearchScope.Notes)
            {
                var upcomingNotes = _notes.GetFilteredEntries(iranToday, _calendar, filterMode: 1);
                foreach (var entry in upcomingNotes.Take(scope == SearchScope.Notes ? MaxResults : 4))
                {
                    suggested.Add(CreateNoteResult(entry.Note, entry.NextShamsiDate, entry.NextGregorianDate, entry.DaysFromToday));
                }
            }

            if (scope is SearchScope.All or SearchScope.Events)
            {
                var seenHolidayKeys = new HashSet<(DateOnly, string)>();
                int holidayLimit = scope == SearchScope.Events ? 16 : 10;
                int added = 0;

                for (int i = 0; i < _eventIndex.Count && added < holidayLimit; i++)
                {
                    IndexedEvent ie = _eventIndex[i];
                    if (!ie.Event.IsHoliday) continue;
                    if (!seenHolidayKeys.Add((ie.GregorianDate, ie.Event.Title))) continue;

                    suggested.Add(CreateEventResult(ie, iranToday));
                    added++;
                }
            }

            return new SearchQueryOutput(suggested, suggested.Count, IsShowingSuggestions: true);
        }

        // Tokenized AND search with Arabic/Persian & ZWNJ normalization
        string[] tokens = normQuery.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string compactQuery = StripSpaces(normQuery);

        var matches = new List<(int Rank, int SortDay, int PastFlag, SearchResultItem Item)>();

        // Special quick filter: "تعطیل رسمی" or "تعطیل" / "تعطیلات" highlights all official holidays in the next year
        bool wantsOfficialHolidays =
            normQuery is "تعطیل" or "تعطیلات" or "تعطیل رسمی" or "تعطیلات رسمی";

        if (scope is SearchScope.All or SearchScope.Notes)
        {
            var allNotes = _notes.GetFilteredEntries(iranToday, _calendar, filterMode: 2);
            foreach (var entry in allNotes)
            {
                string monthName = PersianCalendarEngine.PersianMonths[entry.NextShamsiDate.Month];
                string rawCombined = $"{entry.Note.Title} {entry.Note.Body} {monthName} {entry.NextShamsiDate.Day} {entry.NextShamsiDate.Year} {(entry.Note.HasReminder ? "یادآور" : "یادداشت")} {(entry.Note.RepeatYearly ? "سالانه" : "")}";
                string normCombined = NormalizeText(rawCombined);
                string compactCombined = StripSpaces(normCombined);
                string normTitle = NormalizeText(entry.Note.Title);

                if (MatchesTokens(tokens, compactQuery, normCombined, compactCombined))
                {
                    int rank = ComputeRank(normQuery, compactQuery, normTitle, StripSpaces(normTitle));
                    int pastFlag = entry.DaysFromToday < 0 ? 1 : 0;
                    int sortDay = entry.DaysFromToday < 0 ? -entry.DaysFromToday : entry.DaysFromToday;
                    matches.Add((rank, sortDay, pastFlag, CreateNoteResult(entry.Note, entry.NextShamsiDate, entry.NextGregorianDate, entry.DaysFromToday)));
                }
            }
        }

        if (scope is SearchScope.All or SearchScope.Events)
        {
            var seenEventKeys = new HashSet<(DateOnly, string)>();

            for (int i = 0; i < _eventIndex.Count; i++)
            {
                IndexedEvent ie = _eventIndex[i];
                bool matched = wantsOfficialHolidays
                    ? ie.Event.IsHoliday
                    : MatchesTokens(tokens, compactQuery, ie.NormalizedText, ie.CompactText);

                if (!matched) continue;
                if (!seenEventKeys.Add((ie.GregorianDate, ie.Event.Title))) continue;

                int daysDiff = ie.GregorianDate.DayNumber - iranToday.DayNumber;
                int rank = wantsOfficialHolidays
                    ? 0
                    : ComputeRank(normQuery, compactQuery, ie.NormalizedTitle, ie.CompactTitle);

                matches.Add((rank, daysDiff, 0, CreateEventResult(ie, iranToday)));
            }
        }

        int total = matches.Count;
        var ordered = matches
            .OrderBy(m => m.PastFlag)
            .ThenBy(m => m.Rank)
            .ThenBy(m => m.SortDay)
            .ThenByDescending(m => m.Item.IsHoliday)
            .Take(MaxResults)
            .Select(m => m.Item)
            .ToList();

        return new SearchQueryOutput(ordered, total, IsShowingSuggestions: false);
    }

    private void EnsureEventIndex(DateOnly iranToday, int hijriOffset, bool includeAncient, bool includeIntl)
    {
        if (_hasCache &&
            _cachedToday == iranToday &&
            _cachedHijriOffset == hijriOffset &&
            _cachedIncludeAncient == includeAncient &&
            _cachedIncludeIntl == includeIntl)
        {
            return;
        }

        _eventIndex.Clear();
        for (int offset = 0; offset < HorizonDays; offset++)
        {
            DateOnly g = iranToday.AddDays(offset);
            var dayEvents = _events.GetEventsForDate(g, hijriOffset, includeAncient, includeIntl);
            if (dayEvents.Count == 0) continue;

            ShamsiDate s = _calendar.ToShamsi(g);
            HijriDate h = _calendar.ToHijri(g, hijriOffset);
            string monthName = PersianCalendarEngine.PersianMonths[s.Month];
            string hijriMonthName = PersianCalendarEngine.HijriMonths[h.Month];

            for (int i = 0; i < dayEvents.Count; i++)
            {
                CalendarEvent ev = dayEvents[i];
                string normTitle = NormalizeText(ev.Title);
                string compactTitle = StripSpaces(normTitle);
                string normAll = NormalizeText($"{ev.Title} {ev.CategoryLabel} {monthName} {s.Day} {s.Year} {hijriMonthName} {h.Day}");
                string compactAll = StripSpaces(normAll);

                _eventIndex.Add(new IndexedEvent(g, s, ev, normAll, compactAll, normTitle, compactTitle));
            }
        }

        _cachedToday = iranToday;
        _cachedHijriOffset = hijriOffset;
        _cachedIncludeAncient = includeAncient;
        _cachedIncludeIntl = includeIntl;
        _hasCache = true;
    }

    private static bool MatchesTokens(string[] tokens, string compactQuery, string normText, string compactText)
    {
        bool allTokens = true;
        for (int i = 0; i < tokens.Length; i++)
        {
            if (!normText.Contains(tokens[i], StringComparison.Ordinal))
            {
                allTokens = false;
                break;
            }
        }
        if (allTokens) return true;

        // Fallback: allows matching across ZWNJ / missing spaces (e.g. "چهارشنبهسوری" -> "چهارشنبه‌سوری")
        return compactQuery.Length >= 2 && compactText.Contains(compactQuery, StringComparison.Ordinal);
    }

    private static int ComputeRank(string normQuery, string compactQuery, string normTitle, string compactTitle)
    {
        if (normTitle == normQuery || compactTitle == compactQuery) return 0;
        if (normTitle.StartsWith(normQuery, StringComparison.Ordinal) || compactTitle.StartsWith(compactQuery, StringComparison.Ordinal)) return 1;
        if (normTitle.Contains(normQuery, StringComparison.Ordinal) || compactTitle.Contains(compactQuery, StringComparison.Ordinal)) return 2;
        return 3;
    }

    private SearchResultItem CreateEventResult(IndexedEvent ie, DateOnly iranToday)
    {
        int daysDiff = ie.GregorianDate.DayNumber - iranToday.DayNumber;
        string kind = ie.Event.IsHoliday
            ? "holiday"
            : ie.Event.Type switch
            {
                "AncientIran" => "ancient",
                "International" => "intl",
                _ => "iran"
            };

        return new SearchResultItem(
            IsNote: false,
            Title: ie.Event.Title,
            Subtitle: FormatDateSubtitle(ie.ShamsiDate, daysDiff),
            BadgeText: ie.Event.CategoryLabel,
            BadgeKind: kind,
            ShamsiDate: ie.ShamsiDate,
            GregorianDate: ie.GregorianDate,
            DaysFromToday: daysDiff,
            IsHoliday: ie.Event.IsHoliday);
    }

    private SearchResultItem CreateNoteResult(DateNoteItem note, ShamsiDate shamsi, DateOnly greg, int daysDiff)
    {
        string subtitle = FormatDateSubtitle(shamsi, daysDiff);
        if (note.HasReminder)
        {
            string time = PersianCalendarEngine.ToPersianDigits($"{note.ReminderHour:00}:{note.ReminderMinute:00}");
            subtitle = $"{subtitle}  •  {time} تهران";
        }
        else if (!string.IsNullOrWhiteSpace(note.Body))
        {
            subtitle = $"{subtitle}  •  {note.Body.Replace('\n', ' ').Trim()}";
        }

        return new SearchResultItem(
            IsNote: true,
            Title: note.Title,
            Subtitle: subtitle,
            BadgeText: note.HasReminder ? "یادآور" : "یادداشت",
            BadgeKind: note.HasReminder ? "reminder" : "note",
            ShamsiDate: shamsi,
            GregorianDate: greg,
            DaysFromToday: daysDiff,
            IsHoliday: false,
            Note: note);
    }

    private string FormatDateSubtitle(ShamsiDate s, int daysDiff)
    {
        string rel = daysDiff switch
        {
            0 => "امروز",
            1 => "فردا",
            -1 => "دیروز",
            > 1 => $"{PersianCalendarEngine.ToPersianDigits(daysDiff)} روز دیگر",
            _ => $"{PersianCalendarEngine.ToPersianDigits(-daysDiff)} روز پیش"
        };
        return $"{_calendar.FormatShamsiShort(s)}  •  {rel}";
    }

    /// <summary>
    /// Normalizes Persian/Arabic characters, digits, diacritics, and ZWNJ for fast forgiving offline search.
    /// </summary>
    public static string NormalizeText(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return "";

        var sb = new StringBuilder(input.Length);
        bool prevSpace = true;

        foreach (char raw in input)
        {
            char c = raw;

            // Remove Arabic diacritics & tatweel
            if (c is >= '\u064B' and <= '\u065F' || c == '\u0670' || c == '\u0640')
                continue;

            // Normalize Arabic / Persian letters & digits
            c = c switch
            {
                '\u064A' or '\u0649' or '\u0626' => 'ی', // ي / ى / ئ -> ی
                '\u0643' => 'ک',                          // ك -> ک
                '\u0629' or '\u06C0' => 'ه',              // ة / ۀ -> ه
                '\u0623' or '\u0625' or '\u0622' => 'ا',  // أ / إ / آ -> ا
                '\u0624' => 'و',                          // ؤ -> و
                >= '\u06F0' and <= '\u06F9' => (char)(c - '\u06F0' + '0'),
                >= '\u0660' and <= '\u0669' => (char)(c - '\u0660' + '0'),
                '\u200C' or '\u200D' or '\u200F' or '\u200E' or '\u00A0' => ' ', // ZWNJ / ZWJ / BiDi marks -> space
                _ => char.ToLowerInvariant(c)
            };

            if (char.IsWhiteSpace(c))
            {
                if (!prevSpace)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }
            }
            else if (char.IsLetterOrDigit(c))
            {
                sb.Append(c);
                prevSpace = false;
            }
            else
            {
                if (!prevSpace)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }
            }
        }

        if (sb.Length > 0 && sb[^1] == ' ')
            sb.Length--;

        return sb.ToString();
    }

    private static string StripSpaces(string normalized)
    {
        if (string.IsNullOrEmpty(normalized)) return "";
        return normalized.Replace(" ", "", StringComparison.Ordinal);
    }
}
