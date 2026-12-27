using System.IO;
using Track = Melody.GuestCatalog.Track;

namespace Melody;

// The songs saved in the download folder, and the downloads that are still running.
internal static class Library
{
    private static readonly Dictionary<string, double> Running = [];
    private static readonly Dictionary<string, string> Files = [];
    private static readonly CancellationTokenSource Closing = new();
    private static Func<string> folder = () => AudioEngine.DefaultFolder;

    internal static string Folder => folder();
    internal static IReadOnlyList<LocalSong> Songs { get; private set; } = [];

    // Raised on the UI thread with the song that changed, or an empty string when the whole list changed.
    internal static event Action<string>? Changed;
    internal static event Action<string>? Failed;

    internal static void Use(Func<string> location)
    {
        folder = location;
        Refresh();
    }

    internal static void Refresh()
    {
        Songs = AudioEngine.ListDownloads(Folder);
        Files.Clear();
        foreach (var song in Songs)
            if (song.Id != null) Files[song.Id] = song.Path;
        Changed?.Invoke("");
    }

    internal static string? PathOf(string id) =>
        Files.TryGetValue(id, out var path) && File.Exists(path) ? path : null;

    // A song that is saved, or one that was fetched for playing and is still in the cache.
    internal static string? Playable(string id) => PathOf(id) ?? AudioEngine.FindDownloaded(AudioEngine.CacheFolder, id);

    internal static double? Progress(string id) => Running.TryGetValue(id, out var value) ? value : null;

    internal static Track ToTrack(LocalSong song) => new(song.Id ?? song.Path, song.Title, song.Artist, "",
        song.Id == null ? null : Pictures.Cover(song.Id));

    internal static async void Save(Track track, bool quiet = false)
    {
        string id = track.Id;
        if (id.Length != 11 || Running.ContainsKey(id) || PathOf(id) != null) return;
        Running[id] = 0;
        Changed?.Invoke(id);
        try
        {
            string folder = Folder;
            if (AudioEngine.FindDownloaded(AudioEngine.CacheFolder, id) is { } cached)
            {
                // Already fetched for playing, so keeping it is only a copy.
                await Task.Run(() =>
                {
                    Directory.CreateDirectory(folder);
                    File.Copy(cached, Path.Combine(folder, Path.GetFileName(cached)), true);
                });
            }
            else
            {
                await AudioEngine.EnsureAsync(null, Closing.Token);
                var progress = new Progress<double>(value =>
                {
                    if (!Running.ContainsKey(id)) return;
                    Running[id] = value;
                    Changed?.Invoke(id);
                });
                await AudioEngine.DownloadAsync(track, folder, progress, Closing.Token);
            }
            Running.Remove(id);
            Refresh();
        }
        catch (OperationCanceledException)
        {
            Running.Remove(id);
        }
        catch (Exception error) when (error is AudioException or IOException or UnauthorizedAccessException)
        {
            Running.Remove(id);
            if (!quiet) Failed?.Invoke(error is AudioException ? error.Message : $"Couldn’t save the song: {error.Message}");
            Changed?.Invoke(id);
        }
    }

    internal static void Stop() => Closing.Cancel();
}
