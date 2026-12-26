using System.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Melody;

public partial class RemindersPanel : UserControl
{
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Dictionary<Reminder, ReminderPopup> open = [];
    private ReminderPreferences preferences = new();
    private Action save = () => { };
    private Reminder? editing;
    private string? lastCard;

    internal event Action<string>? CardChanged;

    public RemindersPanel()
    {
        InitializeComponent();
        clock.Tick += (_, _) => CheckReminders();
    }

    internal void Initialize(ReminderPreferences prefs, Action save)
    {
        Stop();
        preferences = prefs;
        this.save = save;
        preferences.Items ??= [];
        Sound.IsChecked = preferences.SoundEnabled;
        Sound.Checked += SoundClick;
        Sound.Unchecked += SoundClick;
        lastCard = null;
        ResetForm();
        CheckReminders(refresh: true);
    }

    internal void Stop()
    {
        clock.Stop();
        foreach (var reminder in open.Keys.ToArray()) CloseSilently(reminder);
    }

    private void CloseSilently(Reminder reminder)
    {
        // Removing first keeps shutdown, edits and deletion from counting as dismissal.
        if (open.Remove(reminder, out var popup)) popup.Close();
    }

    private void CheckReminders(bool refresh = false)
    {
        var now = DateTimeOffset.UtcNow;
        var alerted = false;
        foreach (var reminder in preferences.Items)
        {
            // Leave the persisted deadline overdue until acknowledged, even across a restart.
            if (reminder.NextUtc > now || open.ContainsKey(reminder)) continue;
            var popup = new ReminderPopup(reminder.Message, open.Count);
            open.Add(reminder, popup);
            popup.Closed += (_, _) =>
            {
                if (!open.Remove(reminder)) return;
                reminder.Reschedule(DateTimeOffset.UtcNow, popup.SnoozeMinutes);
                save();
                CheckReminders(refresh: true);
            };
            popup.Show();
            alerted = true;
        }

        if (alerted && preferences.SoundEnabled) SystemSounds.Exclamation.Play();
        if (refresh || alerted)
        {
            clock.IsEnabled = preferences.Items.Count > 0;
            Empty.Visibility = preferences.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            RemindersList.ItemsSource = preferences.Items.Select(item => new
            {
                Item = item,
                Schedule = $"Every {item.IntervalMinutes} min · " +
                    (open.ContainsKey(item) ? "Due now" : $"Next {item.NextUtc.ToLocalTime():g}")
            }).ToList();
        }

        var next = open.Keys.FirstOrDefault() ?? preferences.Items.MinBy(r => r.NextUtc);
        var card = next?.CardText(now, open.Count > 0) ?? "+ Set a reminder";
        if (lastCard == card) return;
        lastCard = card;
        CardChanged?.Invoke(card);
    }

    private void SaveClick(object sender, RoutedEventArgs e)
    {
        var message = MessageInput.Text.Trim();
        if (message.Length == 0 || !int.TryParse(IntervalInput.Text, out var minutes) ||
            !Reminder.ValidInterval(minutes))
        {
            Validation.Text = message.Length == 0 ? "Enter a reminder message." :
                "Use a whole number from 1 to 10,080 minutes (one week).";
            Validation.Visibility = Visibility.Visible;
            (message.Length == 0 ? MessageInput : IntervalInput).Focus();
            return;
        }

        var reminder = editing ?? new Reminder();
        if (editing is null) preferences.Items.Add(reminder);
        else CloseSilently(reminder);
        reminder.Message = message;
        reminder.IntervalMinutes = minutes;
        reminder.Reschedule(DateTimeOffset.UtcNow);
        ResetForm();
        save();
        CheckReminders(refresh: true);
    }

    private void EditClick(object sender, RoutedEventArgs e)
    {
        editing = (Reminder)((Button)sender).Tag;
        MessageInput.Text = editing.Message;
        IntervalInput.Text = editing.IntervalMinutes.ToString();
        Validation.Visibility = Visibility.Collapsed;
        SaveButton.Content = "Save and restart";
        CancelButton.Visibility = Visibility.Visible;
        MessageInput.Focus();
        MessageInput.SelectAll();
    }

    private void CancelClick(object sender, RoutedEventArgs e) => ResetForm();

    private void ResetForm()
    {
        editing = null;
        MessageInput.Clear();
        IntervalInput.Text = "30";
        SaveButton.Content = "Add reminder";
        CancelButton.Visibility = Validation.Visibility = Visibility.Collapsed;
    }

    private void RemoveClick(object sender, RoutedEventArgs e)
    {
        var reminder = (Reminder)((Button)sender).Tag;
        if (editing == reminder) ResetForm();
        CloseSilently(reminder);
        preferences.Items.Remove(reminder);
        save();
        CheckReminders(refresh: true);
    }

    private void SoundClick(object sender, RoutedEventArgs e)
    {
        preferences.SoundEnabled = Sound.IsChecked == true;
        save();
    }
}
