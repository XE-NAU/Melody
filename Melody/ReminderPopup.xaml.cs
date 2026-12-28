using System.Windows;
using System.Windows.Threading;

namespace Melody;

// A small note near the bottom-right corner that shows a reminder. It has no owner, so it also appears while Melody is hidden,
// and it does not take the keyboard away from what is being typed.
public partial class ReminderPopup : Window
{
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMinutes(2) };

    internal ReminderPopup(Reminder reminder, int slot)
    {
        InitializeComponent();
        WindowTools.HideFromSwitcher(this);
        Reminder = reminder;
        Slot = slot;
        Message.Text = reminder.Message;
        Repeat.Text = reminder.RepeatMinutes > 0 ? ReminderRules.RepeatText(reminder.RepeatMinutes) : "";

        // Popups stack upwards from the corner, one place each.
        var work = SystemParameters.WorkArea;
        Left = Math.Max(work.Left, work.Right - Width - 16);
        Top = Math.Max(work.Top, work.Bottom - 16 - (Height + 10) * (slot + 1) + 10);

        // Left alone, the popup goes away by itself. A repeating reminder simply waits for its next turn; a one-time
        // reminder comes back in ten minutes, so it is not lost when nobody was there to see it.
        timer.Tick += (_, _) =>
        {
            Snoozed = Reminder.RepeatMinutes == 0;
            Close();
        };
        timer.Start();
    }

    internal Reminder Reminder { get; }
    internal int Slot { get; }
    // Whether the popup was answered with Snooze. ReminderCenter reads this when the popup has closed.
    internal bool Snoozed { get; set; }

    private void DoneClick(object sender, RoutedEventArgs e) => ReminderCenter.Done(Reminder);

    private void SnoozeClick(object sender, RoutedEventArgs e) => ReminderCenter.Snooze(Reminder);

    protected override void OnClosed(EventArgs e)
    {
        timer.Stop();
        base.OnClosed(e);
    }
}
