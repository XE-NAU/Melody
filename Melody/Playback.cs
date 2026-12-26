using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using Entry = Melody.TrackShelfState.Entry;
using RepeatMode = Windows.Media.MediaPlaybackAutoRepeatMode;

namespace Melody;

public partial class MainWindow
{
    private const string Local = "local";
    private const string Online = "online";
    private OnlinePlayer? onlinePlayer;
    private string onlineTitle = "";
    private string onlineArtist = "";
    private bool onlinePlaying;
    private RepeatMode onlineRepeat;
    private List<Entry> lineup = [];
    private int currentTrack;
    private bool playingShelf;
    private int queuedCount;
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
            else
            {
                onlineRepeat = NextMode(onlineRepeat);
                RenderPlayback();
                ShowNotice((string)Loop.ToolTip);
            }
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
        if (choice.Id != Online) StopOnline();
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
        SourceLabel.Text = online ? (onlinePlayer == null ? "Melody" : "Melody  /  YouTube") : local ? "Local files" : session?.App ?? "Browser";
        Track.Text = online ? (onlineTitle.Length > 0 ? onlineTitle : "Ready to listen") :
            local ? Path.GetFileNameWithoutExtension(queue[index]) :
            session is null ? "No active session" : string.IsNullOrWhiteSpace(session.Title) ? session.App : session.Title;
        Artist.Text = online ? (onlineTitle.Length > 0 ? onlineArtist : "Search for a song or open your library") :
            local ? $"File {index + 1} of {queue.Length}" :
            session is null ? "Choose a playback source" : string.IsNullOrWhiteSpace(session.Artist) ? session.App : session.Artist;
        Play.Content = playing ? "\uE769" : "\uE768";
        Play.ToolTip = playing ? "Pause" : online && onlinePlayer == null ? "Search for music" : "Play";
        var repeat = online ? onlineRepeat : local ? localRepeat : session?.Repeat;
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
            if (onlinePlayer == null) OpenApp("MusicPanel");
            else if (sender == Play)
            {
                if (!IsVisible || WindowState == WindowState.Minimized) OpenApp();
                await OnlineCommand("toggle");
            }
            else
            {
                if (!IsVisible || WindowState == WindowState.Minimized) OpenApp();
                int target = currentTrack + (sender == Next ? 1 : -1);
                if (onlineRepeat == RepeatMode.List) target = (target + lineup.Count) % lineup.Count;
                if (target >= 0 && target < lineup.Count) PlayAt(target);
                else await OnlineCommand(sender == Next ? "next" : "previous");
            }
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

    private void LinkClick(object sender, RoutedEventArgs e)
    {
        if (!TrackShelfState.TryNormalize(Link.Text.Trim(), out var link))
        {
            ShowNotice("Paste a full YouTube or YouTube Music track or playlist link.");
            return;
        }
        OpenOnline(link);
    }

    private bool OpenOnline(string link)
    {
        if (TrackShelfState.Create(null, link) is not { } track)
        {
            ShowNotice("Paste a full https:// YouTube or YouTube Music track or playlist link.");
            return false;
        }
        PlaySelection([track], 0);
        return true;
    }

    private void PlaySelection(IReadOnlyList<Entry> tracks, int position, bool fromShelf = false)
    {
        if (position < 0 || position >= tracks.Count)
        {
            ShowNotice("Choose a song first.");
            return;
        }
        playingShelf = fromShelf;
        lineup = tracks.ToList();
        queuedCount = 0;
        StopLocal();
        selectedId = Online;
        if (!IsVisible || WindowState == WindowState.Minimized) OpenApp();
        if (onlinePlayer == null)
        {
            var embed = new OnlinePlayer();
            onlinePlayer = embed;
            embed.Failed += message =>
            {
                if (embed != onlinePlayer || closing) return;
                onlinePlaying = false;
                RenderPlayback();
                ShowNotice(message);
            };
            embed.Updated += update =>
            {
                if (embed != onlinePlayer || closing) return;
                if (update.Playing && (!IsVisible || WindowState == WindowState.Minimized))
                {
                    _ = OnlineCommand("pause");
                    return;
                }
                if (!string.IsNullOrWhiteSpace(update.Title)) onlineTitle = update.Title;
                if (!string.IsNullOrWhiteSpace(update.Artist)) onlineArtist = update.Artist;
                onlinePlaying = update.Playing;
                onlineDuration = update.Duration is > 0 and < 31536000 ? update.Duration : 0;
                onlinePosition = Math.Clamp(update.Position, 0, onlineDuration);
                RenderPlayback();
                if (update.Ended && !lineup[currentTrack].Link.Contains("/playlist?", StringComparison.Ordinal) &&
                    IsVisible && WindowState != WindowState.Minimized &&
                    FollowingTrack(currentTrack, lineup.Count, onlineRepeat) is int following)
                {
                    if (following == currentTrack) _ = OnlineCommand("restart");
                    else PlayAt(following);
                }
            };
            VideoHost.Children.Add(embed);
            PlayerRail.Visibility = Visibility.Visible;
        }
        UpdateChoices();
        PlayAt(position);
    }

