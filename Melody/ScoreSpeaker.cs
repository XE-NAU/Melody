using System.Windows.Threading;
using Windows.Foundation;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Media.SpeechSynthesis;

namespace Melody;

// Reads sentences aloud with the Windows voice, one at a time, alongside whatever music is playing.
// Create and use it on the UI thread; Windows reports the end of each sentence on another thread and that is brought back here.
internal sealed class ScoreSpeaker : IDisposable
{
    private const int MostWaiting = 3;
    private const double Loudness = .85;
    private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    private readonly Queue<string> waiting = new();
    private SpeechSynthesizer? voice;
    private MediaPlayer? player;
    private SpeechSynthesisStream? speech;
    private MediaSource? source;
    private TypedEventHandler<MediaPlayer, object>? ended;
    private TypedEventHandler<MediaPlayer, MediaPlayerFailedEventArgs>? failed;
    private int turn;

    internal bool Speaking { get; private set; }
    internal int Waiting => waiting.Count;
    internal int Finished { get; private set; }
    internal bool Silent { get; set; }
    internal event Action? Failed;

    // Adds a sentence to the queue. When more than a few are waiting the oldest are dropped, so speech never falls far behind.
    internal void Say(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        waiting.Enqueue(text);
        while (waiting.Count > MostWaiting) waiting.Dequeue();
        if (!Speaking) _ = SpeakNextAsync();
    }

    // Stops at once and forgets everything that was waiting.
    internal void Stop()
    {
        waiting.Clear();
        turn++;
        Speaking = false;
        player?.Pause();
        Release();
    }

    public void Dispose()
    {
        Stop();
        player?.Dispose();
        player = null;
        voice?.Dispose();
        voice = null;
    }

    private async Task SpeakNextAsync()
    {
        if (!waiting.TryDequeue(out string? text)) return;
        Speaking = true;
        // Each sentence gets a number; Stop moves the number on, so anything still arriving for an old sentence is ignored.
        int mine = ++turn;
        try
        {
            voice ??= CreateVoice();
            var stream = await voice.SynthesizeTextToStreamAsync(text);
            if (mine != turn)
            {
                stream.Dispose();
                return;
            }
            player ??= CreatePlayer();
            speech = stream;
            source = MediaSource.CreateFromStream(stream, stream.ContentType);
            ended = (_, _) => dispatcher.InvokeAsync(() => Finish(mine, true));
            failed = (_, _) => dispatcher.InvokeAsync(() => Finish(mine, false));
            player.MediaEnded += ended;
            player.MediaFailed += failed;
            player.IsMuted = Silent;
            player.Source = source;
            player.Play();
        }
        catch (Exception)
        {
            // Windows reports a missing voice or sound device through several unrelated exception types.
            Finish(mine, false);
        }
    }

    private void Finish(int mine, bool spoken)
    {
        if (mine != turn) return;
        Release();
        Speaking = false;
        if (spoken) Finished++;
        else
        {
            waiting.Clear();
            Failed?.Invoke();
        }
        if (waiting.Count > 0) _ = SpeakNextAsync();
    }

    private void Release()
    {
        if (player is not null)
        {
            if (ended is not null) player.MediaEnded -= ended;
            if (failed is not null) player.MediaFailed -= failed;
            player.Source = null;
        }
        ended = null;
        failed = null;
        source?.Dispose();
        source = null;
        speech?.Dispose();
        speech = null;
    }

    private static MediaPlayer CreatePlayer()
    {
        var created = new MediaPlayer { Volume = Loudness, AudioCategory = MediaPlayerAudioCategory.Media };
        // Stay out of the Windows media controls, so the keyboard's play and pause keys keep working on the music.
        created.CommandManager.IsEnabled = false;
        return created;
    }

    // Keeps the default Windows voice when it speaks English, otherwise uses an installed English voice if there is one.
    private static SpeechSynthesizer CreateVoice()
    {
        var created = new SpeechSynthesizer();
        // Without the long pause Windows adds after every sentence, a few queued sentences follow each other briskly.
        created.Options.AppendedSilence = SpeechAppendedSilence.Min;
        if (!created.Voice.Language.StartsWith("en", StringComparison.OrdinalIgnoreCase) &&
            SpeechSynthesizer.AllVoices.FirstOrDefault(v => v.Language.StartsWith("en", StringComparison.OrdinalIgnoreCase)) is { } english)
            created.Voice = english;
        return created;
    }
}
