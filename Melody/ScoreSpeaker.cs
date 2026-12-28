using System.IO;
using System.Windows.Threading;
using Windows.Foundation;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Media.SpeechSynthesis;
using Windows.Storage.Streams;

namespace Melody;

// Reads sentences aloud, one at a time, alongside whatever music is playing. With an ElevenLabs key saved and its
// voice switched on, each sentence is spoken by that voice; whenever it cannot answer in time, the Windows voice
// says that same sentence instead, so commentary never goes silent.
// Create and use it on the UI thread; Windows reports the end of each sentence on another thread and that is brought back here.
internal sealed class ScoreSpeaker : IDisposable
{
    private const int MostWaiting = 3;
    private const double Loudness = .85;
    private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    private readonly Queue<(string Text, bool Insist)> waiting = new();
    private SpeechSynthesizer? voice;
    private MediaPlayer? player;
    private IDisposable? sound;
    private MediaSource? source;
    private TypedEventHandler<MediaPlayer, object>? ended;
    private TypedEventHandler<MediaPlayer, MediaPlayerFailedEventArgs>? failed;
    private CancellationTokenSource? asking;
    private int turn;

    // Says whether the ElevenLabs voice is wanted and which one. Without it only the Windows voice speaks.
    internal ScorePreferences? Preferences { get; set; }
    internal bool Speaking { get; private set; }
    internal int Waiting => waiting.Count;
    internal int Finished { get; private set; }
    internal int FinishedCloud { get; private set; }    // how many of those the ElevenLabs voice spoke
    internal bool Silent { get; set; }
    internal event Action? Failed;
    // Raised when a sentence starts to play; true when it is the ElevenLabs voice.
    internal event Action<bool>? Started;

    // Adds a sentence to the queue. When more than a few are waiting the oldest are dropped, so speech never falls far behind.
    // Insist asks ElevenLabs even while it is being left alone after a refusal; the Test button uses it.
    internal void Say(string text, bool insist = false)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        waiting.Enqueue((text, insist));
        while (waiting.Count > MostWaiting) waiting.Dequeue();
        if (!Speaking) _ = SpeakNextAsync();
    }

    // Stops at once and forgets everything that was waiting.
    internal void Stop()
    {
        waiting.Clear();
        turn++;
        Speaking = false;
        asking?.Cancel();
        asking = null;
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
        if (!waiting.TryDequeue(out var next)) return;
        Speaking = true;
        // Each sentence gets a number; Stop moves the number on, so anything still arriving for an old sentence is ignored.
        int mine = ++turn;
        byte[]? audio = null;
        if (Preferences is { CloudVoice: true } chosen && VoiceKey.Has)
        {
            var request = asking = new CancellationTokenSource();
            audio = (await CloudVoice.SayAsync(next.Text, chosen.VoiceId, next.Insist, request.Token)).Audio;
            if (asking == request) asking = null;
            request.Dispose();
            if (mine != turn) return;
        }
        await PlayAsync(mine, next.Text, audio);
    }

    // Plays the audio from ElevenLabs, or has the Windows voice say the sentence when there is none.
    private async Task PlayAsync(int mine, string text, byte[]? audio)
    {
        bool cloud = audio is not null;
        try
        {
            IRandomAccessStream stream;
            string kind = "audio/mpeg";
            if (audio is not null) stream = new MemoryStream(audio).AsRandomAccessStream();
            else
            {
                voice ??= CreateVoice();
                var spoken = await voice.SynthesizeTextToStreamAsync(text);
                if (mine != turn)
                {
                    spoken.Dispose();
                    return;
                }
                stream = spoken;
                kind = spoken.ContentType;
            }
            sound = stream;
            player ??= CreatePlayer();
            source = MediaSource.CreateFromStream(stream, kind);
            ended = (_, _) => dispatcher.InvokeAsync(() => Finish(mine, true, cloud));
            failed = (_, _) => dispatcher.InvokeAsync(() => Finish(mine, false, cloud, text));
            player.MediaEnded += ended;
            player.MediaFailed += failed;
            player.IsMuted = Silent;
            player.Source = source;
            player.Play();
            Started?.Invoke(cloud);
        }
        catch (Exception)
        {
            // Windows reports a missing voice or sound device through several unrelated exception types.
            Finish(mine, false, cloud, text);
        }
    }

    private void Finish(int mine, bool spoken, bool cloud, string text = "")
    {
        if (mine != turn) return;
        Release();
        if (!spoken && cloud)
        {
            // Audio from ElevenLabs that will not play is thrown away, and the Windows voice says the sentence.
            CloudVoice.Forget(text, Preferences?.VoiceId);
            _ = PlayAsync(mine, text, null);
            return;
        }
        Speaking = false;
        if (spoken)
        {
            Finished++;
            if (cloud) FinishedCloud++;
        }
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
        sound?.Dispose();
        sound = null;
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
