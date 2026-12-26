using System.Globalization;

namespace Melody;

internal sealed class ReminderPreferences
{
    public List<Reminder> Items { get; set; } = [];
    public bool SoundEnabled { get; set; } = true;
}

internal sealed class Reminder
{
    public string Message { get; set; } = "";
    public int IntervalMinutes { get; set; }
    public DateTimeOffset NextUtc { get; set; }

    internal static bool ValidInterval(int minutes) => minutes is >= 1 and <= 10080;

    internal void Reschedule(DateTimeOffset now, int? snoozeMinutes = null) =>
        NextUtc = now.ToUniversalTime().AddMinutes(snoozeMinutes ?? IntervalMinutes);

    internal string CardText(DateTimeOffset now, bool due)
    {
        var title = new StringInfo(Message);
        var text = title.LengthInTextElements > 24 ? title.SubstringByTextElements(0, 23) + "…" : Message;
        if (due) return $"Due · {text}";

        var minutes = Math.Max(1L, (long)Math.Ceiling((NextUtc - now).TotalMinutes));
        var remaining = minutes switch
        {
            < 60 => $"{minutes}m",
            < 1440 => $"{minutes / 60}h {minutes % 60}m",
            _ => $"{minutes / 1440}d {minutes % 1440 / 60}h"
        };
        return $"In {remaining} · {text}";
    }
}
