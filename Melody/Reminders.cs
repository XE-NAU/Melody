using System.Globalization;
using System.IO;
using System.Windows.Threading;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage.Streams;

namespace Melody;

// The reminders kept in the settings file.
internal sealed class ReminderPreferences
{
    public List<Reminder> Items { get; set; } = [];
}

// A short message that pops up at a certain time, once or again and again.
public sealed class Reminder
{
    public string Message { get; set; } = "";
    // When it is due next.
    public DateTimeOffset Next { get; set; }
    // 0 means once, 1440 means every day at the same time, anything between is that many minutes.
    public int RepeatMinutes { get; set; }
    public bool Enabled { get; set; } = true;
}

// The rules for when reminders go off. Each one is given the current time, so it can be checked without waiting.
internal static class ReminderRules
{
    internal const int MaxMessage = 120;
    internal const int MaxMinutes = 1440;
    internal const int Daily = 1440;
    internal static readonly TimeSpan SnoozeTime = TimeSpan.FromMinutes(10);
    // A repeating reminder that goes off later than this has missed its moment, for example while the PC was asleep.
    private static readonly TimeSpan Late = TimeSpan.FromSeconds(30);
    // A due time further away than this, in the past or the future, is taken as damaged.
    private static readonly TimeSpan Furthest = TimeSpan.FromDays(366);

    // The message as it is kept: one line, no spaces around it, not longer than the limit.
    internal static string Tidy(string? message)
    {
        string text = (message ?? "").ReplaceLineEndings(" ").Trim();
        return text.Length > MaxMessage ? text[..MaxMessage].TrimEnd() : text;
    }

    // Tidies reminders read from the settings file: drops empty ones and repairs values that make no sense.
    internal static void CleanUp(List<Reminder> items, DateTimeOffset now)
    {
        items.RemoveAll(item => item is null || Tidy(item.Message).Length == 0);
        foreach (var item in items)
        {
            item.Message = Tidy(item.Message);
            item.RepeatMinutes = Math.Clamp(item.RepeatMinutes, 0, MaxMinutes);
            // A reminder saved by an older version arrives without a due time. It gets one interval from now, or an hour.
            if ((item.Next - now).Duration() > Furthest)
                item.Next = now.AddMinutes(item.RepeatMinutes > 0 ? item.RepeatMinutes : 60);
        }
    }

    // The reminders that should go off now, the one that has waited longest first.
    internal static List<Reminder> Due(IEnumerable<Reminder> items, DateTimeOffset now) =>
        items.Where(item => item.Enabled && item.Next <= now).OrderBy(item => item.Next).ToList();

    // The switched-on reminder that is due soonest.
    internal static Reminder? Upcoming(IEnumerable<Reminder> items) =>
        items.Where(item => item.Enabled).MinBy(item => item.Next);

    // When a repeating reminder that was due at the given time comes back. A time still ahead is kept.
    // Slots that were missed are skipped, so a reminder never goes off several times in a row.
    internal static DateTimeOffset NextSlot(DateTimeOffset due, int repeatMinutes, DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        if (repeatMinutes <= 0 || due > now) return due;
        if (repeatMinutes == Daily)
        {
            // Daily keeps the time on the clock, also across a change to or from summer time.
            zone ??= TimeZoneInfo.Local;
            var time = TimeZoneInfo.ConvertTime(due, zone).TimeOfDay;
            var today = TimeZoneInfo.ConvertTime(now, zone).Date;
            var next = At(today, time, zone);
            return next > now ? next : At(today.AddDays(1), time, zone);
        }
        // On time, the rhythm is kept exactly. After a long gap it starts again from now.
        var step = TimeSpan.FromMinutes(repeatMinutes);
        return now - due < Late ? due + step : now + step;
    }

    // What happens to a reminder once its popup is answered with Done or Snooze.
    internal static void Answer(List<Reminder> items, Reminder reminder, bool snooze, DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        if (!items.Contains(reminder)) return;
        if (reminder.RepeatMinutes <= 0)
        {
            if (snooze) reminder.Next = now + SnoozeTime;
            else items.Remove(reminder);
            return;
        }
        // Slots that passed while the popup was open are skipped.
        reminder.Next = NextSlot(reminder.Next, reminder.RepeatMinutes, now, zone);
        // A repeating reminder keeps its own times, so its snooze is a separate one-time reminder.
        // None is needed when the reminder comes back by itself before the snooze would end.
        if (snooze && reminder.Next > now + SnoozeTime)
            items.Add(new Reminder { Message = reminder.Message, Next = now + SnoozeTime });
    }

