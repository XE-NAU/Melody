using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;

namespace Melody;

public partial class OnlinePlayer : Window
{
    private const string Home = "https://music.youtube.com/";
    private const string Blocked = "Only secure YouTube and Google pages can open in Melody.";
    private const string NoMedia = "Start a song or video in the YouTube player first.";
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(750) };
    private CoreWebView2? web;
    private string initialUrl = Home;
    private ulong navigationId;
    private bool closed, reading, ended;
    private string trackName = "";

    internal event Action<string, string, bool, double, double, bool>? PlaybackChanged;
    internal event Func<string, bool>? TrackEnded;
    internal event Action<string?, string?>? TrackChanged;
    internal event Action<string>? Failed;
    internal event Action<string, string>? QueueRequested;

    public OnlinePlayer()
    {
        InitializeComponent();
        Browser.CreationProperties = new CoreWebView2CreationProperties
        {
            UserDataFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Melody", "WebPlayer")
        };
        timer.Tick += ReadPlayback;
    }

    internal void Open(string url, bool activate = true)
    {
        if (closed) return;
        if (!string.IsNullOrWhiteSpace(url))
        {
            if (!Allowed(url, youtubeOnly: true)) Report(Blocked);
            else if (web == null) initialUrl = url;
            else web.Navigate(url);
        }
        if (IsVisible && !activate) return;
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private async void PlayerLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= PlayerLoaded;
        try
        {
            await Browser.EnsureCoreWebView2Async();
            if (closed) return;
            web = Browser.CoreWebView2;
            web.Settings.AreHostObjectsAllowed = false;
            web.Settings.IsWebMessageEnabled = false;
            web.NavigationStarting += Starting;
            web.NavigationCompleted += Completed;
            web.HistoryChanged += (_, _) =>
            {
                if (closed) return;
                Back.IsEnabled = web.CanGoBack;
                Forward.IsEnabled = web.CanGoForward;
            };
            web.NewWindowRequested += (_, args) =>
            {
                args.Handled = true;
                if (Allowed(args.Uri)) web.Navigate(args.Uri);
                else Report(Blocked);
            };
            web.LaunchingExternalUriScheme += (_, args) =>
            {
                args.Cancel = true;
                Report(Blocked);
            };
            Navigation.IsEnabled = true;
            web.Navigate(initialUrl);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            Report("Install the Microsoft Edge WebView2 Runtime, then reopen this player.");
        }
        catch (Exception error) when (WebError(error) || error is DllNotFoundException or BadImageFormatException)
        {
            Report($"Melody couldn’t start WebView2. Check the runtime and local app folder. {error.Message}");
        }
    }

    private static bool WebError(Exception error) =>
        error is COMException or UnauthorizedAccessException or InvalidOperationException or
        ArgumentException or IOException or NotSupportedException or TimeoutException or
        OperationCanceledException or JsonException;

    private static bool Allowed(string url, bool youtubeOnly = false)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !uri.IsDefaultPort || uri.UserInfo.Length != 0) return false;
        var host = uri.IdnHost;
        return host is "youtu.be" or "youtube.com" || host.EndsWith(".youtube.com", StringComparison.Ordinal) ||
               (!youtubeOnly && (host == "google.com" || host.EndsWith(".google.com", StringComparison.Ordinal)));
    }

    private void Starting(object? sender, CoreWebView2NavigationStartingEventArgs args)
    {
        if (!Allowed(args.Uri))
        {
            args.Cancel = true;
            Report(Blocked);
            return;
        }
        navigationId = args.NavigationId;
        timer.Stop();
        if (!IsPlaybackPage(new Uri(args.Uri))) TrackChanged?.Invoke(null, null);
        trackName = "";
        PlaybackChanged?.Invoke("", "", false, 0, 0, false);
        Notice.Visibility = Visibility.Collapsed;
        Site.Text = "Loading…";
    }

    private void Completed(object? sender, CoreWebView2NavigationCompletedEventArgs args)
    {
        if (closed || args.NavigationId != navigationId) return;
        if (!args.IsSuccess || args.HttpStatusCode >= 400)
        {
            Site.Text = "Page unavailable";
            if (args.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                Report("Couldn’t load the page. Check your connection, then select Reload or Home.");
            return;
        }
        var uri = new Uri(web!.Source);
        Site.Text = uri.IdnHost;
        ended = false;
        if (IsPlaybackPage(uri)) timer.Start();
    }

    private static bool IsPlaybackPage(Uri uri) => uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort &&
        uri.IdnHost is "music.youtube.com" or "www.youtube.com";

    private void BackClick(object sender, RoutedEventArgs e) => web?.GoBack();
    private void ForwardClick(object sender, RoutedEventArgs e) => web?.GoForward();
    private void ReloadClick(object sender, RoutedEventArgs e) => web?.Reload();
    private void HomeClick(object sender, RoutedEventArgs e) => Browse(Home);
    private void LibraryClick(object sender, RoutedEventArgs e) => Browse(Home + "library");

    private void Browse(string url)
    {
        TrackChanged?.Invoke(null, null);
        web?.Navigate(url);
    }

    private void EnqueueClick(object sender, RoutedEventArgs e)
    {
        if (web == null || !TrackShelfState.TryNormalize(web.Source, out var link))
        {
            Report("Open a track or playlist, then choose + Queue.");
            return;
        }
        QueueRequested?.Invoke(link.Contains("/playlist?") ? "" : trackName, link);
    }

    private void Report(string reason)
    {
        if (closed) return;
        Message.Text = reason;
        Notice.Visibility = Visibility.Visible;
        Failed?.Invoke(reason);
    }

    // Recheck the origin inside the document in case navigation raced the WebView call.
    private async Task<string?> RunAsync(string action)
    {
        if (closed || !timer.IsEnabled || web == null || !IsPlaybackPage(new Uri(web.Source))) return null;
        var id = navigationId;
        var result = await web.ExecuteScriptAsync($$"""
            (() => {
                if (location.origin !== "https://music.youtube.com" && location.origin !== "https://www.youtube.com")
                    return null;
                const media = [...document.querySelectorAll('video,audio')].filter(m => m.readyState > 0);
                const m = media.find(m => !m.paused && !m.ended) ?? media.find(m => !m.ended) ?? media[0];
                if (!m) return null;
                const info = navigator.mediaSession?.metadata;
                const advert = !!document.querySelector('.ad-showing, .ad-interrupting');
                {{action}}
            })()
            """);
        return !closed && timer.IsEnabled && id == navigationId && result != "null" ? result : null;
    }

    private sealed record PlaybackState(string Title, string Artist, bool Playing, double Position,
        double Duration, bool RepeatOne, string? Finished, string? Video, string? Playlist);

    private async void ReadPlayback(object? sender, EventArgs e)
    {
        if (reading) return;
        reading = true;
        try
        {
            var json = await RunAsync("""
                // Autoplay can start the next song before the next desktop update.
                const key = Symbol.for("melody.playback.events");
                if (!window[key]) {
                    const events = window[key] = { finished: null };
                    document.addEventListener("ended", event => {
                        if (event.target instanceof HTMLMediaElement && !event.target.loop &&
                            !document.querySelector('.ad-showing, .ad-interrupting'))
                            events.finished = new URLSearchParams(location.search).get("v");
                    }, true);
                }
                const params = new URLSearchParams(location.search);
                const video = params.get("v");
                const finished = window[key].finished || (!advert && m.ended ? video : null);
                window[key].finished = null;
                return { Title: info?.title || document.title, Artist: info?.artist ?? "", Playing: !m.paused && !m.ended,
                         Position: Number.isFinite(m.currentTime) ? m.currentTime : 0, Duration: Number.isFinite(m.duration) ? m.duration : 0,
                         RepeatOne: m.loop, Finished: finished, Video: video, Playlist: params.get("list") };
                """);
            if (json == null || JsonSerializer.Deserialize<PlaybackState>(json) is not { } state)
            {
                if (trackName.Length > 0 && !closed)
                {
                    trackName = "";
                    PlaybackChanged?.Invoke("", "", false, 0, 0, false);
                }
                return;
            }
            if (state.Finished != null && !ended && TrackEnded?.Invoke(state.Finished) == true) return;
            ended = state.Finished != null;
            TrackChanged?.Invoke(state.Video, state.Playlist);
            trackName = state.Title;
            PlaybackChanged?.Invoke(state.Title, state.Artist, state.Playing, state.Position, state.Duration, state.RepeatOne);
        }
        catch (Exception error) when (WebError(error))
        {
            timer.Stop();
            Report("Melody couldn’t read playback. Use the controls on the page or select Reload.");
        }
        finally { reading = false; }
    }

    internal async Task<string?> CommandAsync(string command, double value = 0)
    {
        if (command == "seek" && (!double.IsFinite(value) || value < 0)) return "Choose a valid playback position.";
        var action = command switch
        {
            "pause" => "m.pause();",
            "toggle" => """
                if (!m.paused) m.pause();
                else {
                    m.play();
                    if (m.paused) return "Select Play in the YouTube player to start playback.";
                }
                """,
            "next" or "previous" => $$"""
                if (advert) return "Use YouTube’s player controls during an advertisement.";
                const selector = location.hostname === "music.youtube.com"
                    ? "ytmusic-player-bar .{{command}}-button"
                    : ".ytp-{{(command == "previous" ? "prev" : "next")}}-button";
                const button = document.querySelector(selector);
                if (!button || !button.getClientRects().length || button.disabled ||
                    button.getAttribute("aria-disabled") === "true")
                    return "No {{command}} track is available. Try the queue in Melody.";
                button.click();
                """,
            "repeat" => """
                if (advert || !info?.title || !Number.isFinite(m.duration) || !m.seekable.length)
                    return "Repeat is unavailable for this media.";
                m.loop = !m.loop;
                """,
            "seek" => $$"""
                const time = {{JsonSerializer.Serialize(value)}};
                if (advert || !info?.title || !Number.isFinite(m.duration) || time >= m.duration ||
                    !Array.from({length: m.seekable.length}, (_, i) => i)
                          .some(i => m.seekable.start(i) <= time && time <= m.seekable.end(i)))
                    return "YouTube doesn’t offer seeking to that position.";
                m.currentTime = time;
                """,
            _ => null
        };
        if (action == null) return "That playback command isn’t supported.";
        try
        {
            var result = await RunAsync(action + "\nreturn '';").WaitAsync(TimeSpan.FromSeconds(4));
            if (result == null) return NoMedia;
            return JsonSerializer.Deserialize<string>(result) is { Length: > 0 } reason ? reason : null;
        }
        catch (Exception error) when (WebError(error))
        {
            return "The player didn’t respond. Use the controls on the page or select Reload.";
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        closed = true;
        timer.Stop();
        timer.Tick -= ReadPlayback;
        Browser.Dispose();
        web = null;
        base.OnClosed(e);
    }
}
