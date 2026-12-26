using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Entry = Melody.TrackShelfState.Entry;

namespace Melody;

public partial class TrackShelf : UserControl
{
    private TrackShelfState state = new();
    private Action save = () => { };
    private string? active;
    private bool showingSaved;

    internal event Action<string, bool>? PlayRequested;
    internal event Action<string>? Failed;

    public TrackShelf() => InitializeComponent();

    internal void Initialize(TrackShelfState state, Action save)
    {
        this.state = state;
        this.save = save;
        state.Normalize();
        active = null;
        showingSaved = false;
        Refresh();
    }

    internal void Enqueue(string title, string link) => Add(title, link);

    private bool Add(string title, string link)
    {
        if (TrackShelfState.Create(title, link) is not { } item)
        {
            Failed?.Invoke("Paste a full https:// YouTube or YouTube Music track or playlist link.");
            return false;
        }
        if (state.Queue.Any(entry => entry.Link == item.Link))
        {
            Failed?.Invoke("That link is already in the queue.");
            return false;
        }
        state.Queue.Add(item);
        showingSaved = false;
        Changed();
        return true;
    }

    private void AddInput()
    {
        if (Add(LabelInput.Text, LinkInput.Text))
        {
            LinkInput.Clear();
            LabelInput.Clear();
        }
        LinkInput.Focus();
    }

    private void AddClick(object sender, RoutedEventArgs e) => AddInput();

    private void InputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.OriginalSource is not TextBox) return;
        e.Handled = true;
        AddInput();
    }

    private void PlayClick(object sender, RoutedEventArgs e)
    {
        var item = (Entry)((Button)sender).Tag;
        if (showingSaved && !state.Queue.Any(entry => entry.Link == item.Link))
        {
            state.Queue.Add(item);
            save();
        }
        showingSaved = false;
        Play(item, activate: true);
    }

    private void Play(Entry item, bool activate)
    {
        active = item.Link;
        Refresh();
        PlayRequested?.Invoke(item.Link, activate);
    }

    internal bool Advance(int direction)
    {
        if (direction is not (-1 or 1) || active == null) return false;
        int index = state.Queue.FindIndex(item => item.Link == active);
        int target = index + direction;
        if (index < 0 || target < 0 || target >= state.Queue.Count) return false;
        Play(state.Queue[target], activate: false);
        return true;
    }

    internal void ObservePlayback(string? videoId, string? playlistId)
    {
        if (active != null && !TrackShelfState.MatchesPlayback(active, videoId, playlistId))
            DetachPlayback();
    }

    internal bool FinishTrack(string videoId)
    {
        // The website owns a playlist's internal order. A song ending does not end the playlist.
        return active != null && TrackShelfState.MatchesPlayback(active, videoId, null) && Advance(1);
    }

    internal void DetachPlayback()
    {
        if (active == null) return;
        active = null;
        Refresh();
    }

    private void PreviousClick(object sender, RoutedEventArgs e) => Advance(-1);
    private void NextClick(object sender, RoutedEventArgs e) => Advance(1);

    private void ChangeQueueClick(object sender, RoutedEventArgs e)
    {
        var item = (Entry)((Button)sender).Tag;
        if (showingSaved)
            state.Queue.Add(item);
        else
        {
            state.Queue.Remove(item);
            if (active == item.Link) active = null;
        }
        Changed();
    }

    private void ClearClick(object sender, RoutedEventArgs e)
    {
        state.Queue.Clear();
        active = null;
        Changed();
    }

    private void FavoriteClick(object sender, RoutedEventArgs e)
    {
        var item = (Entry)((Button)sender).Tag;
        if (state.Favorites.RemoveAll(entry => entry.Link == item.Link) == 0)
            state.Favorites.Add(item);
        Changed();
    }

    private void QueueClick(object sender, RoutedEventArgs e)
    {
        showingSaved = false;
        Refresh();
    }

    private void SavedClick(object sender, RoutedEventArgs e)
    {
        showingSaved = true;
        Refresh();
    }

    private void Changed()
    {
        Refresh();
        save();
    }

    private void Refresh()
    {
        QueueTab.Content = $"Queue  ·  {state.Queue.Count}";
        SavedTab.Content = $"Saved  ·  {state.Favorites.Count}";
        QueueTab.SetResourceReference(BackgroundProperty, showingSaved ? "Rail" : "Inset");
        SavedTab.SetResourceReference(BackgroundProperty, showingSaved ? "Inset" : "Rail");
        QueueTab.SetResourceReference(ForegroundProperty, showingSaved ? "Muted" : "Accent");
        SavedTab.SetResourceReference(ForegroundProperty, showingSaved ? "Accent" : "Muted");
        int index = state.Queue.FindIndex(entry => entry.Link == active);
        Previous.IsEnabled = index > 0;
        Next.IsEnabled = index >= 0 && index + 1 < state.Queue.Count;
        ClearQueue.IsEnabled = state.Queue.Count > 0;
        ClearQueue.Visibility = showingSaved ? Visibility.Collapsed : Visibility.Visible;

        var entries = showingSaved ? state.Favorites : state.Queue;
        Empty.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Empty.Text = showingSaved ? "Choose Save on a queued link to keep it here." :
            "Your queue is empty. Paste a link above or add one from your library.";
        var queued = state.Queue.Select(entry => entry.Link).ToHashSet();
        var saved = state.Favorites.Select(entry => entry.Link).ToHashSet();
        Rows.ItemsSource = entries.Select(item =>
        {
            bool current = item.Link == active;
            bool inQueue = queued.Contains(item.Link);
            var source = item.Link.StartsWith("https://music.", StringComparison.Ordinal) ? "YouTube Music" : "YouTube";
            var kind = item.Link.Contains("/playlist?", StringComparison.Ordinal) ? "Playlist" : "Track";
            return new
            {
                Item = item,
                Current = current,
                Detail = (current ? "Current  ·  " : "") + $"{source}  ·  {kind}",
                PlayAction = (inQueue ? "Play " : "Queue and play ") + item.Title,
                SaveAction = saved.Contains(item.Link) ? "Unsave" : "Save",
                QueueAction = !showingSaved ? "Remove" : inQueue ? "Queued" : "+ Queue",
                CanChangeQueue = !showingSaved || !inQueue
            };
        }).ToList();
    }
}
