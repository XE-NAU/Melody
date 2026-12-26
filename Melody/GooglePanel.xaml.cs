using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Collection = Melody.GoogleLibrary.Collection;
using Entry = Melody.GoogleLibrary.Entry;

namespace Melody;

public partial class GooglePanel : UserControl
{
    private readonly GoogleLibrary _google = new();
    private readonly List<Entry> _recent = [];
    private Action<string> _openLink = null!;
    private CancellationTokenSource? _pending;
    private Collection _source;
    private Entry? _playlist;
    private string? _previous, _next;

    public GooglePanel() => InitializeComponent();
    internal event Action<string, string>? RoutineRequested;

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
        if (_google.Connected) await LoadAsync(Collection.Likes, null, null, cancel);
        else Status.Text = "";
    }, canCancel: false);

    private async void ConnectClick(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Title = "Select your Google Desktop app OAuth client", Filter = "Google OAuth client JSON (*.json)|*.json" };
        if (picker.ShowDialog(Window.GetWindow(this)) != true) return;
        await RunAsync("Complete sign-in in your browser within three minutes.", async cancel =>
        {
            await _google.ConnectAsync(picker.FileName, cancel);
            await LoadAsync(Collection.Likes, null, null, cancel);
        });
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
            Show([], "", "");
            _playlist = null;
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
        Connect.IsEnabled = Disconnect.IsEnabled = Library.IsEnabled = false;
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
            Connect.IsEnabled = Disconnect.IsEnabled = Library.IsEnabled = true;
            Disconnect.Visibility = _google.Connected || _google.HasSavedLogin ? Visibility.Visible : Visibility.Collapsed;
            Setup.Visibility = _google.Connected ? Visibility.Collapsed : Visibility.Visible;
            Library.Visibility = _google.Connected ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void LikesClick(object sender, RoutedEventArgs e) => Browse(Collection.Likes);
    private void PlaylistsClick(object sender, RoutedEventArgs e) => Browse(Collection.Playlists);
    private void BrowseClick(object sender, RoutedEventArgs e) => Browse(Collection.Tracks, (Entry)((Button)sender).DataContext);
    private void PreviousClick(object sender, RoutedEventArgs e) => Browse(_source, _playlist, _previous);
    private void NextClick(object sender, RoutedEventArgs e) => Browse(_source, _playlist, _next);

    private async void Browse(Collection source, Entry? playlist = null, string? token = null) =>
        await RunAsync("Loading from YouTube…", cancel => LoadAsync(source, playlist, token, cancel));

    private async Task LoadAsync(Collection source, Entry? playlist, string? token, CancellationToken cancel)
    {
        Status.Text = "Loading from YouTube…";
        var page = await _google.ReadAsync(source, playlist?.Id, token, cancel);
        _source = source;
        _playlist = playlist;
        if (source != Collection.Playlists)
        {
            var recent = page.Items.Concat(_recent).DistinctBy(i => i.Id).Take(300).ToArray();
            _recent.Clear();
            _recent.AddRange(recent);
        }
        var (title, description) = source switch
        {
            Collection.Playlists => ("My playlists", "Playlists owned by your YouTube channel. Browse to see available videos."),
            Collection.Tracks => (playlist!.Title, "Videos accessible to your Google account. Playback uses your browser’s YouTube account."),
            _ => ("Liked videos", "Your YouTube likes, including non-music videos. The API returns up to 1,000 likes.")
        };
        Show(page.Items, title, page.Items.Length == 0 ? "No available items on this page. " + description : description, page.Previous, page.Next);
        Status.Text = "Connected to YouTube · Read only";
    }

    private void PicksClick(object sender, RoutedEventArgs e)
    {
        bool music = _recent.Any(i => i.IsMusic);
        var picks = _recent.Where(i => !music || i.IsMusic).Shuffle().Take(10).ToArray();
        Show(picks, "Melody picks", picks.Length == 0
            ? "Load liked videos or browse a playlist first. Melody shuffles tracks you’ve viewed here."
            : $"Melody shuffled {(music ? "music videos" : "videos")} from your recently loaded likes and playlists. These are not Google recommendations.");
    }

    private async void DiscoverClick(object sender, RoutedEventArgs e) =>
        await RunAsync("Finding music from your channels...", async cancel =>
        {
            var picks = await _google.DiscoverAsync(_recent, cancel);
            Show(picks, "Discover", picks.Length == 0
                ? "No new music found. Load more likes or open another playlist and try again."
                : "Melody found other music from channels in your loaded likes and playlists. These are not Google's recommendations.");
            Status.Text = "Connected to YouTube · Read only";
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

    private void Show(Entry[] entries, string title, string description, string? previous = null, string? next = null)
    {
        Section.Text = title;
        Description.Text = description;
        Rows.ItemsSource = entries;
        _previous = previous;
        _next = next;
        PreviousPage.Visibility = previous != null ? Visibility.Visible : Visibility.Collapsed;
        NextPage.Visibility = next != null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void PlayClick(object sender, RoutedEventArgs e) => _openLink(((Entry)((Button)sender).DataContext).Link);

    private void RoutineClick(object sender, RoutedEventArgs e)
    {
        var entry = (Entry)((Button)sender).DataContext;
        RoutineRequested?.Invoke(entry.Title, entry.Link);
    }
}
