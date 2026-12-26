using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Collection = Melody.GoogleLibrary.Collection;
using Entry = Melody.GoogleLibrary.Entry;

namespace Melody;

public partial class GooglePanel : UserControl
{
    private sealed record Shelf(Collection Source, GoogleLibrary.Page Page, Entry? Playlist, string? Search);

    private readonly GoogleLibrary _google = new();
    private readonly List<Entry> _recent = [];
    private Action<string> _openLink = null!;
    private CancellationTokenSource? _pending;
    private CancellationTokenSource _artwork = new();
    private Shelf? _current, _playlists;

    public GooglePanel() => InitializeComponent();
    internal event Action<string, string>? RoutineRequested;
    internal event Action<string, string>? QueueRequested;

    internal void Initialize(Action<string> openLink)
    {
        _openLink = openLink;
        if (IsVisible) Restore();
        else IsVisibleChanged += FirstShown;
    }

    private void FirstShown(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!IsVisible) return;
        IsVisibleChanged -= FirstShown;
        Restore();
    }

    private async void Restore() => await RunAsync("Checking saved login…", async cancel =>
    {
        await _google.RestoreAsync();
        if (_google.Connected) await LoadAsync(Collection.Likes, cancel);
        else Status.Text = "";
    }, canCancel: false);

    private void ConnectClick(object sender, RoutedEventArgs e)
    {
        if (File.Exists(GoogleLibrary.ClientPath)) SignIn(GoogleLibrary.ClientPath);
        else
        {
            Instructions.IsExpanded = true;
            Status.Text = "Native sync needs an OAuth client. Choose a Desktop app JSON below, or use the YouTube Music library above without a developer setup.";
        }
    }

    private void ChooseClientClick(object sender, RoutedEventArgs e)
    {
        Instructions.IsExpanded = true;
        Status.Text = "Select your Desktop app OAuth JSON from Google Cloud, or follow the setup steps above.";
        var picker = new OpenFileDialog
        {
            Title = "Choose the Desktop app OAuth JSON downloaded from Google Cloud",
            Filter = "Google OAuth client JSON (*.json)|*.json"
        };
        if (picker.ShowDialog(Window.GetWindow(this)) == true) SignIn(picker.FileName);
    }

    private async void SignIn(string path)
    {
        Instructions.IsExpanded = false;
        await RunAsync("Complete sign-in in your browser within three minutes.", async cancel =>
        {
            await _google.ConnectAsync(path, cancel);
            await LoadAsync(Collection.Likes, cancel);
        });
        if (!_google.Connected) Instructions.IsExpanded = true;
    }

    private async void DisconnectClick(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(Window.GetWindow(this),
            "Forget this login and revoke this Google Cloud project's access? This also affects other clients using the same project for this account.",
            "Disconnect Google", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        await RunAsync("Disconnecting…", async _ =>
        {
            bool revoked = await _google.DisconnectAsync();
            _recent.Clear();
            _playlists = null;
            Query.Clear();
            IncludeAll.IsChecked = false;
            Show([], "", "", null);
            Status.Text = revoked ? "Disconnected. Google access revoked."
                : "Login removed locally. Google revocation could not be confirmed. Check myaccount.google.com/permissions.";
        }, canCancel: false);
    }

    private void CancelClick(object sender, RoutedEventArgs e) => _pending?.Cancel();

    private async Task RunAsync(string message, Func<CancellationToken, Task> action, bool canCancel = true)
    {
        if (_pending != null) return;
        using var pending = new CancellationTokenSource();
        _pending = pending;
        Setup.IsEnabled = Disconnect.IsEnabled = Library.IsEnabled = false;
        Cancel.Visibility = canCancel ? Visibility.Visible : Visibility.Collapsed;
        Status.Text = message;
        Status.BringIntoView();
        try { await action(pending.Token); }
        catch (Exception ex) when (ex is OperationCanceledException or InvalidDataException or JsonException or
            Win32Exception or SocketException or HttpRequestException or IOException or UnauthorizedAccessException or
            KeyNotFoundException or InvalidOperationException or FormatException or System.Runtime.InteropServices.COMException)
        {
            Status.Text = ex switch
            {
                OperationCanceledException when pending.IsCancellationRequested => "Canceled.",
                OperationCanceledException => "The request timed out. Check your connection and try again.",
                InvalidDataException => ex.Message,
                JsonException => "Invalid JSON. Check the downloaded client file or retry the Google request.",
                SocketException => "Could not start the local sign-in callback. Allow connections to 127.0.0.1 and try again.",
                Win32Exception => "Could not open your default browser. Check Windows default apps.",
                HttpRequestException => "Could not reach Google. Check your connection and try again.",
                IOException or UnauthorizedAccessException => "Could not read or remove a login file. Check file permissions and retry.",
                _ => $"Could not read the Google response ({ex.GetType().Name}). Retry or disconnect and sign in again."
            };
        }
        finally
        {
            _pending = null;
            Cancel.Visibility = Visibility.Collapsed;
            Setup.IsEnabled = Disconnect.IsEnabled = Library.IsEnabled = true;
            Disconnect.Visibility = _google.Connected || _google.HasSavedLogin ? Visibility.Visible : Visibility.Collapsed;
            Setup.Visibility = _google.Connected ? Visibility.Collapsed : Visibility.Visible;
            Library.Visibility = _google.Connected ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void LikesClick(object sender, RoutedEventArgs e) => Browse(Collection.Likes);
    private void PlaylistsClick(object sender, RoutedEventArgs e) => Browse(Collection.Playlists);
    private void BrowseClick(object sender, RoutedEventArgs e) => Browse(Collection.Tracks, (Entry)((Button)sender).DataContext);
    private void BackClick(object sender, RoutedEventArgs e)
    {
        if (_playlists != null) ShowPage(_playlists);
    }

    private void IncludeAllClick(object sender, RoutedEventArgs e)
    {
        if (_current is { Source: Collection.Likes }) ShowPage(_current);
    }

    private void SearchKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        SearchClick(sender, e);
    }

    private void SearchClick(object sender, RoutedEventArgs e)
    {
        var search = Query.Text.Trim();
        if (search.Length == 0)
        {
            Status.Text = "Enter a song or artist to search YouTube.";
            Query.Focus();
            return;
        }
        Browse(Collection.Search, search: search);
    }

    private void PreviousClick(object sender, RoutedEventArgs e) => ChangePage(_current?.Page.Previous);
    private void NextClick(object sender, RoutedEventArgs e) => ChangePage(_current?.Page.Next);

    private void ChangePage(string? token)
    {
        // A draft in the search box must not change the query associated with a page token.
        if (token != null && _current != null)
            Browse(_current.Source, _current.Playlist, token, _current.Search);
    }

    private async void Browse(Collection source, Entry? playlist = null, string? token = null, string? search = null) =>
        await RunAsync("Loading from YouTube…", cancel => LoadAsync(source, cancel, playlist, token, search));

    private async Task LoadAsync(Collection source, CancellationToken cancel, Entry? playlist = null,
        string? token = null, string? search = null)
    {
        Status.Text = source == Collection.Search ? "Searching YouTube for music…" : "Loading from YouTube…";
        Cancel.Visibility = Visibility.Visible;
        var page = await _google.ReadAsync(source, playlist?.Id, token, cancel, search);
        if (source is Collection.Likes or Collection.Tracks)
        {
            var recent = page.Items.Concat(_recent).DistinctBy(i => i.Id).Take(300).ToArray();
            _recent.Clear();
            _recent.AddRange(recent);
        }
        var shelf = new Shelf(source, page, playlist, search);
        if (source == Collection.Playlists) _playlists = shelf;
        ShowPage(shelf);
    }

    private void ShowPage(Shelf shelf)
    {
        var items = shelf.Page.Items;
        var musicOnly = shelf.Source == Collection.Likes && IncludeAll.IsChecked != true;
        if (musicOnly) items = items.Where(i => i.IsMusic).ToArray();
        var (title, description, active) = shelf.Source switch
        {
            Collection.Playlists => ("My playlists", "Playlists owned by your YouTube channel.", Playlists),
            Collection.Tracks => (shelf.Playlist!.Title, "Available videos in playlist order.", Playlists),
            Collection.Search => ($"Results for “{shelf.Search}”", "Videos in YouTube’s Music category.", (Button?)null),
            _ when musicOnly => ("Liked music", "Music on this page of your YouTube likes.", Likes),
            _ => ("Liked videos", "All YouTube likes on this page, including non-music videos.", Likes)
        };
        if (items.Length == 0)
            description = shelf.Source switch
            {
                Collection.Search => "No music found. Try another song or artist.",
                Collection.Playlists => "No playlists owned by this channel on this page.",
                Collection.Tracks => "No accessible tracks on this page.",
                _ when shelf.Page.Items.Length > 0 => "No music on this page. Include other likes or check another page.",
                _ => "No likes found for this YouTube channel."
            };
        Show(items, title, description, active, shelf);
    }

    private void PicksClick(object sender, RoutedEventArgs e)
    {
        bool music = _recent.Any(i => i.IsMusic);
        var picks = _recent.Where(i => !music || i.IsMusic).Shuffle().Take(10).ToArray();
        Show(picks, "Melody picks", picks.Length == 0
            ? "Load likes or browse a playlist first. Melody shuffles tracks you’ve viewed here."
            : $"Shuffled {(music ? "music" : "videos")} from your loaded likes and playlists, picked by Melody.", Picks);
    }

    private async void DiscoverClick(object sender, RoutedEventArgs e) =>
        await RunAsync("Finding music from your channels…", async cancel =>
        {
            var picks = await _google.DiscoverAsync(_recent, cancel);
            Show(picks, "Discover", picks.Length == 0
                ? "No new music found. Load more likes or open another playlist and try again."
                : "More music from channels in your loaded likes and playlists, picked by Melody.", Discover);
        });

    private void SetupClick(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                "https://console.cloud.google.com/apis/library/youtube.googleapis.com") { UseShellExecute = true })?.Dispose();
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            Status.Text = $"Could not open Google Cloud: {error.Message}";
        }
    }

    private void Show(Entry[] entries, string title, string description, Button? active, Shelf? shelf = null)
    {
        _current = shelf;
        Status.Text = "";
        foreach (var button in new[] { Likes, Playlists, Picks, Discover })
            button.Tag = button == active ? "Selected" : null;
        Section.Text = title;
        Description.Text = description;
        Back.Visibility = shelf?.Source == Collection.Tracks ? Visibility.Visible : Visibility.Collapsed;
        IncludeAll.Visibility = shelf?.Source == Collection.Likes ? Visibility.Visible : Visibility.Collapsed;
        PreviousPage.Visibility = shelf?.Page.Previous != null ? Visibility.Visible : Visibility.Collapsed;
        NextPage.Visibility = shelf?.Page.Next != null ? Visibility.Visible : Visibility.Collapsed;
        _artwork.Cancel();
        _artwork.Dispose();
        _artwork = new();
        Rows.ItemsSource = entries;
    }

    private async void ArtworkLoaded(object sender, RoutedEventArgs e)
    {
        var image = (Image)sender;
        if (image.Source != null || image.DataContext is not Entry { Thumbnail: { } thumbnail } entry) return;
        var cancel = _artwork.Token;
        try
        {
            var bytes = await GoogleLibrary.ReadThumbnailAsync(thumbnail, cancel);
            if (cancel.IsCancellationRequested || !ReferenceEquals(image.DataContext, entry)) return;
            using var stream = new MemoryStream(bytes);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth = 176;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            image.Source = bitmap;
        }
        catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException or IOException or
            NotSupportedException or ArgumentException or InvalidOperationException or FormatException or
            System.Runtime.InteropServices.COMException)
        {
            if (!cancel.IsCancellationRequested && ReferenceEquals(image.DataContext, entry))
                image.ToolTip = "Artwork unavailable. Try refreshing the library.";
        }
    }

    private void PlayClick(object sender, RoutedEventArgs e) => _openLink(((Entry)((Button)sender).DataContext).Link);

    private void QueueClick(object sender, RoutedEventArgs e)
    {
        var entry = (Entry)((Button)sender).DataContext;
        QueueRequested?.Invoke(entry.Title, entry.Link);
    }

    private void RoutineClick(object sender, RoutedEventArgs e)
    {
        var entry = (Entry)((Button)sender).DataContext;
        RoutineRequested?.Invoke(entry.Title, entry.Link);
    }
}
