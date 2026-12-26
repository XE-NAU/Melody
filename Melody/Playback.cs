using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using RepeatMode = Windows.Media.MediaPlaybackAutoRepeatMode;

namespace Melody;

public partial class MainWindow
{
    private const string LibraryUrl = "https://music.youtube.com/library";
    private const string Local = "local";
    private const string Online = "online";
    private OnlinePlayer? onlinePlayer;
    private string onlineTitle = "";
    private string onlineArtist = "";
    private bool onlinePlaying;
    private bool onlineRepeat;
    private double onlinePosition;
    private double onlineDuration;
    private readonly BrowserMedia browser = new();
    private readonly MediaPlayer player = new();
    private readonly SleepTimer timer = new();
    private IReadOnlyList<MediaSource> sessions = [];
    private string? selectedId = Online;
    private string[] queue = [];
    private int index;
    private bool localPlaying;
    private RepeatMode localRepeat;
    private bool rebuilding;
    private bool commanding;
    private bool refreshing;
    private bool pollNext;
    private bool pollingFailed;

    private sealed record Choice(string? Id, string Label);
    private MediaSource? Selected => selectedId == null
        ? sessions.FirstOrDefault()
        : sessions.FirstOrDefault(s => s.Id == selectedId);

    private void InitializePlayback()
    {
        player.MediaEnded += (_, _) =>
        {
            if (selectedId != Local) return;
            if (FollowingTrack(index, queue.Length, localRepeat) is int following)
            {
                if (following != index) PlayLocal(following);
                else
                {
                    player.Position = TimeSpan.Zero;
                    player.Play();
                }
            }
            else
            {
                player.Stop();
                localPlaying = false;
                RenderPlayback();
            }
        };
        player.MediaFailed += (_, e) =>
        {
            localPlaying = false;
            ShowNotice($"Windows could not play this file: {e.ErrorException.Message}");
            RenderPlayback();
        };
        player.MediaOpened += (_, _) =>
        {
            if (selectedId == Local && !player.HasAudio)
            {
                StopLocal();
                ShowNotice("This file has no playable audio track.");
                RenderPlayback();
            }
        };
        UpdateChoices();
    }

    internal static int? FollowingTrack(int current, int length, RepeatMode repeat) =>
        repeat == RepeatMode.Track ? current :
        current + 1 < length ? current + 1 :
        repeat == RepeatMode.List ? 0 : null;

    internal static RepeatMode NextMode(RepeatMode repeat) => repeat switch
    {
        RepeatMode.None => RepeatMode.List,
        RepeatMode.List => RepeatMode.Track,
        _ => RepeatMode.None
    };

    private async void LoopClick(object sender, RoutedEventArgs e)
    {
        if (selectedId == Online)
        {
            if (onlinePlayer == null) ShowNotice("Start an online track before turning on repeat.");
            else await OnlineCommand("repeat");
            return;
        }
        if (selectedId == Local)
        {
            localRepeat = NextMode(localRepeat);
            RenderPlayback();
            ShowNotice(localRepeat switch
            {
                RepeatMode.Track => "Repeating this track.",
                RepeatMode.List => "Repeating the queue.",
                _ => "Repeat off."
            });
            return;
        }
        if (Selected is not { Repeat: { } mode } source)
        {
            ShowNotice("This player does not expose repeat to Windows. Use repeat in the player.");
            return;
        }
        try
        {
            if (!await source.RepeatAsync(NextMode(mode))) ShowNotice("Repeat was not accepted by this player.");
            else await RefreshMedia();
        }
        catch (Exception error) when (MediaError(error)) { ShowNotice($"Could not change repeat: {error.Message}"); }
    }

