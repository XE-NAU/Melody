using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using Track = Melody.GuestCatalog.Track;

namespace Melody;

internal sealed class SongItem(Track track) : INotifyPropertyChanged
{
    private bool current;

    public Track Track { get; } = track;
    public string Title => Track.Title;
    public string Artist => Track.Artist;
    public string Duration => Track.Duration;
    public Uri? Art => Track.Thumbnail;
    public bool CanSave => Track.Id.Length == 11;
    private bool Saved => Library.PathOf(Track.Id) != null;
    public bool CanStartSave => !Saved && Library.Progress(Track.Id) == null;
    public string SaveIcon => Saved ? "\uE73E" : Library.Progress(Track.Id) == null ? "\uE896" : "\uE895";
    public string SaveText => Library.Progress(Track.Id) is { } value ? $"{value:P0}" : "";
    public string SaveTip => Saved ? "Saved on this PC" : CanStartSave ? "Download" : "Downloading…";

    public bool Current
    {
        get => current;
        set
        {
            if (current == value) return;
            current = value;
            PropertyChanged?.Invoke(this, new(nameof(Current)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public void Refresh() => PropertyChanged?.Invoke(this, new(null));
}

// One list of songs, used by search, playlists, downloads and the queue so they all look and behave the same.
public partial class SongList : UserControl
{
    public static readonly DependencyProperty ShowActionsProperty = Option(nameof(ShowActions), true);
    public static readonly DependencyProperty ShowRemoveProperty = Option(nameof(ShowRemove), false);
    public static readonly DependencyProperty ShowMoveProperty = Option(nameof(ShowMove), false);
    public static readonly DependencyProperty ShowDeleteProperty = Option(nameof(ShowDelete), false);

    private static DependencyProperty Option(string name, bool value) =>
        DependencyProperty.Register(name, typeof(bool), typeof(SongList), new PropertyMetadata(value));

    private readonly ObservableCollection<SongItem> items = [];
    private string? currentId;

    public SongList()
    {
        InitializeComponent();
        Rows.ItemsSource = items;
        Loaded += (_, _) =>
        {
            Library.Changed -= LibraryChanged;
            Library.Changed += LibraryChanged;
            LibraryChanged("");
        };
        Unloaded += (_, _) => Library.Changed -= LibraryChanged;
    }

    public bool ShowActions { get => (bool)GetValue(ShowActionsProperty); set => SetValue(ShowActionsProperty, value); }
    public bool ShowRemove { get => (bool)GetValue(ShowRemoveProperty); set => SetValue(ShowRemoveProperty, value); }
    public bool ShowMove { get => (bool)GetValue(ShowMoveProperty); set => SetValue(ShowMoveProperty, value); }
    public bool ShowDelete { get => (bool)GetValue(ShowDeleteProperty); set => SetValue(ShowDeleteProperty, value); }

    internal event Action<Track>? DeleteRequested;

    internal IReadOnlyList<Track> Tracks => items.Select(item => item.Track).ToArray();
    internal int Count => items.Count;

    internal event Action<int>? PlayRequested;
    internal event Action<Track>? QueueRequested;
    internal event Action<Track, FrameworkElement>? PlaylistRequested;
    internal event Action<int>? RemoveRequested;
    internal event Action<int, int>? MoveRequested;

    internal void Show(IEnumerable<Track> tracks)
    {
        items.Clear();
        Add(tracks);
    }

    internal void Add(IEnumerable<Track> tracks)
    {
        var known = items.Select(item => item.Track.Id).ToHashSet();
        foreach (var track in tracks)
            if (known.Add(track.Id)) items.Add(new SongItem(track) { Current = track.Id == currentId });
    }

    internal void SetCurrent(string? id)
    {
        currentId = id;
        foreach (var item in items) item.Current = item.Track.Id == id;
    }

    internal void BringCurrentIntoView()
    {
        int index = items.ToList().FindIndex(item => item.Current);
        if (index < 0) return;
        Rows.UpdateLayout();
        (Rows.ItemContainerGenerator.ContainerFromIndex(index) as FrameworkElement)?.BringIntoView();
    }

    private void LibraryChanged(string id)
    {
        foreach (var item in items)
            if (id.Length == 0 || item.Track.Id == id) item.Refresh();
    }

    private static SongItem Item(object sender) => (SongItem)((FrameworkElement)sender).DataContext;
    private int IndexOf(object sender) => items.IndexOf(Item(sender));

    private void PlayClick(object sender, RoutedEventArgs e) => PlayRequested?.Invoke(IndexOf(sender));
    private void SaveClick(object sender, RoutedEventArgs e) => Library.Save(Item(sender).Track);
    private void QueueClick(object sender, RoutedEventArgs e) => QueueRequested?.Invoke(Item(sender).Track);
    private void RemoveClick(object sender, RoutedEventArgs e) => RemoveRequested?.Invoke(IndexOf(sender));
    private void DeleteClick(object sender, RoutedEventArgs e) => DeleteRequested?.Invoke(Item(sender).Track);
    private void UpClick(object sender, RoutedEventArgs e) => MoveRequested?.Invoke(IndexOf(sender), -1);
    private void DownClick(object sender, RoutedEventArgs e) => MoveRequested?.Invoke(IndexOf(sender), 1);

    private void PlaylistClick(object sender, RoutedEventArgs e) =>
        PlaylistRequested?.Invoke(Item(sender).Track, (FrameworkElement)sender);
}
