using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;

namespace Melody;

// An audio problem with a short message that can be shown to the user as it is.
internal sealed class AudioException(string message, Exception? inner = null) : Exception(message, inner);

internal sealed record LocalSong(string Path, string Title, string Artist, string? Id, DateTime Saved);

// Finds stream addresses and downloads songs by running yt-dlp. Nothing here touches the UI.
internal static class AudioEngine
{
    private const string ToolUrl = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe";
    private const string Format = "bestaudio[ext=m4a]/bestaudio";
    private const string ProgressMark = "MELODY";
    private const string Refused = "YouTube refused this song. Try again in a moment.";
    private const string TooSlow = "That took too long. Try again.";
    private const int Attempts = 4;
    private const long SmallestTool = 5L * 1024 * 1024, LargestTool = 200L * 1024 * 1024;
    private static readonly TimeSpan CacheTime = TimeSpan.FromHours(4);
    private static readonly TimeSpan ResolveTimeout = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(30);
    private static readonly string[] AudioExtensions = [".m4a", ".mp3", ".webm", ".opus", ".ogg", ".wav", ".flac", ".aac"];
    // --no-js-runtimes keeps yt-dlp on the same route on every PC. With Deno or Node around it switches to
    // another kind of address, which has not been checked against the player and the whole-song test below.
    private static readonly string[] CommonFlags =
        ["--ignore-config", "--no-playlist", "--no-warnings", "--no-update", "--no-js-runtimes", "--socket-timeout", "15"];
    // "{Artist} - {Title} [{Id}]"; the artist part is optional.
    private static readonly Regex SongName = new(@"^(?:(?<artist>.+?) - )?(?<title>.+?) \[(?<id>[A-Za-z0-9_-]{11})\]$",
        RegexOptions.CultureInvariant);

    private static readonly string ToolFolder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Melody", "tools");
    private static readonly string WorkRoot = Path.Combine(ToolFolder, "temp");
    private static readonly string UpdateStamp = Path.Combine(ToolFolder, "updated.txt");

    internal static string ToolPath { get; } = Path.Combine(ToolFolder, "yt-dlp.exe");
    internal static string DefaultFolder { get; } = Path.Combine(MusicFolder(), "Melody");
    internal static string CacheFolder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Melody", "cache");

    private static readonly HttpClient Web = new() { Timeout = Timeout.InfiniteTimeSpan };
    // Songs fetched for playing and songs being saved have separate limits, so a batch of downloads never holds up the next song.
    private static readonly SemaphoreSlim ResolveSlots = new(3), DownloadSlots = new(2);
    private static readonly object Gate = new();
    private static readonly Dictionary<string, Lookup> Lookups = [];
    private static readonly Dictionary<string, Task<string>> Saving = [];
    private static event Action<string>? StatusChanged;
    private static Task? setup;
    private static volatile bool toolReady;
    private static DateTime nextUpdateCheck;

    private sealed record Run(int ExitCode, string Output, string Errors);

    // One lookup per song, shared by everyone asking for it and kept as the cache entry afterwards.
    private sealed class Lookup
    {
        public Task<Uri> Work = null!;
        public readonly CancellationTokenSource Stop = new();
        public readonly DateTime Started = DateTime.UtcNow;
        public int Waiting;
        public bool Usable => !Work.IsCompleted || (Work.IsCompletedSuccessfully && DateTime.UtcNow - Started < CacheTime);
    }

    // ---- The yt-dlp tool ----

