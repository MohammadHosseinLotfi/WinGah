using System.IO;
using System.Text.Json;
using WinGah.Models;

namespace WinGah.Services;

public sealed class NotesRepository
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true
    };

    private sealed class SnoozeEntry
    {
        public required DateNoteItem Note { get; init; }
        public required DateTime FireAtIranTime { get; set; }
    }

    private readonly string _notesPath;
    private readonly List<DateNoteItem> _items = [];
    private readonly Dictionary<string, SnoozeEntry> _snoozed = [];

    public event Action? NotesChanged;

    public IReadOnlyList<DateNoteItem> AllItems => _items;

    public NotesRepository(string? customPath = null)
    {
        if (!string.IsNullOrWhiteSpace(customPath))
        {
            _notesPath = customPath;
            string? dir = Path.GetDirectoryName(customPath);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
        }
        else
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WinGah");
            Directory.CreateDirectory(dir);
            _notesPath = Path.Combine(dir, "notes.json");
        }

        Load();
    }

    private void Load()
    {
        _items.Clear();
        try
        {
            if (File.Exists(_notesPath))
            {
                string json = File.ReadAllText(_notesPath);
                var loaded = JsonSerializer.Deserialize<List<DateNoteItem>>(json, JsonOpts);
                if (loaded is not null)
                    _items.AddRange(loaded);
            }
        }
        catch
        {
            // Keep empty resilient list
        }
    }

    private void Save()
    {
        try
        {
            string tempPath = _notesPath + ".tmp";
            string json = JsonSerializer.Serialize(_items, JsonOpts);
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, _notesPath, overwrite: true);
        }
        catch
        {
            // Best-effort persistence
        }
    }

    public void AddOrUpdate(DateNoteItem item)
    {
        item.IsMissedUnread = false;
        int idx = _items.FindIndex(x => x.Id == item.Id);
        if (idx >= 0)
        {
            _items[idx] = item;
        }
        else
        {
            _items.Add(item);
        }
        _snoozed.Remove(item.Id);
        Save();
        NotesChanged?.Invoke();
    }

    public void Delete(string id)
    {
        int removed = _items.RemoveAll(x => x.Id == id);
        _snoozed.Remove(id);
        if (removed > 0)
        {
            Save();
            NotesChanged?.Invoke();
        }
    }

    public void SetCompleted(string id, ShamsiDate contextDate, bool completed)
    {
        DateNoteItem? item = _items.FirstOrDefault(x => x.Id == id);
        if (item is null) return;

        if (item.RepeatYearly)
        {
            item.CompletedYear = completed ? contextDate.Year : 0;
        }
        else
        {
            item.IsCompleted = completed;
        }

        if (completed)
        {
            item.IsMissedUnread = false;
            _snoozed.Remove(id);
        }

        Save();
        NotesChanged?.Invoke();
    }

    public int MissedUnreadCount
    {
        get
        {
            int count = 0;
            for (int i = 0; i < _items.Count; i++)
            {
                if (_items[i].IsMissedUnread) count++;
            }
            return count;
        }
    }

    public bool HasMissedUnread()
    {
        for (int i = 0; i < _items.Count; i++)
        {
            if (_items[i].IsMissedUnread) return true;
        }
        return false;
    }

    public void ClearMissedUnread(string? id = null)
    {
        bool dirty = false;
        for (int i = 0; i < _items.Count; i++)
        {
            if (_items[i].IsMissedUnread && (id is null || _items[i].Id == id))
            {
                _items[i].IsMissedUnread = false;
                dirty = true;
            }
        }
        if (dirty)
        {
            Save();
            NotesChanged?.Invoke();
        }
    }

    public void Snooze(string id, DateTime iranNow, int minutes = 10)
    {
        DateNoteItem? item = _items.FirstOrDefault(x => x.Id == id);
        if (item is null) return;
        _snoozed[id] = new SnoozeEntry
        {
            Note = item,
            FireAtIranTime = iranNow.AddMinutes(minutes)
        };
    }

    public IReadOnlyList<DateNoteItem> GetForDate(ShamsiDate date)
    {
        var list = _items
            .Where(x => x.MatchesDate(date))
            .OrderBy(x => x.IsCompletedForDate(date))
            .ThenByDescending(x => x.HasReminder)
            .ThenBy(x => x.HasReminder ? x.ReminderHour * 60 + x.ReminderMinute : 9999)
            .ThenBy(x => x.CreatedAtUtc)
            .ToList();
        return list;
    }

    public bool HasAnyOnDate(ShamsiDate date)
    {
        for (int i = 0; i < _items.Count; i++)
        {
            if (_items[i].MatchesDate(date)) return true;
        }
        return false;
    }

    public bool HasActiveTodayItems(ShamsiDate today)
    {
        for (int i = 0; i < _items.Count; i++)
        {
            var item = _items[i];
            if (item.MatchesDate(today) && !item.IsCompletedForDate(today))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Fast allocation-free, disk-free pre-check used by the 1-second timer before querying OS DND state.
    /// </summary>
    public bool HasPotentialDueReminders(DateTime iranNow, ShamsiDate iranToday)
    {
        if (_snoozed.Count > 0)
        {
            foreach (var kv in _snoozed)
            {
                if (iranNow >= kv.Value.FireAtIranTime)
                    return true;
            }
        }

        if (_items.Count == 0) return false;

        string todayKey = $"{iranToday.Year:0000}-{iranToday.Month:00}-{iranToday.Day:00}";
        int nowMinutes = iranNow.Hour * 60 + iranNow.Minute;

        for (int i = 0; i < _items.Count; i++)
        {
            DateNoteItem item = _items[i];
            if (!item.HasReminder) continue;
            if (!item.MatchesDate(iranToday)) continue;
            if (item.IsCompletedForDate(iranToday)) continue;
            if (string.Equals(item.LastTriggeredKey, todayKey, StringComparison.Ordinal)) continue;

            int delta = nowMinutes - (item.ReminderHour * 60 + item.ReminderMinute);
            if (delta is >= 0 and <= 5)
                return true;
        }

        return false;
    }

    public bool ContainsItem(string id)
    {
        for (int i = 0; i < _items.Count; i++)
        {
            if (_items[i].Id == id) return true;
        }
        return false;
    }

    /// <summary>
    /// Checks all reminders strictly against Iran (Tehran) time (UTC+03:30) plus active snoozes.
    /// Triggers if current Tehran time is within [scheduled, scheduled + 5 min] and hasn't fired today yet.
    /// When <paramref name="markAsMissedUnread"/> is true (e.g. DND active), records due reminders silently so none are lost.
    /// </summary>
    public List<DateNoteItem> CheckDueReminders(DateTime iranNow, ShamsiDate iranToday, bool markAsMissedUnread = false)
    {
        var due = new List<DateNoteItem>();
        string todayKey = $"{iranToday.Year:0000}-{iranToday.Month:00}-{iranToday.Day:00}";
        int nowMinutes = iranNow.Hour * 60 + iranNow.Minute;
        bool dirty = false;

        // 1. Check active snoozes first
        if (_snoozed.Count > 0)
        {
            List<string>? firedSnoozes = null;
            foreach (var kv in _snoozed)
            {
                if (iranNow >= kv.Value.FireAtIranTime)
                {
                    due.Add(kv.Value.Note);
                    if (markAsMissedUnread)
                    {
                        kv.Value.Note.IsMissedUnread = true;
                        dirty = true;
                    }
                    firedSnoozes ??= [];
                    firedSnoozes.Add(kv.Key);
                }
            }
            if (firedSnoozes is not null)
            {
                foreach (string k in firedSnoozes) _snoozed.Remove(k);
            }
        }

        // 2. Check scheduled Tehran-time reminders for today
        for (int i = 0; i < _items.Count; i++)
        {
            DateNoteItem item = _items[i];
            if (!item.HasReminder) continue;
            if (!item.MatchesDate(iranToday)) continue;
            if (item.IsCompletedForDate(iranToday)) continue;
            if (string.Equals(item.LastTriggeredKey, todayKey, StringComparison.Ordinal)) continue;

            int targetMinutes = item.ReminderHour * 60 + item.ReminderMinute;
            int delta = nowMinutes - targetMinutes;
            if (delta is >= 0 and <= 5)
            {
                item.LastTriggeredKey = todayKey;
                if (markAsMissedUnread)
                    item.IsMissedUnread = true;
                dirty = true;
                if (!due.Contains(item))
                    due.Add(item);
            }
        }

        if (dirty)
        {
            Save();
            if (markAsMissedUnread) NotesChanged?.Invoke();
        }
        return due;
    }

    public void MarkItemsAsMissedUnread(IEnumerable<DateNoteItem> items)
    {
        bool dirty = false;
        foreach (var item in items)
        {
            if (!item.IsMissedUnread)
            {
                item.IsMissedUnread = true;
                dirty = true;
            }
        }
        if (dirty)
        {
            Save();
            NotesChanged?.Invoke();
        }
    }

    public List<UpcomingNoteEntry> GetFilteredEntries(DateOnly iranToday, PersianCalendarEngine cal, int filterMode)
    {
        // filterMode: 0 = Today, 1 = Upcoming (today + future), 2 = All
        ShamsiDate todayShamsi = cal.ToShamsi(iranToday);
        var entries = new List<UpcomingNoteEntry>(_items.Count);

        foreach (DateNoteItem item in _items)
        {
            DateOnly occGreg;
            ShamsiDate occShamsi;

            if (item.RepeatYearly)
            {
                int year = Math.Max(todayShamsi.Year, item.ShamsiYear);
                int day = Math.Min(item.ShamsiDay, cal.GetDaysInShamsiMonth(year, item.ShamsiMonth));
                occGreg = cal.FromShamsi(year, item.ShamsiMonth, day);
                if (occGreg < iranToday)
                {
                    year++;
                    day = Math.Min(item.ShamsiDay, cal.GetDaysInShamsiMonth(year, item.ShamsiMonth));
                    occGreg = cal.FromShamsi(year, item.ShamsiMonth, day);
                }
                occShamsi = new ShamsiDate(year, item.ShamsiMonth, day);
            }
            else
            {
                if (!cal.TryFromShamsi(item.ShamsiYear, item.ShamsiMonth, item.ShamsiDay, out occGreg))
                    continue;
                occShamsi = new ShamsiDate(item.ShamsiYear, item.ShamsiMonth, item.ShamsiDay);
            }

            int daysDiff = occGreg.DayNumber - iranToday.DayNumber;

            if (filterMode == 0 && daysDiff != 0 && !item.IsMissedUnread) continue;
            if (filterMode == 1 && daysDiff < 0 && !item.IsMissedUnread) continue;

            entries.Add(new UpcomingNoteEntry(item, occGreg, occShamsi, daysDiff));
        }

        return entries
            .OrderBy(e => e.Note.IsCompletedForDate(e.NextShamsiDate))
            .ThenByDescending(e => e.Note.IsMissedUnread)
            .ThenBy(e => e.DaysFromToday < 0 ? 1 : 0)
            .ThenBy(e => e.DaysFromToday < 0 ? -e.DaysFromToday : e.DaysFromToday)
            .ThenBy(e => e.Note.HasReminder ? e.Note.ReminderHour * 60 + e.Note.ReminderMinute : 9999)
            .ToList();
    }
}
