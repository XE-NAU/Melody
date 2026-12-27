using System.IO;
using System.Windows.Threading;
using Windows.Media;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage.Streams;
using Track = Melody.GuestCatalog.Track;

namespace Melody;

internal enum RepeatMode { Off, All, One }

// Plays the queue as audio only. Songs come from a downloaded file when there is one, otherwise from a stream.
internal sealed class Player : IDisposable
{
    private readonly MediaPlayer media = new() { AudioCategory = MediaPlayerAudioCategory.Media };
    private readonly Dispatcher ui = Dispatcher.CurrentDispatcher;
    private readonly List<Track> queue = [];
    private readonly List<string> history = [];
    private readonly Random random = new();
    private CancellationTokenSource? loading;
    private int failures;
    private string? nextId;
    private bool disposed;

    public Player()
    {
        media.MediaEnded += (_, _) => ui.BeginInvoke(() => Advance(true));
        media.MediaFailed += (_, _) => ui.BeginInvoke(StreamFailed);
        media.MediaOpened += (_, _) => ui.BeginInvoke(() => failures = 0);
        media.PlaybackSession.PlaybackStateChanged += (session, _) =>
        {
            var state = session.PlaybackState;
            ui.BeginInvoke(() =>
            {
                if (disposed || Loading || state is MediaPlaybackState.None or MediaPlaybackState.Opening) return;
                bool playing = state != MediaPlaybackState.Paused;
                if (playing == Playing) return;
                Playing = playing;
                Changed?.Invoke();
            });
        };
        var commands = media.CommandManager;
        commands.NextBehavior.EnablingRule = MediaCommandEnablingRule.Always;
        commands.PreviousBehavior.EnablingRule = MediaCommandEnablingRule.Always;
        commands.NextReceived += (_, e) => { e.Handled = true; ui.BeginInvoke(Next); };
        commands.PreviousReceived += (_, e) => { e.Handled = true; ui.BeginInvoke(Previous); };
    }

    public IReadOnlyList<Track> Queue => queue;
    public int Index { get; private set; } = -1;
    public Track? Current => Index >= 0 && Index < queue.Count ? queue[Index] : null;
    public string Source { get; private set; } = "";
    public string Status { get; private set; } = "";
    public string? PlayingFile { get; private set; }
    public bool Loading { get; private set; }
    public bool Playing { get; private set; }
    public RepeatMode Repeat { get; set; }
    public bool Shuffle { get; set; }
    public double Volume { get => media.Volume; set => media.Volume = Math.Clamp(value, 0, 1); }
    public TimeSpan Position => disposed ? TimeSpan.Zero : media.PlaybackSession.Position;
    public TimeSpan Duration => disposed ? TimeSpan.Zero : media.PlaybackSession.NaturalDuration;
    public Func<Track, string?> FindFile { get; set; } = _ => null;

    public event Action? Changed;
    public event Action<Track>? Started;
    public event Action<string>? Failed;

    // A song that only exists as a file on this PC uses its full path as the identifier.
    internal static bool IsFile(Track track) => track.Id.Length != 11 && Path.IsPathFullyQualified(track.Id);

    public void Play(IReadOnlyList<Track> tracks, int index, string source)
    {
        if (tracks.Count == 0) return;
        queue.Clear();
        queue.AddRange(tracks);
        history.Clear();
        nextId = null;
        failures = 0;
        Source = source;
        PlayAt(Math.Clamp(index, 0, queue.Count - 1));
    }

    public void PlayAt(int index) => Load(index);

    public void Extend(IEnumerable<Track> tracks)
    {
        var known = queue.Select(track => track.Id).ToHashSet();
        foreach (var track in tracks)
            if (known.Add(track.Id)) queue.Add(track);
        Changed?.Invoke();
    }

    public bool PlayNext(Track track)
    {
        if (Current?.Id == track.Id) return false;
        int existing = queue.FindIndex(item => item.Id == track.Id);
        if (existing >= 0) RemoveAt(existing);
        queue.Insert(Index + 1, track);
        nextId = track.Id;
        Changed?.Invoke();
        return true;
    }

    public void RemoveAt(int index)
    {
        if (index < 0 || index >= queue.Count || index == Index) return;
        if (queue[index].Id == nextId) nextId = null;
        queue.RemoveAt(index);
        if (index < Index) Index--;
        Changed?.Invoke();
    }

    public void Toggle()
    {
        if (Current == null || Loading) return;
        if (media.Source == null) PlayAt(Index);
        else if (Playing) media.Pause();
        else media.Play();
    }

    public void Pause()
    {
        if (Playing && !Loading) media.Pause();
    }

    public void Next() => Advance(false);

    public void Previous()
    {
        if (Current == null) return;
        if (Position > TimeSpan.FromSeconds(3) && !Loading)
        {
            Seek(TimeSpan.Zero);
            return;
        }
        int index = Index - 1;
        if (Shuffle && history.Count > 1)
        {
            history.RemoveAt(history.Count - 1);
            index = queue.FindIndex(track => track.Id == history[^1]);
            history.RemoveAt(history.Count - 1);
        }
        if (index >= 0) PlayAt(index);
        else Seek(TimeSpan.Zero);
    }