    // The token only stops this caller waiting; a download that others may be waiting for carries on.
    internal static async Task EnsureAsync(IProgress<string>? status, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!toolReady || !File.Exists(ToolPath))
        {
            Task shared;
            lock (Gate) shared = setup ??= Task.Run(SetUpAsync);
            Action<string>? listener = status == null ? null : status.Report;
            StatusChanged += listener;
            try
            {
                await shared.WaitAsync(token).ConfigureAwait(false);
            }
            finally
            {
                StatusChanged -= listener;
            }
        }
        UpdateWhenDue();
    }

    private static async Task SetUpAsync()
    {
        try
        {
            if (!LooksLikeTool(ToolPath)) await DownloadToolAsync().ConfigureAwait(false);
            ClearOldWorkFolders();
            toolReady = true;
        }
        finally
        {
            // Forget the finished task so a failure, or a tool deleted later, starts a fresh attempt.
            lock (Gate) setup = null;
        }
    }

    private static async Task DownloadToolAsync()
    {
        string partial = ToolPath + ".tmp";
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(15));
        try
        {
            Directory.CreateDirectory(ToolFolder);
            StatusChanged?.Invoke("Getting audio engine…");
            using (var response = await Web.GetAsync(ToolUrl, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                long total = response.Content.Headers.ContentLength ?? 0, done = 0;
                int shown = -1;
                await using var source = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
                await using var file = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
                var buffer = new byte[81920];
                int read;
                while ((read = await source.ReadAsync(buffer, limit.Token).ConfigureAwait(false)) > 0)
                {
                    await file.WriteAsync(buffer.AsMemory(0, read), limit.Token).ConfigureAwait(false);
                    done += read;
                    if (done > LargestTool) throw new IOException("The download is larger than yt-dlp can be.");
                    int percent = total > 0 ? (int)(done * 100 / total) : -1;
                    if (percent == shown || percent < 0) continue;
                    shown = percent;
                    StatusChanged?.Invoke($"Getting audio engine… {percent}%");
                }
            }
            if (!LooksLikeTool(partial)) throw new IOException("The download is not a Windows program.");
            File.Move(partial, ToolPath, true);
            File.WriteAllText(UpdateStamp, DateTime.UtcNow.ToString("u"));
        }
        catch (Exception error) when (error is HttpRequestException or IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            TryDelete(partial);
            throw new AudioException("Couldn't download the audio engine. Check your connection.", error);
        }
    }

    // A real Windows program starts with "MZ" and points to a "PE" header. A saved error page or a cut-off file fails this.
    private static bool LooksLikeTool(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            if (file.Length < SmallestTool || file.Length > LargestTool) return false;
            var head = new byte[64];
            file.ReadExactly(head);
            if (head[0] != 'M' || head[1] != 'Z') return false;
            int header = BitConverter.ToInt32(head, 60);
            if (header < 64 || header > file.Length - 4) return false;
            file.Position = header;
            file.ReadExactly(head, 0, 4);
            return head[0] == 'P' && head[1] == 'E' && head[2] == 0 && head[3] == 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // YouTube changes often, so yt-dlp updates itself about once a week. This never makes a caller wait.
    private static void UpdateWhenDue()
    {
        lock (Gate)
        {
            if (DateTime.UtcNow < nextUpdateCheck) return;
            nextUpdateCheck = DateTime.UtcNow.AddHours(6);
        }
        _ = Task.Run(async () =>
        {
            try
            {
                if (File.Exists(UpdateStamp) && DateTime.UtcNow - File.GetLastWriteTimeUtc(UpdateStamp) < TimeSpan.FromDays(7))
                    return;
                string work = NewWorkFolder();
                try
                {
                    var run = await RunAsync(null, work, ["--ignore-config", "-U"], TimeSpan.FromMinutes(5), null, CancellationToken.None)
                        .ConfigureAwait(false);
                    if (run.ExitCode == 0) File.WriteAllText(UpdateStamp, DateTime.UtcNow.ToString("u"));
                }
                finally
                {
                    await RemoveFolderAsync(work).ConfigureAwait(false);
                }
            }
            catch (Exception error) when (error is AudioException or IOException or UnauthorizedAccessException)
            {
                // Not updated this time; it is tried again in a few hours or when the app next starts.
            }
        });
    }

    // ---- Streaming ----

    internal static async Task<Uri> ResolveAsync(string videoId, CancellationToken token)
    {
        RequireId(videoId);
        token.ThrowIfCancellationRequested();
        Lookup? lookup;
        lock (Lookups)
        {
            if (!Lookups.TryGetValue(videoId, out lookup) || !lookup.Usable)
            {
                foreach (string old in Lookups.Where(pair => !pair.Value.Usable).Select(pair => pair.Key).ToArray())
                    Lookups.Remove(old);
                var created = lookup = new Lookup();
                created.Work = Task.Run(() => FindStreamAsync(videoId, created.Stop.Token));
                Lookups[videoId] = created;
            }
            lookup.Waiting++;
        }
        try
        {
            return await lookup.Work.WaitAsync(token).ConfigureAwait(false);
        }
        finally
        {
            // When the last caller gives up before the answer arrives (the user skipped on), stop yt-dlp too.
            lock (Lookups)
                if (--lookup.Waiting == 0 && !lookup.Work.IsCompleted)
                {
                    lookup.Stop.Cancel();
                    if (Lookups.GetValueOrDefault(videoId) == lookup) Lookups.Remove(videoId);
                }
        }
    }

    internal static void Forget(string videoId)
    {
        lock (Lookups)
            if (videoId != null && Lookups.TryGetValue(videoId, out var lookup) && lookup.Work.IsCompleted)
                Lookups.Remove(videoId);
    }

    private static async Task<Uri> FindStreamAsync(string videoId, CancellationToken token)
    {
        await EnsureAsync(null, token).ConfigureAwait(false);
        string work = NewWorkFolder();
        var watch = Stopwatch.StartNew();
        try
        {
            for (int attempt = 1; ; attempt++)
            {
                var run = await RunAsync(ResolveSlots, work, [.. CommonFlags, "-f", Format, "-g", WatchUrl(videoId)], ResolveTimeout - watch.Elapsed, null, token)
                    .ConfigureAwait(false);
                string? line = run.Output.Split('\n', StringSplitOptions.TrimEntries)
                    .FirstOrDefault(text => text.StartsWith("https://", StringComparison.Ordinal));
                if (run.ExitCode != 0 || !Uri.TryCreate(line, UriKind.Absolute, out var address))
                    throw Failure(run.Errors, "Couldn't play this song.");
                if (await ServesWholeSongAsync(address, token).ConfigureAwait(false)) return address;
                if (attempt == Attempts) throw new AudioException(Refused);
            }
        }
        finally
        {
            await RemoveFolderAsync(work).ConfigureAwait(false);
        }
    }

    // YouTube hands roughly one visitor in four an address that plays the first megabyte (about a minute) and
    // then answers 403. Each run of yt-dlp is a new visitor, so asking again usually gets a good address.
    // The check fetches the last two bytes of the song: only a good address serves them.
    private static async Task<bool> ServesWholeSongAsync(Uri address, CancellationToken token)
    {
        var length = Regex.Match(address.Query, @"[?&]clen=(\d+)");
        long end = length.Success && long.TryParse(length.Groups[1].Value, out long size) && size >= 2 ? size : 2 * 1024 * 1024 + 2;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            request.Headers.Range = new RangeHeaderValue(end - 2, end - 1);
            using var response = await Web.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
            return response.StatusCode != HttpStatusCode.Forbidden;
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
        {
            // The check itself could not be made. Do not hold the song back for that; the player will say if it fails.
            token.ThrowIfCancellationRequested();
            return true;
        }
    }

    // ---- Downloads ----

    internal static async Task<string> DownloadAsync(GuestCatalog.Track track, string folder, IProgress<double>? progress, CancellationToken token, bool forPlayback = false)
    {
        ArgumentNullException.ThrowIfNull(track);
        RequireId(track.Id);
        token.ThrowIfCancellationRequested();
        try
        {
            folder = Path.GetFullPath(folder);
            Directory.CreateDirectory(folder);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new AudioException("Couldn't use that download folder.", error);
        }

        string key = Path.Combine(folder, track.Id);
        while (true)
        {
            if (FindDownloaded(folder, track.Id) is { } saved)
            {
                progress?.Report(1);
                return saved;
            }

            // Two requests for the same song share one download. The first one owns its progress and cancellation.
            Task<string> work;
            bool mine = false;
            lock (Saving)
                if (!Saving.TryGetValue(key, out work!))
                {
                    work = Saving[key] = Task.Run(() => SaveAsync(track, folder, key, progress, forPlayback, token));
                    mine = true;
                }
            try
            {
                string path = await (mine ? work : work.WaitAsync(token)).ConfigureAwait(false);
                progress?.Report(1);
                return path;
            }
            catch (OperationCanceledException) when (!mine && !token.IsCancellationRequested)
            {
                // The request that started it was cancelled but this one was not, so go round and start again.
            }
        }
    }

    private static async Task<string> SaveAsync(GuestCatalog.Track track, string folder, string key, IProgress<double>? progress, bool forPlayback, CancellationToken token)
    {
        string? work = null;
        try
        {
            await EnsureAsync(null, token).ConfigureAwait(false);

            // yt-dlp writes into a private folder under a plain name; the finished file is then moved into place
            // under its real name. Whatever a failed or cancelled download leaves behind goes with that folder.
            work = NewWorkFolder();
            double best = 0;
            void Line(string line)
            {
                double? fraction = ReadProgress(line);
                if (fraction is not { } value || value <= best) return;
                progress?.Report(best = value);
            }
            string[] arguments =
            [
                .. CommonFlags, "--no-mtime", "--newline", "--retries", "3", "-f", Format,
                "--progress-template", $"download:{ProgressMark} %(progress.downloaded_bytes)s %(progress.total_bytes)s %(progress.total_bytes_estimate)s",
                "-o", Path.Combine(work, "audio.%(ext)s"), WatchUrl(track.Id)
            ];
            // A refused download (see ServesWholeSongAsync) is simply tried again; yt-dlp continues the same file.
            Run run;
            for (int attempt = 1; ; attempt++)
            {
                run = await RunAsync(forPlayback ? ResolveSlots : DownloadSlots, work, arguments, DownloadTimeout, Line, token).ConfigureAwait(false);
                if (run.ExitCode == 0 || attempt == Attempts || !run.Errors.Contains("HTTP Error 403", StringComparison.OrdinalIgnoreCase)) break;
            }

            string? file = run.ExitCode != 0 ? null : Directory.EnumerateFiles(work, "audio.*").FirstOrDefault(IsAudio);
            if (file == null) throw Failure(run.Errors, "Couldn't download this song.");
            MakePlayable(file);

            string final = Path.Combine(folder, FileName(track) + Path.GetExtension(file).ToLowerInvariant());
            try
            {
                // Two steps, so the real name only ever appears on a complete file even when the move
                // has to copy to another drive.
                File.Move(file, final + ".part", true);
                File.Move(final + ".part", final, true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                TryDelete(final + ".part");
                throw new AudioException("Couldn't save the song to that folder.", error);
            }
            return final;
        }
        finally
        {
            lock (Saving) Saving.Remove(key);
            if (work != null) await RemoveFolderAsync(work).ConfigureAwait(false);
        }
    }

    // Reads "MELODY <bytes so far> <total> <estimated total>"; yt-dlp prints NA for a number it does not know.
    private static double? ReadProgress(string line)
    {
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 4 || parts[0] != ProgressMark || !Number(parts[1], out double done)) return null;
        if (!Number(parts[2], out double total) && !Number(parts[3], out total)) return null;
        // 1.0 is only reported once the file is in place.
        return total > 0 ? Math.Clamp(done / total, 0, 0.99) : null;

        static bool Number(string text, out double value) =>
            double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    // Windows opens some of these files and then ends them at once. The cause is an edit list in the header,
    // which only trims a few milliseconds of lead-in, so its box is relabelled as unused space.
    internal static void MakePlayable(string path)
    {
        if (!Path.GetExtension(path).Equals(".m4a", StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
            HideEditList(file, 0, file.Length, 0);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The file stays as it was; most songs play without the change.
        }
    }

    private static void HideEditList(FileStream file, long start, long end, int depth)
    {
        var head = new byte[16];
        for (long at = start; at + 8 <= end;)
        {
            file.Position = at;
            if (file.ReadAtLeast(head.AsSpan(0, 8), 8, false) < 8) return;
            long size = BinaryPrimitives.ReadUInt32BigEndian(head);
            string kind = Encoding.ASCII.GetString(head, 4, 4);
            int header = 8;
            if (size == 1)
            {
                if (file.ReadAtLeast(head.AsSpan(8, 8), 8, false) < 8) return;
                size = (long)BinaryPrimitives.ReadUInt64BigEndian(head.AsSpan(8));
                header = 16;
            }
            else if (size == 0) size = end - at;
            if (size < header || at + size > end || kind is "moof" or "mdat") return;

            if (kind == "edts" && depth == 2)
            {
                file.Position = at + 4;
                file.Write("free"u8);
            }
            else if ((kind == "moov" && depth == 0) || (kind == "trak" && depth == 1))
                HideEditList(file, at + header, at + size, depth + 1);
            at += size;
        }
    }

    // Songs that are played but not kept wait here; only the newest few stay.
    internal static void TrimCache(int keep = 40)
    {
        try
        {
            foreach (var old in new DirectoryInfo(CacheFolder).EnumerateFiles().Where(file => IsAudio(file.Name))
                         .OrderByDescending(file => file.LastWriteTimeUtc).Skip(keep))
                TryDelete(old.FullName);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }

    internal static string? FindDownloaded(string folder, string videoId)
    {
        if (!GuestCatalog.IsVideoId(videoId)) return null;
        try
        {
            // The search ignores case and video ids do not, so the id is compared again exactly.
            return Directory.EnumerateFiles(folder, $"*[{videoId}].*")
                .FirstOrDefault(path => IsAudio(path) && SongName.Match(Path.GetFileNameWithoutExtension(path)).Groups["id"].Value == videoId);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    internal static IReadOnlyList<LocalSong> ListDownloads(string folder)
    {
        var songs = new List<LocalSong>();
        try
        {
            foreach (string path in Directory.EnumerateFiles(folder).Where(IsAudio))
            {
                string name = Path.GetFileNameWithoutExtension(path);
                var match = SongName.Match(name);
                songs.Add(match.Success
                    ? new LocalSong(path, match.Groups["title"].Value, match.Groups["artist"].Value, match.Groups["id"].Value, File.GetLastWriteTime(path))
                    : new LocalSong(path, name, "", null, File.GetLastWriteTime(path)));
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // A missing or unreadable folder simply has no songs.
        }
        return songs.OrderByDescending(song => song.Saved).ToArray();
    }

    // ---- Helpers ----

    private static bool IsAudio(string path) =>
        AudioExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    private static string WatchUrl(string videoId) => "https://music.youtube.com/watch?v=" + videoId;

    // The id ends up on a command line, so nothing but a well-formed id gets through.
    private static void RequireId(string? videoId)
    {
        if (!GuestCatalog.IsVideoId(videoId)) throw new AudioException("That song link isn't valid.");
    }

    private static string MusicFolder()
    {
        string music = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
        return music.Length > 0 ? music : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Music");
    }

    private static string FileName(GuestCatalog.Track track)
    {
        // The caps keep the whole path comfortably under the 260 characters some programs still need.
        string artist = CleanName(track.Artist, 40), title = CleanName(track.Title, 80);
        if (title.Length == 0) title = "Untitled";
        return artist.Length > 0 ? $"{artist} - {title} [{track.Id}]" : $"{title} [{track.Id}]";
    }

    private static string CleanName(string? text, int limit)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        string kept = new((text ?? "").Where(c => !invalid.Contains(c)).ToArray());
        string clean = string.Join(' ', kept.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (clean.Length > limit) clean = clean[..limit];
        // Do not cut an emoji or other two-part character in half.
        if (clean.Length > 0 && char.IsHighSurrogate(clean[^1])) clean = clean[..^1];
        return clean.Trim(' ', '.');
    }

    // Turns yt-dlp's error text into something a listener can act on.
    private static AudioException Failure(string errors, string fallback)
    {
        string text = errors.ToLowerInvariant();
        bool Has(params string[] words) => words.Any(text.Contains);
        return new AudioException(
            Has("confirm your age", "age-restricted", "inappropriate for some users") ? "This song is age-restricted and can't be played here." :
            Has("not a bot", "http error 429", "too many requests") ? "YouTube is busy right now. Try again in a little while." :
            Has("getaddrinfo", "timed out", "urlopen error", "connection", "transporterror", "unreachable") ? "Couldn't reach YouTube. Check your connection." :
            Has("no space left", "not enough space") ? "There isn't enough disk space for this song." :
            Has("http error 403") ? Refused :
            Has("unavailable", "not available", "private video", "removed", "terminated", "members-only", "does not exist", "copyright", "incomplete youtube id") ? "This song isn't available." :
            fallback,
            errors.Trim().Length > 0 ? new InvalidOperationException(errors.Trim()) : null);
    }

    // Every run gets its own temp folder. yt-dlp.exe unpacks about 30 MB of itself into TEMP each time it starts
    // and cannot tidy up when it is killed, so the folder is deleted here once the run is over.
    private static string NewWorkFolder()
    {
        string work = Path.Combine(WorkRoot, Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(work);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new AudioException("Couldn't prepare the audio engine. Check free disk space.", error);
        }
        return work;
    }

    private static async Task RemoveFolderAsync(string folder)
    {
        // A killed process can hold on to its files for a moment, so try a few times.
        for (int attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
                return;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(200).ConfigureAwait(false);
            }
        }
    }

    // Work folders left by a crash or by closing the app in the middle of a download.
    private static void ClearOldWorkFolders()
    {
        try
        {
            foreach (string folder in Directory.EnumerateDirectories(WorkRoot))
                if (DateTime.UtcNow - Directory.GetCreationTimeUtc(folder) > TimeSpan.FromDays(1))
                    Directory.Delete(folder, true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }

    // Runs yt-dlp hidden and waits for it. Cancelling, or running past the timeout, kills it and whatever it started.
    private static async Task<Run> RunAsync(SemaphoreSlim? slots, string work, string[] arguments, TimeSpan timeout, Action<string>? onLine, CancellationToken token)
    {
        if (timeout <= TimeSpan.Zero) throw new AudioException(TooSlow);
        if (slots != null) await slots.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var info = new ProcessStartInfo(ToolPath)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = ToolFolder
            };
            foreach (string argument in arguments) info.ArgumentList.Add(argument);
            info.Environment["TEMP"] = info.Environment["TMP"] = work;

            using var process = await StartAsync(info, token).ConfigureAwait(false);
            // Both pipes are read all the time, so yt-dlp can never block on a full one.
            var output = ReadLinesAsync(process.StandardOutput, onLine);
            var errors = ReadLinesAsync(process.StandardError, null);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(timeout);
            try
            {
                await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                await StopAsync(process).ConfigureAwait(false);
                await Task.WhenAny(Task.WhenAll(output, errors), Task.Delay(2000)).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                throw new AudioException(TooSlow);
            }
            // The pipes close when yt-dlp exits; the short limit only guards against a stray helper keeping one open.
            await Task.WhenAny(Task.WhenAll(output, errors), Task.Delay(3000)).ConfigureAwait(false);
            return new Run(process.ExitCode,
                output.IsCompletedSuccessfully ? output.Result : "", errors.IsCompletedSuccessfully ? errors.Result : "");
        }
        finally
        {
            slots?.Release();
        }
    }

    private static async Task<Process> StartAsync(ProcessStartInfo info, CancellationToken token)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                return Process.Start(info) ?? throw new AudioException("Couldn't start the audio engine.");
            }
            catch (Win32Exception error)
            {
                // The file is missing for an instant while yt-dlp swaps in its own update, so try once more.
                if (attempt == 1)
                {
                    toolReady = false;
                    throw new AudioException("Couldn't start the audio engine.", error);
                }
            }
            await Task.Delay(500, token).ConfigureAwait(false);
        }
    }

    private static async Task<string> ReadLinesAsync(StreamReader reader, Action<string>? onLine)
    {
        var text = new StringBuilder();
        try
        {
            while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                // Progress lines can run into the thousands; only the first part is ever needed afterwards.
                if (text.Length < 64 * 1024) text.AppendLine(line);
                onLine?.Invoke(line);
            }
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException)
        {
            // The process was killed; what was read so far is enough.
        }
        return text.ToString();
    }

    private static async Task StopAsync(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
            // Wait until it is really gone so its files can be deleted.
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or AggregateException or NotSupportedException or TimeoutException)
        {
        }
    }
}