    private void UpdateProgress()
    {
        if (Seek.IsMouseCaptureWithin) return;
        var source = Selected;
        var local = selectedId == Local;
        bool online = selectedId == Online;
        var end = online ? TimeSpan.FromSeconds(onlineDuration) :
            local && player.NaturalDuration.HasTimeSpan ? player.NaturalDuration.TimeSpan :
            source?.Timeline.EndTime ?? TimeSpan.Zero;
        Timeline.Visibility = end > TimeSpan.Zero ? Visibility.Visible : Visibility.Collapsed;
        if (end <= TimeSpan.Zero) return;
        var position = online ? TimeSpan.FromSeconds(onlinePosition) : local ? player.Position : source!.Timeline.Position;
        if (!local && !online && source!.Playing && source.Timeline.LastUpdatedTime != default)
        {
            var offset = DateTimeOffset.UtcNow - source.Timeline.LastUpdatedTime;
            if (offset > TimeSpan.Zero && offset < end) position += offset;
        }
        Seek.IsEnabled = online || local || source?.CanSeek == true;
        Seek.Maximum = end.TotalSeconds;
        Seek.Value = Math.Clamp(position.TotalSeconds, 0, end.TotalSeconds);
        Elapsed.Text = FormatTime(TimeSpan.FromSeconds(Seek.Value));
        Duration.Text = FormatTime(end);
    }

    private static string FormatTime(TimeSpan value) => $"{(int)value.TotalMinutes}:{value.Seconds:00}";

