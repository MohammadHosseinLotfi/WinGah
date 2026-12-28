namespace WinGah.Models;

public sealed class DateNoteItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public int ShamsiYear { get; set; }
    public int ShamsiMonth { get; set; }
    public int ShamsiDay { get; set; }

    public string Title { get; set; } = "";
    public string Body { get; set; } = "";

    public bool HasReminder { get; set; }
    public int ReminderHour { get; set; } = 9;
    public int ReminderMinute { get; set; } = 0;
    public bool RepeatYearly { get; set; }

    public bool IsCompleted { get; set; }
    /// <summary>
    /// Stores the last Shamsi date key ("YYYY-MM-DD") this reminder already triggered on,
    /// preventing duplicate alerts on the same day while still allowing yearly repeats next year.
    /// </summary>
    public string LastTriggeredKey { get; set; } = "";
    /// <summary>
    /// For yearly repeating items, tracks the last Shamsi year marked completed so next year resets cleanly.
    /// </summary>
    public int CompletedYear { get; set; }

    /// <summary>
    /// True when this reminder reached its scheduled time while Do Not Disturb / Quiet Hours was active
    /// and has not yet been acknowledged or completed by the user.
    /// </summary>
    public bool IsMissedUnread { get; set; }

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public bool IsCompletedForDate(ShamsiDate date)
    {
        if (RepeatYearly)
            return CompletedYear == date.Year;
        return IsCompleted;
    }

    public bool MatchesDate(ShamsiDate date)
    {
        if (RepeatYearly)
            return ShamsiMonth == date.Month && ShamsiDay == date.Day && date.Year >= ShamsiYear;
        return ShamsiYear == date.Year && ShamsiMonth == date.Month && ShamsiDay == date.Day;
    }
}

public sealed record UpcomingNoteEntry(
    DateNoteItem Note,
    DateOnly NextGregorianDate,
    ShamsiDate NextShamsiDate,
    int DaysFromToday);