    // When a reminder is due, in plain words: "now", "in 12 min", "today 18:30", "tomorrow 07:00", "Sat 2 Jan 07:00".
    internal static string DueText(DateTimeOffset due, DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        if (due <= now) return "now";
        int minutes = (int)Math.Ceiling((due - now).TotalMinutes);
        if (minutes < 60) return $"in {minutes} min";

        zone ??= TimeZoneInfo.Local;
        var local = TimeZoneInfo.ConvertTime(due, zone);
        int days = (local.Date - TimeZoneInfo.ConvertTime(now, zone).Date).Days;
        string day = days switch
        {
            0 => "today",
            1 => "tomorrow",
            _ => local.ToString("ddd d MMM", CultureInfo.InvariantCulture)
        };
        return $"{day} {local.ToString("HH:mm", CultureInfo.InvariantCulture)}";
    }

    // How a reminder repeats, in plain words: "Once", "Daily", "Every 30 min", "Every 2 hours".
    internal static string RepeatText(int repeatMinutes) =>
        repeatMinutes <= 0 ? "Once" : repeatMinutes == Daily ? "Daily" : Every(repeatMinutes);

    internal static string Every(int minutes) =>
        minutes == 60 ? "Every hour" : minutes % 60 == 0 ? $"Every {minutes / 60} hours" : $"Every {minutes} min";

    // Reads a number of minutes from 1 to 1440.
    internal static bool TryMinutes(string? text, out int minutes) =>
        int.TryParse((text ?? "").Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out minutes) &&
        minutes is >= 1 and <= MaxMinutes;

    // Reads a time of day such as 18:30 or 7.05. The result is today, or tomorrow when that time has already passed.
    internal static bool TryTimeOfDay(string? text, DateTimeOffset now, out DateTimeOffset due, TimeZoneInfo? zone = null)
    {
        due = default;
        string[] parts = (text ?? "").Trim().Replace('.', ':').Split(':');
        if (parts.Length != 2 || parts[0].Length > 2 || parts[1].Length != 2 ||
            !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int hour) || hour > 23 ||
            !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int minute) || minute > 59) return false;

        zone ??= TimeZoneInfo.Local;
        var time = new TimeSpan(hour, minute, 0);
        var today = TimeZoneInfo.ConvertTime(now, zone).Date;
        due = At(today, time, zone);
        if (due <= now) due = At(today.AddDays(1), time, zone);
        return true;
    }

    // The moment a time on the clock happens on a given day in a time zone.
    private static DateTimeOffset At(DateTime day, TimeSpan time, TimeZoneInfo zone)
    {
        var local = day + time;
        // A time that is skipped when the clocks go forward becomes one hour later.
        if (zone.IsInvalidTime(local)) local = local.AddHours(1);
        return new DateTimeOffset(local, zone.GetUtcOffset(local));
    }
}

// The one place that keeps the reminders, watches the clock and shows the popups. Use it from the UI thread only.
internal static class ReminderCenter
{
    private const int MostPopups = 3;
    private static readonly TimeSpan ChimeLead = TimeSpan.FromSeconds(10);
    private static readonly List<ReminderPopup> open = [];
    // Reminders that went off while three popups were already showing. They follow as popups are answered.
    private static readonly List<Reminder> waiting = [];
    private static ReminderPreferences preferences = new();
    private static Action save = () => { };
    private static DispatcherTimer? timer;

    // The list or a due time changed.
    internal static event Action? Changed;
    // A reminder just went off.
    internal static event Action<Reminder>? Fired;

    internal static IReadOnlyList<Reminder> Items => preferences.Items;
    internal static Reminder? Upcoming => ReminderRules.Upcoming(preferences.Items);

    internal static void Initialize(ReminderPreferences preferences, Action save)
    {
        Stop();
        preferences.Items ??= [];
        ReminderRules.CleanUp(preferences.Items, DateTimeOffset.Now);
        ReminderCenter.preferences = preferences;
        ReminderCenter.save = save;
        StartClock();
        Changed?.Invoke();
    }