    private void SeekReleased(object sender, System.Windows.Input.MouseButtonEventArgs e) => SeekToSelection();
    private void SeekKeyUp(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key is System.Windows.Input.Key.Left or System.Windows.Input.Key.Right or System.Windows.Input.Key.Home
            or System.Windows.Input.Key.End or System.Windows.Input.Key.PageUp or System.Windows.Input.Key.PageDown)
            SeekToSelection();
    }

    private async void SeekToSelection()
    {
        var position = TimeSpan.FromSeconds(Seek.Value);
        try
        {
            if (selectedId == Online) await OnlineCommand("seek", position.TotalSeconds);
            else if (selectedId == Local) player.Position = position;
            else if (Selected is { CanSeek: true } source && !await source.SeekAsync(position))
                ShowNotice("This player could not seek to that position.");
        }
        catch (Exception error) when (MediaError(error)) { ShowNotice($"Could not seek: {error.Message}"); }
    }

    private async void Tick(object? sender, EventArgs e)
    {
        UpdateProgress();
        var expired = timer.TakeExpired(DateTimeOffset.UtcNow);
        UpdateTimer();
        if (expired != null) await ExpireTimer(expired);
        pollNext = !pollNext;
        if (pollNext && !closing && (selectedId is not (Local or Online) || LibraryPanel.IsVisible ||
            timer.Target is not (null or Local or Online)))
            await RefreshMedia();
    }

    private static bool MediaError(Exception error) =>
        error is COMException or UnauthorizedAccessException or InvalidOperationException or
            NotSupportedException or IOException or OperationCanceledException;

    private async Task RefreshMedia()
    {
        if (refreshing || closing) return;
        refreshing = true;
        try
        {
            sessions = await browser.RefreshAsync();
            if (closing) return;
            if (pollingFailed) ShowNotice("Windows media controls reconnected.");
            pollingFailed = false;
            UpdateChoices();
            RenderPlayback();
        }
        catch (Exception error) when (MediaError(error))
        {
            sessions = [];
            if (!pollingFailed) ShowNotice($"Windows media controls unavailable: {error.Message}");
            pollingFailed = true;
            UpdateChoices();
            RenderPlayback();
        }
        finally { refreshing = false; }
    }

    private void UpdateChoices()
    {
        if (Sources.IsDropDownOpen) return;
        var choices = new List<Choice> { new(Online, "Melody / online music"), new(null, "Active browser session") };
        choices.AddRange(sessions.Select(s => new Choice(s.Id, $"{s.App} - {s.Title}")));
        if (selectedId == Local) choices.Add(new(Local, "Local files"));
        else if (selectedId is not (null or Online) && Selected is null) choices.Add(new(selectedId, "Session ended / choose another"));
        if (Sources.Items.Cast<Choice>().SequenceEqual(choices) &&
            Sources.SelectedItem is Choice current && current.Id == selectedId) return;
        rebuilding = true;
        Sources.ItemsSource = choices;
        Sources.SelectedItem = choices.First(c => c.Id == selectedId);
        rebuilding = false;
    }

    private void SourceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (rebuilding || Sources.SelectedItem is not Choice choice || choice.Id == selectedId) return;
        StopLocal();
        if (choice.Id != Online) onlinePlayer?.Close();
        selectedId = choice.Id;
        ShowNotice("");
        RenderPlayback();
    }

    private void RenderPlayback()
    {
        var session = Selected;
        bool local = selectedId == Local;
        bool online = selectedId == Online;
        bool playing = online ? onlinePlaying : local ? localPlaying : session?.Playing == true;
        SourceLabel.Text = online ? "Melody  /  YouTube Music" : local ? "Local files" : session?.App ?? "Browser";
        Track.Text = online ? (onlineTitle.Length > 0 ? onlineTitle : "Ready to listen") :
            local ? Path.GetFileNameWithoutExtension(queue[index]) :
            session is null ? "No active session" : string.IsNullOrWhiteSpace(session.Title) ? session.App : session.Title;
        Artist.Text = online ? (onlineTitle.Length > 0 ? onlineArtist : "Search for a song or open your library") :
            local ? $"File {index + 1} of {queue.Length}" :
            session is null ? "Choose a playback source" : string.IsNullOrWhiteSpace(session.Artist) ? session.App : session.Artist;
        Play.Content = playing ? "\uE769" : "\uE768";
        Play.ToolTip = playing ? "Pause" : online && onlinePlayer == null ? "Open Melody player" : "Play";
        var repeat = online ? onlineRepeat ? RepeatMode.Track : RepeatMode.None : local ? localRepeat : session?.Repeat;
        Loop.Content = widget.Loop.Content = repeat == RepeatMode.Track ? "\uE8ED" : "\uE8EE";
        Loop.ToolTip = widget.Loop.ToolTip = repeat switch
        {
            RepeatMode.None => "Repeat off",
            RepeatMode.List => "Repeat queue",
            RepeatMode.Track => "Repeat one",
            _ => "Change repeat in the player"
        };
        var loopColor = repeat is RepeatMode.Track or RepeatMode.List ? "Accent" : "Muted";
        Loop.SetResourceReference(ForegroundProperty, loopColor);
        widget.Loop.SetResourceReference(ForegroundProperty, loopColor);
        Previous.IsEnabled = Next.IsEnabled = !commanding && (onlinePlayer != null || local || session != null);
        Play.IsEnabled = !commanding;
        Art.SetPlaying(playing);
        widget.TitleLine.Text = Track.Text;
        widget.ArtistLine.Text = Artist.Text;
        widget.Play.Content = Play.Content;
        widget.Play.ToolTip = Play.ToolTip;
        widget.Play.IsEnabled = Play.IsEnabled;
        widget.Previous.IsEnabled = Previous.IsEnabled;
        widget.Next.IsEnabled = Next.IsEnabled;
        widget.Art.SetPlaying(playing);
        UpdateProgress();
    }

    private async void TransportClick(object sender, RoutedEventArgs e)
    {
        ShowNotice("");
        if (selectedId == Online)
        {
            if (onlinePlayer == null) OpenOnline("");
            else if (sender == Play) await OnlineCommand("toggle");
            else if (!Shelf.Advance(sender == Next ? 1 : -1))
                await OnlineCommand(sender == Next ? "next" : "previous");
            return;
        }
        if (selectedId == Local)
        {
            if (sender == Play)
            {
                if (localPlaying) player.Pause();
                else player.Play();
                localPlaying = !localPlaying;
                RenderPlayback();
            }
            else PlayLocal((index + (sender == Next ? 1 : -1) + queue.Length) % queue.Length);
            return;
        }
        if (Selected is not { } source)
        {
            ShowNotice("Select an active browser session or switch to Melody in Files & sources.");
            return;
        }
        commanding = true;
        RenderPlayback();
        try
        {
            var result = await (sender == Play ? source.ToggleAsync()
                : sender == Next ? source.NextAsync() : source.PreviousAsync());
            if (!result) ShowNotice("This session did not accept the command. Try the controls in the player.");
            await RefreshMedia();
        }
        catch (Exception error) when (MediaError(error))
        {
            ShowNotice($"Could not control {source.App}: {error.Message}");
        }
        finally
        {
            commanding = false;
            if (!closing) RenderPlayback();
        }
    }

    private void LibraryClick(object sender, RoutedEventArgs e) => OpenOnline(LibraryUrl);
    private void RecommendationsClick(object sender, RoutedEventArgs e) => OpenOnline("https://music.youtube.com/");
    private void SearchClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(Query.Text))
        {
            ShowNotice("Enter an artist, song or album to search on YouTube Music.");
            return;
        }
        var text = Query.Text.Trim();
        OpenOnline(Uri.TryCreate(text, UriKind.Absolute, out _) ? text :
            "https://music.youtube.com/search?q=" + Uri.EscapeDataString(text));
    }

    private void SearchKey(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter) SearchClick(sender, e);
    }
    private void LinkClick(object sender, RoutedEventArgs e)
    {
        if (!TrackShelfState.TryNormalize(Link.Text.Trim(), out var link))
        {
            ShowNotice("Paste a full YouTube or YouTube Music track or playlist link.");
            return;
        }
        OpenOnline(link);
    }

    private void OpenPlayerClick(object sender, RoutedEventArgs e) => OpenOnline("");

    private bool OpenOnline(string link, bool fromQueue = false, bool activate = true)
    {
        if (link.Length > 0 && !YouTube.ValidLink(link))
        {
            ShowNotice("Paste a full https:// YouTube or YouTube Music track or playlist link.");
            return false;
        }
        if (!fromQueue && link.Length > 0) Shelf.DetachPlayback();
        ShowNotice("");
        if (onlinePlayer == null)
        {
            var window = new OnlinePlayer();
            onlinePlayer = window;
            window.Failed += ShowNotice;
            window.QueueRequested += (title, url) =>
            {
                OpenApp("QueuePanel");
                Shelf.Enqueue(title, url);
            };
            window.PlaybackChanged += (title, artist, playing, position, duration, repeat) =>
            {
                if (window != onlinePlayer || closing) return;
                onlineTitle = title;
                onlineArtist = artist;
                onlinePlaying = playing;
                onlineRepeat = repeat;
                onlineDuration = double.IsFinite(duration) && duration is > 0 and < 31536000 ? duration : 0;
                onlinePosition = double.IsFinite(position) ? Math.Clamp(position, 0, onlineDuration) : 0;
                RenderPlayback();
            };
            window.TrackEnded += id => !closing && window == onlinePlayer && !onlineRepeat && Shelf.FinishTrack(id);
            window.TrackChanged += Shelf.ObservePlayback;
            window.Closed += (_, _) =>
            {
                onlinePlayer = null;
                ShowPlayer.Visibility = Visibility.Collapsed;
                onlineTitle = onlineArtist = "";
                onlinePosition = onlineDuration = 0;
                onlinePlaying = onlineRepeat = false;
                Shelf.DetachPlayback();
                if (timer.Target == Online)
                {
                    timer.Cancel();
                    UpdateTimer();
                }
                if (!closing) RenderPlayback();
            };
            ShowPlayer.Visibility = Visibility.Visible;
        }
        StopLocal();
        selectedId = Online;
        onlinePlayer.Open(link, activate);
        UpdateChoices();
        RenderPlayback();
        return true;
    }

    private async Task OnlineCommand(string command, double value = 0)
    {
        if (onlinePlayer is not { } window) return;
        try
        {
            var error = await window.CommandAsync(command, value);
            if (window == onlinePlayer && !closing) ShowNotice(error ?? "");
        }
        catch (Exception error) when (MediaError(error))
        {
            if (!closing) ShowNotice($"Online playback unavailable: {error.Message}");
        }
    }

    private void StopLocal()
    {
        if (selectedId != Local) return;
        player.Close();
        localPlaying = false;
        selectedId = null;
        if (timer.Target == Local)
        {
            timer.Cancel();
            UpdateTimer();
        }
    }

    private void FilesClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Multiselect = true,
            Filter = "Music and video|*.mp3;*.wav;*.m4a;*.aac;*.wma;*.mp4;*.m4v;*.wmv;*.avi;*.mov"
        };
        if (dialog.ShowDialog(this) != true) return;
        StartLocalQueue(dialog.FileNames);
    }

    private void StartLocalQueue(string[] files)
    {
        StopLocal();
        onlinePlayer?.Close();
        selectedId = Local;
        queue = files;
        UpdateChoices();
        PlayLocal(0);
    }

    private void PlayLocal(int position)
    {
        ShowNotice("");
        index = position;
        try
        {
            player.Open(new Uri(queue[index]));
            player.Play();
            localPlaying = true;
        }
        catch (Exception error) when (MediaError(error))
        {
            localPlaying = false;
            ShowNotice($"Cannot play file: {error.Message}");
        }
        RenderPlayback();
    }

    private void StartClick(object sender, RoutedEventArgs e)
    {
        string? target = selectedId == Online && onlinePlayer != null ? Online : selectedId == Local ? Local : Selected?.Id;
        if (target is null)
        {
            ShowNotice("Play something first so the timer knows which player to pause.");
            return;
        }
        if (!int.TryParse((string?)((Button)sender).Tag ?? Minutes.Text, out int minutes) || minutes is < 1 or > 1440)
        {
            ShowNotice("Enter whole minutes from 1 to 1440.");
            return;
        }
        timer.Start(DateTimeOffset.UtcNow, minutes, target);
        ShowNotice("");
        UpdateTimer();
    }

    private void CancelClick(object sender, RoutedEventArgs e)
    {
        timer.Cancel();
        UpdateTimer();
    }

    private void UpdateTimer()
    {
        if (timer.Deadline is not { } deadline)
        {
            SleepOptions.Header = "Sleep timer for music";
            TimerInfo.Text = "Pauses the chosen session and ends the active routine. Keep Melody open.";
            CancelTimer.Visibility = Visibility.Collapsed;
            return;
        }
        var remaining = deadline - DateTimeOffset.UtcNow;
        var source = timer.Target == Online ? "Melody online" : timer.Target == Local ? "Local audio" :
            sessions.FirstOrDefault(s => s.Id == timer.Target)?.App ?? "Original session";
        SleepOptions.Header = $"Sleep timer for music  /  {FormatTime(remaining)}";
        TimerInfo.Text = $"{source} will pause at {deadline.ToLocalTime():t}. Keep Melody open.";
        CancelTimer.Visibility = Visibility.Visible;
    }

    private async Task ExpireTimer(string target)
    {
        EndRoutine();
        if (target == Online)
        {
            await OnlineCommand("pause");
            return;
        }
        if (target == Local && selectedId == Local)
        {
            player.Pause();
            localPlaying = false;
            RenderPlayback();
            return;
        }
        var source = sessions.FirstOrDefault(s => s.Id == target);
        try
        {
            if (source == null || !await source.PauseAsync())
                ShowNotice("Timer ended, but the original player could not be paused.");
        }
        catch (Exception error) when (MediaError(error))
        {
            ShowNotice($"Timer could not pause playback: {error.Message}");
        }
    }
}