    public void Seek(TimeSpan position)
    {
        if (Loading || media.Source == null) return;
        var end = Duration;
        if (end > TimeSpan.Zero && position > end) position = end;
        media.PlaybackSession.Position = position < TimeSpan.Zero ? TimeSpan.Zero : position;
    }

    private void Advance(bool ended)
    {
        if (disposed || Current == null) return;
        if (ended && Repeat == RepeatMode.One)
        {
            media.PlaybackSession.Position = TimeSpan.Zero;
            media.Play();
            return;
        }
        int next = NextIndex();
        if (next >= 0) PlayAt(next);
        else if (ended)
        {
            Playing = false;
            Changed?.Invoke();
        }
    }

    // Chooses the song after this one without changing anything. A song queued with "play next" comes first.
    internal int NextIndex()
    {
        int chosen = nextId == null ? -1 : queue.FindIndex(track => track.Id == nextId);
        if (chosen >= 0 && chosen != Index) return chosen;
        if (!Shuffle)
            return Index + 1 < queue.Count ? Index + 1 : Repeat == RepeatMode.All && queue.Count > 0 ? 0 : -1;
        var waiting = Enumerable.Range(0, queue.Count).Where(i => !history.Contains(queue[i].Id)).ToList();
        if (waiting.Count == 0)
        {
            // Every song has had its turn. A new round does not start with the same song when there is a choice.
            if (Repeat != RepeatMode.All) return -1;
            waiting = Enumerable.Range(0, queue.Count).Where(i => i != Index || queue.Count == 1).ToList();
        }
        return waiting[random.Next(waiting.Count)];
    }

    private async void Load(int index)
    {
        if (disposed || index < 0 || index >= queue.Count) return;
        loading?.Cancel();
        loading = new CancellationTokenSource();
        var token = loading.Token;
        Index = index;
        var track = queue[index];
        // Playing a song again once every song has been played starts a new shuffle round.
        bool again = history.Remove(track.Id);
        if (again && queue.All(item => item.Id == track.Id || history.Contains(item.Id))) history.Clear();
        history.Add(track.Id);
        if (nextId == track.Id) nextId = null;
        media.Pause();
        media.Source = null;
        PlayingFile = null;
        Loading = Playing = true;
        Status = "";
        Changed?.Invoke();
        try
        {
            string? file = IsFile(track) ? track.Id : FindFile(track);
            if (file == null || !File.Exists(file))
            {
                if (IsFile(track)) throw new AudioException("That file is no longer in the download folder.");
                var status = new Progress<string>(text => Report(token, text));
                var fetched = new Progress<double>(value => Report(token, value < 1 ? $"Loading… {value:P0}" : ""));
                await AudioEngine.EnsureAsync(status, token);
                // The whole song is fetched first. It is a few megabytes, and a complete file always seeks and never stalls.
                file = await AudioEngine.DownloadAsync(track, AudioEngine.CacheFolder, fetched, token, forPlayback: true);
            }
            if (token.IsCancellationRequested || disposed) return;
            PlayingFile = file;

            var item = new MediaPlaybackItem(MediaSource.CreateFromUri(new Uri(file)));
            var details = item.GetDisplayProperties();
            details.Type = MediaPlaybackType.Music;
            details.MusicProperties.Title = track.Title;
            details.MusicProperties.Artist = track.Artist;
            if (track.Thumbnail != null) details.Thumbnail = RandomAccessStreamReference.CreateFromUri(track.Thumbnail);
            item.ApplyDisplayProperties(details);
            media.Source = item;
            media.Play();
            Loading = false;
            Status = "";
            Changed?.Invoke();
            Started?.Invoke(track);
            Prepare(NextIndex());
        }
        catch (OperationCanceledException)
        {
        }
        catch (AudioException error)
        {
            if (!token.IsCancellationRequested) Fail(error.Message);
        }
    }

    private void Report(CancellationToken token, string text)
    {
        if (token.IsCancellationRequested || !Loading || Status == text) return;
        Status = text;
        Changed?.Invoke();
    }

    // Fetches the next song early so it starts without a wait.
    private void Prepare(int index)
    {
        if (Shuffle || index < 0 || index >= queue.Count) return;
        var track = queue[index];
        if (IsFile(track) || FindFile(track) != null) return;
        AudioEngine.DownloadAsync(track, AudioEngine.CacheFolder, null, CancellationToken.None, forPlayback: true)
            .ContinueWith(task => _ = task.Exception, TaskContinuationOptions.OnlyOnFaulted);
    }

    private void StreamFailed()
    {
        if (disposed || Loading || Current == null) return;
        Fail("This song couldn’t be played.");
    }

    private void Fail(string message)
    {
        Loading = false;
        Status = "";
        failures++;
        Failed?.Invoke(message);
        int next = failures < 3 ? NextIndex() : -1;
        if (next >= 0)
        {
            PlayAt(next);
            return;
        }
        Playing = false;
        Changed?.Invoke();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        loading?.Cancel();
        media.Dispose();
    }
}
