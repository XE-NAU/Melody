using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Melody;

// Shows the shared clipboard history: the whole Clipboard page, or with Compact just a short list for the flyout.
public partial class ClipboardPanel : UserControl
{
    private const int CompactRows = 10;
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromSeconds(20) };
    private readonly DispatcherTimer noteTimer = new() { Interval = TimeSpan.FromSeconds(1.6) };
    private List<ClipboardRow> rows = [];
    private bool compact;

    public ClipboardPanel()
    {
        InitializeComponent();
        clock.Tick += (_, _) => DrawLabels();
        noteTimer.Tick += (_, _) => DrawLabels();
        // The history outlives this control, so the control only follows it while it is part of a window.
        Loaded += (_, _) =>
        {
            ClipboardHistory.Changed -= Draw;
            ClipboardHistory.Changed += Draw;
            clock.Start();
            Draw();
        };
        Unloaded += (_, _) =>
        {
            ClipboardHistory.Changed -= Draw;
            clock.Stop();
            noteTimer.Stop();
        };
        Draw();
    }

    public bool Compact
    {
        get => compact;
        set
        {
            compact = value;
            Draw();
        }
    }

    private void Draw()
    {
        // Drawing replaces every row. Someone using the keyboard must not lose their place because of that.
        var focused = IsKeyboardFocusWithin && InputManager.Current.MostRecentInputDevice is KeyboardDevice
            ? RowOf(Keyboard.FocusedElement) : null;
        int position = focused == null ? 0 : rows.IndexOf(focused);
        noteTimer.Stop();

        var all = ClipboardHistory.Entries;
        string filter = compact ? "" : FilterBox.Text.Trim();
        var shown = compact ? ClipboardRules.Brief(all, CompactRows)
            : all.Where(entry => ClipboardRules.Matches(entry, filter)).ToList();
        var now = DateTimeOffset.Now;
        bool canPin = ClipboardHistory.CanPin;
        rows = shown.Select(entry => new ClipboardRow(entry, compact ? 120 : 400, canPin, now)).ToList();

        bool pinned = rows.Any(row => row.Pinned), recent = rows.Any(row => !row.Pinned);
        PinnedList.ItemTemplate = RecentList.ItemTemplate = (DataTemplate)Resources[compact ? "CompactRow" : "FullRow"];
        PinnedList.ItemsSource = rows.Where(row => row.Pinned).ToList();
        RecentList.ItemsSource = rows.Where(row => !row.Pinned).ToList();
        // The two groups only need their names when both are on the page.
        PinnedLabel.Visibility = Shown(!compact && pinned);
        RecentLabel.Visibility = Shown(!compact && pinned && recent);

        DrawPage(all, filter);
        DrawEmpty(all.Count > 0, filter);
        if (focused != null) Refocus(focused.Entry, position);
    }

    // The switches, the filter and the Clear button, which only the Clipboard page has.
    private void DrawPage(IReadOnlyList<ClipboardEntry> all, string filter)
    {
        PageOnly.Visibility = Shown(!compact);
        EnabledBox.IsChecked = ClipboardHistory.Enabled;
        RememberBox.IsChecked = ClipboardHistory.Remember;
        ClearButton.IsEnabled = all.Any(entry => !entry.Pinned);
        Filter.Visibility = Shown(all.Count > 0 || filter.Length > 0);
        FilterHint.Visibility = Shown(FilterBox.Text.Length == 0);
        FilterClear.Visibility = Shown(FilterBox.Text.Length > 0);
        Count.Text = all.Count == 0 ? "" : filter.Length > 0 ? $"{rows.Count} of {all.Count}"
            : all.Count == 1 ? "1 entry" : $"{all.Count} entries";
    }

    // What to say when there are no rows: nothing matches the filter, nothing was copied yet, or the history is off.
    private void DrawEmpty(bool filtered, string filter)
    {
        bool on = ClipboardHistory.Enabled;
        EmptyCard.Visibility = Shown(rows.Count == 0 && !compact);
        EmptyNote.Visibility = Shown(rows.Count == 0 && compact);
        EmptyTitle.Text = filtered ? "Nothing found" : on ? "Nothing copied yet" : "Clipboard history is off";
        EmptyDetail.Text = filtered ? $"No entry contains “{filter}”."
            : on ? "Copy some text in any app and it appears here. Click an entry to copy it again."
            : "Turn it on above and Melody keeps the text you copy.";
        EmptyNote.Text = on ? "Nothing copied yet. Text you copy in any app appears here."
            : "Clipboard history is off. Turn it on from the Clipboard page in Melody.";
    }

    private static Visibility Shown(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;

    private static ClipboardRow? RowOf(object? element) => (element as FrameworkElement)?.DataContext as ClipboardRow;

    // Moves keyboard focus to the row that now shows the entry, or to the row that took its place.
    private void Refocus(ClipboardEntry entry, int position)
    {
        var row = rows.Find(item => item.Entry == entry) ?? rows.ElementAtOrDefault(Math.Min(position, rows.Count - 1));
        if (row == null) return;
        var list = row.Pinned ? PinnedList : RecentList;
        list.UpdateLayout();
        if (list.ItemContainerGenerator.ContainerFromItem(row) is ContentPresenter holder)
            (holder.ContentTemplate.FindName("RowButton", holder) as Button)?.Focus();
    }

    // Brings every row's "5 min ago" up to date, which also ends a "Copied" note.
    private void DrawLabels()
    {
        noteTimer.Stop();
        var now = DateTimeOffset.Now;
        foreach (var row in rows) row.Say(ClipboardRules.When(row.Entry.Copied, now), false);
    }

    private async void CopyClick(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is not { } row) return;
        bool copied = await ClipboardHistory.Copy(row.Entry);
        DrawLabels();
        row.Say(copied ? "Copied" : "The clipboard is busy. Try again.", true);
        noteTimer.Start();
    }

    private void PinClick(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is not { } row) return;
        if (row.Pinned) ClipboardHistory.Unpin(row.Entry);
        else ClipboardHistory.Pin(row.Entry);
    }

    private void RemoveClick(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row) ClipboardHistory.Remove(row.Entry);
    }

    private void ClearClick(object sender, RoutedEventArgs e) => ClipboardHistory.Clear();

    private void EnabledClick(object sender, RoutedEventArgs e) => ClipboardHistory.SetEnabled(EnabledBox.IsChecked == true);

    private void RememberClick(object sender, RoutedEventArgs e) => ClipboardHistory.SetRemember(RememberBox.IsChecked == true);

    private void FilterChanged(object sender, TextChangedEventArgs e) => Draw();

    private void FilterClearClick(object sender, RoutedEventArgs e)
    {
        FilterBox.Clear();
        FilterBox.Focus();
    }

    private void FilterKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || FilterBox.Text.Length == 0) return;
        e.Handled = true;
        FilterBox.Clear();
    }
}

// One entry as a row shows it.
internal sealed class ClipboardRow(ClipboardEntry entry, int length, bool canPin, DateTimeOffset now) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public ClipboardEntry Entry { get; } = entry;
    public string Text { get; } = ClipboardRules.Display(entry.Text, length);
    public bool Pinned { get; } = entry.Pinned;
    // False only when the entry is not pinned and no more entries may be pinned.
    public bool CanPin { get; } = entry.Pinned || canPin;
    // When the text was copied, or for a moment after a click the word "Copied".
    public string Label { get; private set; } = ClipboardRules.When(entry.Copied, now);
    public bool Noted { get; private set; }

    internal void Say(string label, bool noted)
    {
        Label = label;
        Noted = noted;
        PropertyChanged?.Invoke(this, new(null));
    }
}
