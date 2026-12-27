using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Playlist = Melody.PlaylistCollection.Playlist;
using Track = Melody.GuestCatalog.Track;

namespace Melody;

public partial class Playlists : UserControl
{
    private enum Mode { Browse, Create, Rename, Delete }
    private PlaylistCollection state = new();
    private Action save = () => { };
    private Playlist? selected;
    private Mode mode;

    internal event Action<IReadOnlyList<Track>, int, string>? PlayRequested;
    internal event Action? Changed;

    public Playlists()
    {
        InitializeComponent();
        Rows.PlayRequested += Play;
        Rows.RemoveRequested += index =>
        {
            selected!.Tracks.RemoveAt(index);
            Commit();
        };
        Rows.MoveRequested += (index, step) =>
        {
            var tracks = selected!.Tracks;
            int target = index + step;
            if (target < 0 || target >= tracks.Count) return;
            (tracks[index], tracks[target]) = (tracks[target], tracks[index]);
            Commit();
        };
    }

    internal void Initialize(PlaylistCollection state, Action save)
    {
        this.state = state;
        this.save = save;
        Open(state.Items.FirstOrDefault());
    }

    internal void Open(Playlist? playlist)
    {
        selected = playlist != null && state.Items.Contains(playlist) ? playlist : state.Items.FirstOrDefault();
        Show(Mode.Browse);
    }

    internal void Refresh() => Open(selected);
    internal void SetCurrent(string? id) => Rows.SetCurrent(id);

    internal void BeginCreate()
    {
        Show(Mode.Create);
        NameInput.Focus();
    }

    private static IReadOnlyList<Track> Songs(Playlist playlist) =>
        playlist.Tracks.Select(GuestCatalog.FromEntry).OfType<Track>().ToArray();

    private void Show(Mode next)
    {
        mode = selected == null ? Mode.Create : next;
        Tiles.Children.Clear();
        foreach (var playlist in state.Items)
        {
            var tile = new RadioButton
            {
                Content = playlist.Name, Style = (Style)FindResource("Chip"), IsChecked = playlist == selected,
                Margin = new Thickness(0, 0, 8, 8), GroupName = "Playlists"
            };
            tile.Checked += (_, _) => Open(playlist);
            Tiles.Children.Add(tile);
        }

        Editor.Visibility = mode == Mode.Browse ? Visibility.Collapsed : Visibility.Visible;
        Contents.Visibility = selected == null ? Visibility.Collapsed : Visibility.Visible;
        Problem.Visibility = Visibility.Collapsed;
        Prompt.Text = mode switch
        {
            Mode.Delete => $"Delete “{selected!.Name}” and its song list?",
            Mode.Rename => "Rename playlist",
            _ => state.Items.Count == 0 ? "Name your first playlist" : "Name the new playlist"
        };
        NameInput.Visibility = mode == Mode.Delete ? Visibility.Collapsed : Visibility.Visible;
        NameInput.Text = mode == Mode.Rename ? selected!.Name : "";
        Confirm.Content = mode switch { Mode.Delete => "Delete", Mode.Rename => "Save", _ => "Create" };
        CancelEdit.Visibility = selected == null ? Visibility.Collapsed : Visibility.Visible;
        if (selected == null) return;

        var songs = Songs(selected);
        NameLabel.Text = selected.Name;
        CountLabel.Text = songs.Count == 1 ? "1 song" : $"{songs.Count} songs";
        PlayAll.IsEnabled = songs.Count > 0;
        Empty.Visibility = songs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Rows.Show(songs);
    }

    private void Commit()
    {
        save();
        Show(Mode.Browse);
        Changed?.Invoke();
    }

    private void NewClick(object sender, RoutedEventArgs e) => BeginCreate();

    private void RenameClick(object sender, RoutedEventArgs e)
    {
        Show(Mode.Rename);
        NameInput.Focus();
        NameInput.SelectAll();
    }

    private void DeleteClick(object sender, RoutedEventArgs e)
    {
        Show(Mode.Delete);
        Confirm.Focus();
    }

    private void CancelClick(object sender, RoutedEventArgs e) => Show(Mode.Browse);

    private void NameKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) ConfirmClick(sender, e);
        else if (e.Key == Key.Escape && selected != null) Show(Mode.Browse);
        else return;
        e.Handled = true;
    }

    private void ConfirmClick(object sender, RoutedEventArgs e)
    {
        if (mode == Mode.Delete)
        {
            state.Items.Remove(selected!);
            selected = state.Items.FirstOrDefault();
        }
        else
        {
            var playlist = mode == Mode.Create ? state.Create(NameInput.Text)
                : state.Rename(selected!, NameInput.Text) ? selected : null;
            if (playlist == null)
            {
                Problem.Text = "Use a name of 1 to 80 characters that isn’t taken by another playlist.";
                Problem.Visibility = Visibility.Visible;
                NameInput.Focus();
                return;
            }
            selected = playlist;
        }
        Commit();
    }

    private void PlayAllClick(object sender, RoutedEventArgs e) => Play(0);

    private void Play(int index)
    {
        if (selected != null) PlayRequested?.Invoke(Rows.Tracks, index, selected.Name);
    }
}
