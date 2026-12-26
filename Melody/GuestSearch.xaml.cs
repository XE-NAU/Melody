using System.Collections.ObjectModel;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Entry = Melody.TrackShelfState.Entry;
using Track = Melody.GuestCatalog.Track;

namespace Melody;

public partial class GuestSearch : UserControl
{
    private readonly ObservableCollection<Track> tracks = [];
    private CancellationTokenSource? search;
    private string query = "";
    private string? next;
    private bool videos;

    internal event Action<IReadOnlyList<Entry>, int>? PlayRequested;
    internal event Action<Entry>? QueueRequested;
    internal event Action<Entry>? PlaylistRequested;

    public GuestSearch()
    {
        InitializeComponent();
        Results.ItemsSource = tracks;
    }

    internal void FocusSearch()
    {
        Query.BringIntoView();
        Query.Focus();
        Query.SelectAll();
    }

    internal void Stop()
    {
        search?.Cancel();
        search?.Dispose();
        search = null;
        tracks.Clear();
        next = null;
        More.Visibility = Retry.Visibility = PageStatus.Visibility = Visibility.Collapsed;
        Explore.Visibility = Visibility.Visible;
        Status.Text = "Search YouTube Music without signing in.";
    }

    private void QueryChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsInitialized) return;
        Hint.Visibility = Query.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Clear.Visibility = Query.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (string.IsNullOrWhiteSpace(Query.Text)) Stop();
    }

    private void ClearClick(object sender, RoutedEventArgs e)
    {
        Query.Clear();
        FocusSearch();
    }

    private void QueryKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        StartSearch();
    }

    private void SearchClick(object sender, RoutedEventArgs e) => StartSearch();

    private void FilterChanged(object sender, RoutedEventArgs e)
    {
        if (IsInitialized && !string.IsNullOrWhiteSpace(Query.Text)) StartSearch();
    }

    private void GenreClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not Button button) return;
        Query.Text = $"{button.Content} music";
        StartSearch();
    }

    private void StartSearch()
    {
        Stop();
        query = Query.Text.Trim();
        if (query.Length == 0)
        {
            Status.Text = "Enter a song, artist or album, or choose a genre below.";
            FocusSearch();
            return;
        }
        videos = Videos.IsChecked == true;
        search = new CancellationTokenSource();
        Explore.Visibility = Visibility.Collapsed;
        LoadPage();
    }

    private void MoreClick(object sender, RoutedEventArgs e) => LoadPage();

    private void RetryClick(object sender, RoutedEventArgs e)
    {
        if (query != Query.Text.Trim()) StartSearch();
        else LoadPage();
    }

    private async void LoadPage()
    {
        if (search == null) return;
        var token = search.Token;
        More.Visibility = Retry.Visibility = Visibility.Collapsed;
        string type = videos ? "videos" : "songs";
        if (next == null) Status.Text = $"Searching for {type}…";
        else
        {
            PageStatus.Text = "Loading more results…";
            PageStatus.Visibility = Visibility.Visible;
        }
        try
        {
            var page = await GuestCatalog.SearchPageAsync(query, videos, next, token);
            if (token.IsCancellationRequested) return;
            PageStatus.Visibility = Visibility.Collapsed;
            var ids = tracks.Select(track => track.Id).ToHashSet();
            int previousCount = tracks.Count;
            foreach (var track in page.Items)
                if (ids.Add(track.Id)) tracks.Add(track);

            next = tracks.Count > previousCount && page.Next != next ? page.Next : null;
            More.Visibility = next == null ? Visibility.Collapsed : Visibility.Visible;
            Status.Text = tracks.Count == 0
                ? $"No {type} found. Try a different spelling or switch to {(videos ? "Songs" : "Videos")}."
                : $"{tracks.Count} {(tracks.Count == 1 ? "result" : "results")} for “{query}” · YouTube Music";
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or IOException)
        {
            if (token.IsCancellationRequested) return;
            if (next == null) Status.Text = "Couldn’t search YouTube Music. Check your connection and try again.";
            else PageStatus.Text = "Couldn’t load more results. Try again.";
            Retry.Visibility = Visibility.Visible;
        }
    }

    private async void ArtworkLoaded(object sender, RoutedEventArgs e)
    {
        var image = (Image)sender;
        if (search == null || image.Source != null || image.DataContext is not Track { Thumbnail: { } url } track) return;
        var token = search.Token;
        try
        {
            var bytes = await GuestCatalog.ReadThumbnailAsync(url, token);
            if (token.IsCancellationRequested || !ReferenceEquals(image.DataContext, track)) return;
            using var stream = new MemoryStream(bytes);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelHeight = 100;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            image.Source = bitmap;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException
            or NotSupportedException or FileFormatException or ArgumentException or COMException)
        {
            if (!token.IsCancellationRequested && ReferenceEquals(image.DataContext, track))
                image.ToolTip = "Cover image unavailable.";
        }
    }

    private static Entry ToEntry(Track track) =>
        new($"{track.Title} — {track.Artist}", $"https://www.youtube.com/watch?v={track.Id}");

    private void PlayClick(object sender, RoutedEventArgs e)
    {
        int index = tracks.IndexOf((Track)((Button)sender).DataContext);
        if (index >= 0) PlayRequested?.Invoke(tracks.Select(ToEntry).ToArray(), index);
    }

    private void QueueClick(object sender, RoutedEventArgs e) =>
        QueueRequested?.Invoke(ToEntry((Track)((Button)sender).DataContext));

    private void PlaylistClick(object sender, RoutedEventArgs e) =>
        PlaylistRequested?.Invoke(ToEntry((Track)((Button)sender).DataContext));
}
