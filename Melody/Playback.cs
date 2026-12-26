using System.ComponentModel;
using System.Diagnostics;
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
    private readonly BrowserMedia browser = new();
    private readonly MediaPlayer player = new();
    private readonly SleepTimer timer = new();
    private IReadOnlyList<MediaSource> sessions = [];
    private string? selectedId;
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
            if (Selected is null || Selected.App == "Metrolist")
            {
                if (LaunchMetrolist(null, preserveSelection: true))
                    ShowNotice("In Metrolist, press R outside text fields to cycle repeat off, queue and track.");
            }
            else ShowNotice("This player does not expose repeat to Windows. Use repeat in the player.");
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
        var end = local && player.NaturalDuration.HasTimeSpan ? player.NaturalDuration.TimeSpan :
            source?.Timeline.EndTime ?? TimeSpan.Zero;
        Timeline.Visibility = end > TimeSpan.Zero ? Visibility.Visible : Visibility.Collapsed;
        if (end <= TimeSpan.Zero) return;
        var position = local ? player.Position : source!.Timeline.Position;
        if (!local && source!.Playing && source.Timeline.LastUpdatedTime != default)
        {
            var offset = DateTimeOffset.UtcNow - source.Timeline.LastUpdatedTime;
            if (offset > TimeSpan.Zero && offset < end) position += offset;
        }
        Seek.IsEnabled = local || source?.CanSeek == true;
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
            if (selectedId == Local) player.Position = position;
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
        if (pollNext && !closing && (selectedId != Local || LibraryPanel.IsVisible || timer.Target is not (null or Local)))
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
        var choices = new List<Choice> { new(null, "Automatic / active player") };
        choices.AddRange(sessions.Select(s => new Choice(s.Id, $"{s.App} - {s.Title}")));
        if (selectedId == Local) choices.Add(new(Local, "Local files"));
        else if (selectedId != null && Selected is null) choices.Add(new(selectedId, "Session ended / choose another"));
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
        selectedId = choice.Id;
        ShowNotice("");
        RenderPlayback();
    }

    private void RenderPlayback()
    {
        var session = Selected;
        bool local = selectedId == Local;
        bool playing = local ? localPlaying : session?.Playing == true;
        SourceLabel.Text = local ? "Local files" : session?.App ?? "Desktop player";
        Track.Text = local ? Path.GetFileNameWithoutExtension(queue[index])
            : session is null ? "Ready to listen" : string.IsNullOrWhiteSpace(session.Title) ? session.App : session.Title;
        Artist.Text = local ? $"File {index + 1} of {queue.Length}"
            : session is null ? "Open Metrolist or choose a local file"
            : string.IsNullOrWhiteSpace(session.Artist) ? session.App : session.Artist;
        Play.Content = playing ? "\uE769" : "\uE768";
        Play.ToolTip = playing ? "Pause" : !local && session == null ? "Open Metrolist" : "Play";
        var repeat = local ? localRepeat : session?.Repeat;
        Loop.Content = widget.Loop.Content = repeat == RepeatMode.Track ? "\uE8ED" : "\uE8EE";
        Loop.ToolTip = widget.Loop.ToolTip = repeat switch
        {
            RepeatMode.None => "Repeat off",
            RepeatMode.List => "Repeat queue",
            RepeatMode.Track => "Repeat one",
            _ when session == null || session.App == "Metrolist" => "Open Metrolist and press R to change repeat",
            _ => "Change repeat in the player"
        };
        var loopColor = repeat is RepeatMode.Track or RepeatMode.List ? "Accent" : "Muted";
        Loop.SetResourceReference(ForegroundProperty, loopColor);
        widget.Loop.SetResourceReference(ForegroundProperty, loopColor);
        Previous.IsEnabled = Next.IsEnabled = !commanding && (local || session != null);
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
            LaunchMetrolist(null);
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

    private void LibraryClick(object sender, RoutedEventArgs e) => OpenLink(LibraryUrl);
    private void RecommendationsClick(object sender, RoutedEventArgs e) => OpenLink("https://music.youtube.com/");
    private void SearchClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(Query.Text))
        {
            ShowNotice("Enter an artist, song or album to search on YouTube Music.");
            return;
        }
        OpenLink("https://music.youtube.com/search?q=" + Uri.EscapeDataString(Query.Text.Trim()));
    }

    private void SearchKey(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter) SearchClick(sender, e);
    }
    private void LinkClick(object sender, RoutedEventArgs e) => LaunchMetrolist(Link.Text.Trim());
    private void OpenPlayerClick(object sender, RoutedEventArgs e) => LaunchMetrolist(null);

    private bool LaunchMetrolist(string? link, bool preserveSelection = false)
    {
        if (link != null && !YouTube.ValidLink(link))
        {
            ShowNotice("Paste a full https:// YouTube or YouTube Music track or playlist link.");
            return false;
        }
        // Single-file publish extracts the runtime elsewhere. Use the installed exe location.
        string folder = Path.Combine(Path.GetDirectoryName(Environment.ProcessPath!)!, "Metrolist");
        var start = new ProcessStartInfo(Path.Combine(folder, "Metrolist.exe")) { WorkingDirectory = folder };
        if (!File.Exists(start.FileName))
        {
            ShowNotice("Metrolist not found. Keep the Metrolist folder beside Melody.exe in dist.");
            return false;
        }
        if (link != null) start.ArgumentList.Add(new Uri(link).AbsoluteUri);
        try
        {
            using var process = Process.Start(start);
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or IOException)
        {
            ShowNotice($"Could not launch Metrolist: {error.Message}");
            return false;
        }
        if (!preserveSelection)
        {
            StopLocal();
            selectedId = null;
            UpdateChoices();
            RenderPlayback();
        }
        ShowNotice("");
        return true;
    }

    private bool OpenLink(string url)
    {
        if (!YouTube.ValidLink(url))
        {
            ShowNotice("Paste a full https:// YouTube or YouTube Music link.");
            return false;
        }
        try
        {
            Process.Start(new ProcessStartInfo(new Uri(url).AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            ShowNotice($"Could not open your browser: {error.Message}");
            return false;
        }
        StopLocal();
        selectedId = null;
        UpdateChoices();
        RenderPlayback();
        ShowNotice("");
        return true;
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
        StopLocal();
        selectedId = Local;
        queue = dialog.FileNames;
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
        string? target = selectedId == Local ? Local : Selected?.Id;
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
        var source = timer.Target == Local ? "Local audio" :
            sessions.FirstOrDefault(s => s.Id == timer.Target)?.App ?? "Original session";
        SleepOptions.Header = $"Sleep timer for music  /  {FormatTime(remaining)}";
        TimerInfo.Text = $"{source} will pause at {deadline.ToLocalTime():t}. Keep Melody open.";
        CancelTimer.Visibility = Visibility.Visible;
    }

    private async Task ExpireTimer(string target)
    {
        EndRoutine();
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