    // Stops watching the clock. A popup that is still open is closed without an answer, so its reminder shows again next time.
    internal static void Stop()
    {
        timer?.Stop();
        waiting.Clear();
        foreach (var popup in open.ToList())
        {
            open.Remove(popup);
            popup.Close();
        }
        ReminderChime.Stop();
    }

    // Adds a reminder. Null when the message is empty.
    internal static Reminder? Add(string message, DateTimeOffset due, int repeatMinutes)
    {
        message = ReminderRules.Tidy(message);
        if (message.Length == 0) return null;
        var reminder = new Reminder
        {
            Message = message,
            Next = due,
            RepeatMinutes = Math.Clamp(repeatMinutes, 0, ReminderRules.MaxMinutes)
        };
        preferences.Items.Add(reminder);
        StartClock();
        Keep();
        return reminder;
    }

    internal static void Remove(Reminder reminder)
    {
        if (!preferences.Items.Remove(reminder)) return;
        Silence(reminder);
        Keep();
    }

    internal static void SetEnabled(Reminder reminder, bool enabled)
    {
        if (reminder.Enabled == enabled || !preferences.Items.Contains(reminder)) return;
        reminder.Enabled = enabled;
        if (!enabled) Silence(reminder);
        // Switched back on after its time has passed, a reminder waits for its next slot instead of going off at once.
        // For a one-time reminder that is the same time on the next day.
        else reminder.Next = ReminderRules.NextSlot(reminder.Next,
            reminder.RepeatMinutes > 0 ? reminder.RepeatMinutes : ReminderRules.Daily, DateTimeOffset.Now);
        Keep();
    }

    // Answers a reminder that is going off: Done, or Snooze to be reminded again in ten minutes.
    internal static void Done(Reminder reminder) => Answer(reminder, false);
    internal static void Snooze(Reminder reminder) => Answer(reminder, true);

    // Makes every reminder that is due go off. The clock calls this once a second.
    internal static void Check(DateTimeOffset now)
    {
        // Shortly before a reminder is due the chime is made ready.
        if (Upcoming is { } next && next.Next > now && next.Next - now < ChimeLead) ReminderChime.Prepare();
        var due = ReminderRules.Due(preferences.Items, now).Where(reminder => !Ringing(reminder)).ToList();
        if (due.Count == 0) return;
        foreach (var reminder in due)
        {
            // A repeating reminder moves on straight away, so the list already shows when it comes back.
            reminder.Next = ReminderRules.NextSlot(reminder.Next, reminder.RepeatMinutes, now);
            waiting.Add(reminder);
        }
        ShowWaiting();
        ReminderChime.Play();
        Keep();
        foreach (var reminder in due) Fired?.Invoke(reminder);
    }

    private static void StartClock()
    {
        if (timer == null)
        {
            timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            timer.Tick += (_, _) => Check(DateTimeOffset.Now);
        }
        timer.Start();
    }

    private static void Keep()
    {
        save();
        Changed?.Invoke();
    }

    private static bool Ringing(Reminder reminder) => waiting.Contains(reminder) || PopupFor(reminder) != null;

    private static ReminderPopup? PopupFor(Reminder reminder) => open.Find(popup => popup.Reminder == reminder);

    // Shows waiting reminders in the free places, lowest first. A popup keeps its place, so none moves under the pointer.
    private static void ShowWaiting()
    {
        while (waiting.Count > 0)
        {
            int slot = Enumerable.Range(0, MostPopups).FirstOrDefault(free => open.All(popup => popup.Slot != free), -1);
            if (slot < 0) return;
            var popup = new ReminderPopup(waiting[0], slot);
            waiting.RemoveAt(0);
            // Every way of closing the popup counts as an answer, unless it was taken out of the list first.
            popup.Closed += (_, _) =>
            {
                if (open.Remove(popup)) Finish(popup.Reminder, popup.Snoozed);
            };
            open.Add(popup);
            popup.Show();
        }
    }

    private static void Answer(Reminder reminder, bool snooze)
    {
        if (PopupFor(reminder) is { } popup)
        {
            popup.Snoozed = snooze;
            popup.Close();
        }
        else if (waiting.Remove(reminder)) Finish(reminder, snooze);
    }

