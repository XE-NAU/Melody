using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Melody;

// The reminders page, and with Compact set the short version of it. Both show the list that ReminderCenter keeps.
public partial class RemindersPanel : UserControl
{
    private const int CompactRows = 5;
    private readonly ObservableCollection<ReminderRow> rows = [];
    // The words about when a reminder is due go out of date, so they are written again every so often.
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromSeconds(20) };
    private bool compact;

    public RemindersPanel()
    {
        InitializeComponent();
        Reminders.ItemsSource = rows;
        clock.Tick += (_, _) => RefreshIfVisible();
        IsVisibleChanged += (_, _) => RefreshIfVisible();
        // The list is shared by the whole app, so a panel only listens to it while it is in a window.
        Loaded += (_, _) =>
        {
            ReminderCenter.Changed -= Refresh;
            ReminderCenter.Changed += Refresh;
            clock.Start();
            Refresh();
        };
        Unloaded += (_, _) =>
        {
            ReminderCenter.Changed -= Refresh;
            clock.Stop();
        };
        ShowMode();
        // Chosen here, after the page is built, because choosing shows the fields that belong to the choice.
        Once.IsChecked = true;
        Usual.IsChecked = true;
    }

    // The short version: a quick way to add a reminder, and the next few that are coming up.
    public bool Compact
    {
        get => compact;
        set
        {
            compact = value;
            ShowMode();
            Refresh();
        }
    }

    private void ShowMode()
    {
        Form.Visibility = ListTitle.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        QuickForm.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        Reminders.ItemTemplate = (DataTemplate)Resources[compact ? "CompactRow" : "FullRow"];
    }

    private void RefreshIfVisible()
    {
        if (IsVisible) Refresh();
    }

    private void Refresh()
    {
        var all = ReminderCenter.Items;
        int active = all.Count(reminder => reminder.Enabled);
        // The page lists everything, switched-off reminders last. The small panel lists only the next few.
        var wanted = compact
            ? all.Where(reminder => reminder.Enabled).OrderBy(reminder => reminder.Next).Take(CompactRows).ToList()
            : all.OrderBy(reminder => !reminder.Enabled).ThenBy(reminder => reminder.Next).ToList();

        // Rows are only made again when the reminders or their order changed, so a switch keeps the keyboard focus.
        if (!rows.Select(row => row.Reminder).SequenceEqual(wanted))
        {
            rows.Clear();
            foreach (var reminder in wanted) rows.Add(new ReminderRow(reminder));
        }
        var now = DateTimeOffset.Now;
        foreach (var row in rows) row.Update(now);

        Count.Text = all.Count == 0 ? "" : active == all.Count ? $"{all.Count}" : $"{active} of {all.Count} on";
        Empty.Visibility = !compact && all.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Note.Text = active == 0 ? "No reminders coming up." : $"and {active - rows.Count} more";
        Note.Visibility = compact && (active == 0 || active > rows.Count) ? Visibility.Visible : Visibility.Collapsed;
    }

    // Shows the field that belongs to the chosen "when", and names the repeat choice after the chosen minutes.
    private void ShowChoices()
    {
        bool atTime = AtTime.IsChecked == true;
        CustomField.Visibility = Custom.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        TimeField.Visibility = atTime ? Visibility.Visible : Visibility.Collapsed;
        // A time of day has no number of minutes to repeat with.
        Every.Visibility = atTime ? Visibility.Collapsed : Visibility.Visible;
        if (atTime && Every.IsChecked == true) Once.IsChecked = true;
        Every.Content = ReadMinutes(out int minutes) ? ReminderRules.Every(minutes) : "Every … min";
    }

    // The minutes of the chosen quick choice, or the number typed into the field.
    private bool ReadMinutes(out int minutes)
    {
        minutes = 0;
        if (AtTime.IsChecked == true) return false;
        if (Custom.IsChecked == true) return ReminderRules.TryMinutes(CustomMinutes.Text, out minutes);
        var chosen = ((Panel)Custom.Parent).Children.OfType<RadioButton>().First(chip => chip.IsChecked == true);
        minutes = int.Parse((string)chosen.Tag, CultureInfo.InvariantCulture);
        return true;
    }

    private void FormChanged(object sender, RoutedEventArgs e)
    {
        ShowChoices();
        if (e.OriginalSource == Custom) CustomMinutes.Focus();
        if (e.OriginalSource == AtTime) TimeOfDay.Focus();
    }

    private void FormKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.OriginalSource is not TextBox) return;
        e.Handled = true;
        AddFromForm();
    }

    private void AddClick(object sender, RoutedEventArgs e) => AddFromForm();

    private void AddFromForm()
    {
        var now = DateTimeOffset.Now;
        var due = now;
        string? problem = null;
        if (string.IsNullOrWhiteSpace(Message.Text))
        {
            problem = "Write what you want to be reminded about.";
            Message.Focus();
        }
        else if (AtTime.IsChecked == true)
        {
            if (!ReminderRules.TryTimeOfDay(TimeOfDay.Text, now, out due))
                problem = "Write the time as hours and minutes, like 18:30.";
        }
        else if (ReadMinutes(out int minutes)) due = now.AddMinutes(minutes);
        else problem = "Write a number of minutes from 1 to 1440.";

        Problem.Text = problem ?? "";
        Problem.Visibility = problem == null ? Visibility.Collapsed : Visibility.Visible;
        if (problem != null) return;

        int repeat = Daily.IsChecked == true ? ReminderRules.Daily
            : Every.IsChecked == true && ReadMinutes(out int interval) ? interval : 0;
        ReminderCenter.Add(Message.Text, due, repeat);
        Message.Clear();
    }

    private void QuickAddClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not Button { Tag: string minutes }) return;
        bool empty = string.IsNullOrWhiteSpace(QuickMessage.Text);
        QuickProblem.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        if (empty)
        {
            QuickMessage.Focus();
            return;
        }
        ReminderCenter.Add(QuickMessage.Text,
            DateTimeOffset.Now.AddMinutes(int.Parse(minutes, CultureInfo.InvariantCulture)), 0);
        QuickMessage.Clear();
    }

    private void EnabledClick(object sender, RoutedEventArgs e)
    {
        var box = (CheckBox)sender;
        ReminderCenter.SetEnabled(((ReminderRow)box.DataContext).Reminder, box.IsChecked == true);
    }

    private void RemoveClick(object sender, RoutedEventArgs e) =>
        ReminderCenter.Remove(((ReminderRow)((FrameworkElement)sender).DataContext).Reminder);
}

// One line of the list. Update writes its words again, because "in 12 min" does not stay true.
internal sealed class ReminderRow(Reminder reminder) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public Reminder Reminder { get; } = reminder;
    public string Message => Reminder.Message;
    public bool Enabled => Reminder.Enabled;
    public bool Repeats => Reminder.RepeatMinutes > 0;
    public string Repeat => ReminderRules.RepeatText(Reminder.RepeatMinutes);
    public string Due { get; private set; } = "";
    public string Detail { get; private set; } = "";

    internal void Update(DateTimeOffset now)
    {
        Due = ReminderRules.DueText(Reminder.Next, now);
        string when = Enabled ? char.ToUpperInvariant(Due[0]) + Due[1..] : "Off";
        Detail = $"{when}  ·  {Repeat}";
        // An empty name tells the rows on screen that every property may have changed.
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(""));
    }
}