    private void PlayAt(int position)
    {
        queuedCount = Math.Max(0, queuedCount - Math.Max(0, position - currentTrack));
        currentTrack = position;
        var item = lineup[position];
        Shelf.Highlight(playingShelf ? item.Link : null);
        var parts = item.Title.Split(" — ", 2);
        onlineTitle = parts[0];
        onlineArtist = parts.Length == 2 ? parts[1] : "YouTube";
        onlinePlaying = false;
        onlinePosition = onlineDuration = 0;
        ShowNotice("");
        ShowUpcoming();
        RenderPlayback();
        onlinePlayer!.Open(item.Link);
    }

    private void Enqueue(Entry item)
    {
        ShowNotice("");
        if (!Shelf.Enqueue(item.Title, item.Link)) return;
        if (onlinePlayer != null && !playingShelf)
        {
            int next = currentTrack + 1 + queuedCount;
            int existing = lineup.FindIndex(next, track => track.Link == item.Link);
            if (existing >= 0) lineup.RemoveAt(existing);
            lineup.Insert(next, item);
            queuedCount++;
            ShowUpcoming();
        }
        ShowNotice("Added to queue.");
    }

    private void RefreshQueue()
    {
        if (!playingShelf || onlinePlayer == null) return;
        var activeLink = lineup[currentTrack].Link;
        var updated = settings.Shelf.Queue;
        int index = updated.FindIndex(item => item.Link == activeLink);
        if (index < 0)
        {
            playingShelf = false;
            lineup = [lineup[currentTrack]];
            currentTrack = 0;
        }
        else
        {
            currentTrack = index;
            lineup = updated.ToList();
        }
        ShowUpcoming();
    }

    private void ShowUpcoming()
    {
        UpcomingTracks.Children.Clear();
        for (int i = currentTrack + 1; i < lineup.Count; i++)
        {
            int index = i;
            var label = lineup[i].Title;
            var button = new Button
            {
                Content = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis },
                ToolTip = label, Margin = new Thickness(0, 0, 0, 5)
            };
            button.Click += (_, _) => PlayAt(index);
            UpcomingTracks.Children.Add(button);
        }
        if (UpcomingTracks.Children.Count == 0)
            UpcomingTracks.Children.Add(new TextBlock { Text = "End of list", Style = (Style)FindResource("Detail") });
    }

    private void AddToPlaylist(Entry item)
    {
        SelectPanel("PlaylistsPanel");
        Lists.AddSong(item);
    }

    private void SavePlayingClick(object sender, RoutedEventArgs e) =>
        AddToPlaylist(lineup[currentTrack] with { Title = onlineTitle });

    private void PlayingRoutineClick(object sender, RoutedEventArgs e)
    {
        var link = lineup[currentTrack].Link;
        if (RoutineLink.Text.Length > 0 && RoutineLink.Text != link &&
            MessageBox.Show(this, "Replace the link in your unsaved routine?", "Melody",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        RoutineLink.Text = link;
        if (RoutineName.Text.Length == 0) RoutineName.Text = onlineTitle[..Math.Min(onlineTitle.Length, RoutineName.MaxLength)];
        SelectPanel("RoutinePanel");
    }

    private void LayoutPlayer(object sender, SizeChangedEventArgs e)
    {
        if (PlayerRail == null) return;
        bool wide = ActualWidth >= 1160 && ActualHeight >= 730;
        DockPanel.SetDock(PlayerRail, wide ? Dock.Right : Dock.Top);
        DockPanel.SetDock(VideoHost, wide ? Dock.Top : Dock.Left);
        PlayerRail.Width = wide ? 344 : double.NaN;
        PlayerRail.Margin = wide ? new Thickness(12, 0, 0, 0) : new Thickness(0, 0, 8, 12);
        PlayerDetails.Margin = wide ? new Thickness(4, 14, 4, 0) : new Thickness(14, 0, 0, 0);
        Upcoming.Visibility = wide ? Visibility.Visible : Visibility.Collapsed;
    }

    private void StopOnlineClick(object sender, RoutedEventArgs e) => StopOnline();

    private void StopOnline()
    {
        if (onlinePlayer == null) return;
        onlinePlayer.Close();
        onlinePlayer = null;
        VideoHost.Children.Clear();
        PlayerRail.Visibility = Visibility.Collapsed;
        lineup.Clear();
        UpcomingTracks.Children.Clear();
        onlinePlaying = playingShelf = false;
        onlineRepeat = RepeatMode.None;
        onlineArtist = onlineTitle = "";
        onlineDuration = onlinePosition = 0;
        Shelf.Highlight(null);
        if (timer.Target == Online)
        {
            timer.Cancel();
            UpdateTimer();
        }
        RenderPlayback();
    }

    private async Task OnlineCommand(string command, double value = 0)
    {
        if (onlinePlayer is not { } window) return;
        try
        {
            var error = await window.CommandAsync(command, value);
            if (window == onlinePlayer && !closing) ShowNotice(error ?? "");
        }
        catch (Exception error) when (MediaError(error) || error is TimeoutException or System.Text.Json.JsonException)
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
        StopOnline();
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