    private static void Finish(Reminder reminder, bool snooze)
    {
        ReminderRules.Answer(preferences.Items, reminder, snooze, DateTimeOffset.Now);
        ShowWaiting();
        Keep();
    }

    // Closes the reminder's popup, or takes it out of the queue, without an answer.
    private static void Silence(Reminder reminder)
    {
        waiting.Remove(reminder);
        if (PopupFor(reminder) is { } popup)
        {
            open.Remove(popup);
            popup.Close();
        }
        ShowWaiting();
    }
}

// The sound of a reminder: two soft bell notes. It is made here, so it needs no sound file and ignores the Windows sound scheme.
// It has its own player, so it sounds alongside the music and never cuts off the timer alarm.
internal static class ReminderChime
{
    private const int SampleRate = 44100;
    private static MediaPlayer? player;
    private static MediaSource? source;
    private static IRandomAccessStream? stream;
    private static int finished;

    // Plays without being heard. For checks.
    internal static bool Silent { get; set; }
    // How many times the chime has played to its end.
    internal static int Finished => Volatile.Read(ref finished);

    // Gets the player ready. Windows needs about a second for that the first time, so it is done shortly before a reminder
    // is due and the chime then starts together with the popup.
    internal static void Prepare() => Run(false);

    // Plays the chime once, from its start. Call Prepare, Play and Stop from the UI thread; none of them waits for the sound.
    internal static void Play() => Run(true);

    private static void Run(bool play)
    {
        try
        {
            if (player == null)
            {
                stream = new MemoryStream(CreateWave()).AsRandomAccessStream();
                source = MediaSource.CreateFromStream(stream, "audio/wav");
                // The player stays at full volume, whatever the music is set to. How loud the chime is, is part of the wave.
                player = new MediaPlayer { AudioCategory = MediaPlayerAudioCategory.Media };
                // Stay out of the Windows media controls, so the keyboard's play and pause keys keep working on the music.
                player.CommandManager.IsEnabled = false;
                // Windows reports the end on another thread.
                player.MediaEnded += (_, _) => Interlocked.Increment(ref finished);
                player.Source = source;
            }
            if (!play) return;
            player.IsMuted = Silent;
            player.PlaybackSession.Position = TimeSpan.Zero;
            player.Play();
        }
        catch (Exception)
        {
            // Windows reports a missing sound device through several unrelated exception types. The popup still shows.
            Stop();
        }
    }

    internal static void Stop()
    {
        player?.Dispose();
        player = null;
        source?.Dispose();
        source = null;
        stream?.Dispose();
        stream = null;
    }

    // A 16-bit mono PCM WAV, a little over a second long: one note, then a higher one, each fading away like a small bell.
    // The level is chosen so the loudest moment reaches about 40 % of full volume: clear over music, softer than the alarm.
    internal static byte[] CreateWave()
    {
        const double length = 1.1, level = 0.26, attack = 0.008, decay = 0.22, ending = 0.05;
        (double Start, double Pitch)[] notes = [(0, 783.99), (0.16, 1046.50)];
        int samples = (int)(SampleRate * length), bytes = samples * 2;

        var wave = new byte[44 + bytes];
        using var writer = new BinaryWriter(new MemoryStream(wave));
        writer.Write("RIFF"u8);
        writer.Write(36 + bytes);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(SampleRate);
        writer.Write(SampleRate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(bytes);

        for (int i = 0; i < samples; i++)
        {
            double time = (double)i / SampleRate, sample = 0;
            foreach (var (start, pitch) in notes)
            {
                double elapsed = time - start;
                if (elapsed < 0) continue;
                // The short fade in keeps the note from clicking; the long fade out lets it ring.
                double loudness = Math.Min(1, elapsed / attack) * Math.Exp(-elapsed / decay);
                double turn = 2 * Math.PI * pitch * elapsed;
                // A quieter tone one octave up gives the note a bell-like colour.
                sample += loudness * (Math.Sin(turn) + 0.25 * Math.Sin(2 * turn));
            }
            // The last moment fades to silence, so the end does not click either.
            double fade = Math.Min(1, (length - time) / ending);
            writer.Write((short)(level * fade * sample * short.MaxValue));
        }
        return wave;
    }
}
