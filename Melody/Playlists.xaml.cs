using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Entry = Melody.TrackShelfState.Entry;
using Playlist = Melody.PlaylistCollection.Playlist;

namespace Melody;

public partial class Playlists : UserControl
{
    private enum Mode { Browse, Create, Rename, Delete }
    private PlaylistCollection state = new();
    private Action save = () => { };
    private Entry? pending;
    private Mode mode;
    private Playlist? Selected => Picker.SelectedItem as Playlist;

    internal event Action<IReadOnlyList<Entry>, int>? PlayRequested;
    internal event Action<Entry>? QueueRequested;
    internal event Action<string>? Failed;

    public Playlists() => InitializeComponent();

    internal void Initialize(PlaylistCollection state, Action save)
    {
        this.state = state;
        this.save = save;
        pending = null;
        Select(state.Items.FirstOrDefault());
    }

    internal void AddSong(Entry item)
    {
        pending = PlaylistCollection.Song(item);
        Show(Mode.Browse);
        if (pending == null)
            Failed?.Invoke("Choose an individual YouTube or YouTube Music song.");
        else if (Selected == null)
            NameInput.Focus();
        else
            Picker.Focus();
    }

    private void Select(Playlist? playlist)
    {
        Picker.ItemsSource = state.Items.ToArray();
        Picker.SelectedItem = playlist;
        Show(Mode.Browse);
    }

    private void Show(Mode next)
    {
        mode = Selected == null ? Mode.Create : next;
        bool browse = mode == Mode.Browse;
        Prompt.Text = mode switch
        {
            Mode.Delete => $"Delete “{Selected!.Name}” and its song list from this device?",
            Mode.Rename => "Rename playlist",
            Mode.Create when pending != null => "Name a new playlist for this song",
            Mode.Create => "Name a new playlist · Saved on this device",
            _ when pending != null => "Choose a playlist for this song",
            _ => "Saved on this device · No sign-in needed"
        };
        SongTitle.Text = pending?.Title ?? "";
        SongTitle.Visibility = Visible(pending != null);
        Chooser.Visibility = Visible(browse);
        AddButton.Visibility = CancelAdd.Visibility = Visible(pending != null);
        Editor.Visibility = Visible(!browse);
        NameInput.Visibility = Visible(mode != Mode.Delete);
        NameInput.Text = mode == Mode.Rename ? Selected!.Name : "";
        CancelEdit.Visibility = Visible(Selected != null || pending != null);
        Confirm.Content = mode switch
        {
            Mode.Delete => "Delete playlist",
            Mode.Rename => "Save name",
            _ => pending != null ? "Create and add" : "Create playlist"
        };
        Contents.Visibility = Visible(browse && pending == null);
        Status.Visibility = Visibility.Collapsed;
    }

    private static Visibility Visible(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    private void NewClick(object sender, RoutedEventArgs e)
    {
        Show(Mode.Create);
        NameInput.Focus();
    }

    private void RenameClick(object sender, RoutedEventArgs e)
    {
        Show(Mode.Rename);
        NameInput.Focus();
        NameInput.SelectAll();
    }

    private void DeleteClick(object sender, RoutedEventArgs e) => Show(Mode.Delete);

    private void CancelClick(object sender, RoutedEventArgs e)
    {
        if (mode == Mode.Browse || Selected == null) pending = null;
        Show(Mode.Browse);
    }

    private void NameKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) ConfirmClick(sender, e);
        else if (e.Key == Key.Escape) CancelClick(sender, e);
        else return;
        e.Handled = true;
    }

    private void ConfirmClick(object sender, RoutedEventArgs e)
    {
        var playlist = Selected;
        if (mode == Mode.Delete)
        {
            state.Items.Remove(playlist!);
            playlist = state.Items.FirstOrDefault();
        }
        else
        {
            if (mode == Mode.Create) playlist = state.Create(NameInput.Text);
            else if (!state.Rename(playlist!, NameInput.Text)) playlist = null;
            if (playlist == null)
            {
                Notify("Choose a unique playlist name (1–80 characters).");
                NameInput.Focus();
                return;
            }
            if (pending != null) state.Add(playlist, pending);
        }
        pending = null;
        Select(playlist);
        save();
    }

    private void AddClick(object sender, RoutedEventArgs e)
    {
        if (Selected == null || pending == null) return;
        if (!state.Add(Selected, pending))
        {
            Notify("This song is already in that playlist.");
            return;
        }
        pending = null;
        Show(Mode.Browse);
        Changed();
        Notify("Song added.");
    }

    private void Notify(string text)
    {
        Status.Text = text;
        Status.Visibility = Visibility.Visible;
    }

    private void SelectionChangedHandler(object sender, SelectionChangedEventArgs e)
    {
        Status.Visibility = Visibility.Collapsed;
        RefreshTracks();
    }

    private void Changed()
    {
        Status.Visibility = Visibility.Collapsed;
        RefreshTracks();
        save();
    }

    private void RefreshTracks()
    {
        var tracks = Selected?.Tracks ?? [];
        CountLabel.Text = tracks.Count == 1 ? "1 song" : $"{tracks.Count} songs";
        PlayAll.IsEnabled = tracks.Count > 0;
        Empty.Visibility = Visible(tracks.Count == 0);
        Rows.ItemsSource = tracks.Select((item, index) => new
        {
            Item = item, Index = index, Number = index + 1,
            CanMoveUp = index > 0, CanMoveDown = index + 1 < tracks.Count
        }).ToList();
    }

    private void PlayAllClick(object sender, RoutedEventArgs e) => Play(0);
    private void PlayClick(object sender, RoutedEventArgs e) => Play((int)((Button)sender).Tag);
    private void Play(int index) => PlayRequested?.Invoke(Selected!.Tracks.ToArray(), index);
    private void QueueClick(object sender, RoutedEventArgs e) => QueueRequested?.Invoke((Entry)((Button)sender).Tag);

    private void RemoveClick(object sender, RoutedEventArgs e)
    {
        Selected!.Tracks.RemoveAt((int)((Button)sender).Tag);
        Changed();
    }

    private void UpClick(object sender, RoutedEventArgs e) => Move((int)((Button)sender).Tag, -1);
    private void DownClick(object sender, RoutedEventArgs e) => Move((int)((Button)sender).Tag, 1);

    private void Move(int index, int delta)
    {
        var tracks = Selected!.Tracks;
        int target = index + delta;
        (tracks[index], tracks[target]) = (tracks[target], tracks[index]);
        Changed();
    }
}
