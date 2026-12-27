using System.IO;
using System.Text.Json;
using System.Windows;
using Melody;
using Track = Melody.GuestCatalog.Track;

internal static class Program
{
    private static void Check(bool result, string message)
    {
        if (!result) throw new InvalidOperationException(message);
    }

    [STAThread]
    private static void Main(string[] args)
    {
        var now = DateTimeOffset.UtcNow;
        CheckSettings();
        CheckLinks();
        CheckCatalog();
        CheckDownloads();
        CheckQueue();
        CheckCountdown(now);
        CheckScores();
        CheckShapes();
        if (args.Contains("--catalog")) CheckLiveCatalog().GetAwaiter().GetResult();
        if (args.Contains("--scores")) CheckLiveScores().GetAwaiter().GetResult();
        Console.WriteLine("Offline checks passed.");

        if (!args.Contains("--desktop")) return;
        var app = new Application();
        var art = new Artwork();
        var host = new Window { Content = art, Width = 160, Height = 160, ShowInTaskbar = false };
        host.Loaded += async (_, _) =>
        {
            try
            {
                art.SetPlaying(true);
                await Task.Delay(220);
                Check(art.DiscTurn.Angle > 0, "Record did not spin");
                art.SetScene("Buddy", null);
                await Task.Delay(210);
                Check(art.Bounce.Y > 0, "Buddy did not move");
                art.SetPlaying(false);
                bool failed = false;
                art.Failed += _ => failed = true;
                art.SetScene("Clip", null);
                Check(failed && art.Vinyl.IsVisible, "Missing video did not restore artwork");
                Console.WriteLine("Animated artwork and clip recovery passed.");
                if (args.Contains("--audio")) await CheckLiveAudio();
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error.Message);
                Environment.ExitCode = 1;
            }
            finally { host.Close(); }
        };
        app.Run(host);
    }

    private static void CheckSettings()
    {
        var root = Directory.CreateTempSubdirectory("MelodyUpgrade-").FullName;
        try
        {
            var oldFile = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "Melo")).FullName, "settings.json");
            var newFile = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "Melody")).FullName, "settings.json");
            Settings Load() => Settings.Load(Settings.ExistingPath(root, "settings.json"));

            // A file written by version 3, including the sections version 4 removed.
            File.WriteAllText(oldFile, """
                {"Scene":"Buddy","WidgetOpacity":0.65,"Light":true,"Volume":7,"Repeat":9,"DownloadFolder":"relative",
                 "WidgetScale":9,"WidgetView":"Huge","SaveWhenPlayed":true,
                 "Routines":[{"Name":"Chill","Link":"","Scene":"Vinyl","Light":false}],"Reminders":{"Items":[]},
                 "Shelf":{"Queue":[{"Title":"Queued — Artist","Link":"https://youtu.be/abcdefghijk"}],
                          "Favorites":[{"Title":"Kept — Artist","Link":"https://music.youtube.com/watch?v=ABCDEFGHIJK"},
                                       {"Title":"A mix","Link":"https://music.youtube.com/playlist?list=PL1234"}]},
                 "PendingRestore":null,
                 "Scores":{"Enabled":true,"Cricket":true,"SoccerTeams":{"1":"A"}},
                 "Playlists":{"Items":[{"Name":"Focus","Tracks":[{"Title":"First — Artist","Link":"https://youtu.be/abc_12-ABCD"}]}]}}
                """);
            var old = Load();
            Check(old is { Scene: "Buddy", WidgetOpacity: .65, Light: true, Volume: 1, Repeat: RepeatMode.Off, DownloadFolder: null,
                    WidgetScale: 1.5, WidgetView: "Full" },
                "Earlier settings were not carried over or cleaned up");
            Check(old.Scores.Enabled && old.Scores.Following.Count == 0, "Earlier score settings broke loading");
            Check(old.Playlists.Items[0].Tracks.Single().Link == "https://www.youtube.com/watch?v=abc_12-ABCD",
                "Earlier playlists were lost");
            Check(old.Playlists.Items.Count == 2 && old.Playlists.Items[1] is { Name: "Saved songs" } kept &&
                  kept.Tracks.Select(track => track.Title).SequenceEqual(["Kept — Artist", "Queued — Artist"]) &&
                  !JsonSerializer.Serialize(old).Contains("Shelf"), "Songs kept in version 3 were not moved into a playlist");

            var state = new Settings
            {
                DownloadFolder = @"C:\Music\Melody", WidgetView = "Scores", WidgetScale = .7, Volume = .4, Repeat = RepeatMode.One, Shuffle = true
            };
            state.Scores.Following.Add(new("team", "Soccer", "359", "Arsenal", null, "eng.1"));
            state.Scores.Commentary = true;
            File.WriteAllText(newFile, JsonSerializer.Serialize(state));
            var loaded = Load();
            Check(loaded is { DownloadFolder: @"C:\Music\Melody", WidgetView: "Scores", WidgetScale: .7, Volume: .4, Repeat: RepeatMode.One, Shuffle: true } &&
                  loaded.Scores.Commentary && loaded.Scores.Following.Single() is { Id: "359", Name: "Arsenal", League: "eng.1" },
                "New settings did not survive a restart or the old file took priority");
        }
        finally
        {
            Directory.Delete(root, true);
        }
        Console.WriteLine("Settings upgrade and persistence passed.");
    }

    private static void CheckLinks()
    {
        const string link = "https://music.youtube.com/watch?v=abc_12-ABCD";
        Check(TrackShelfState.Create("Test", link + "&list=PL1234&si=discard")?.Link == link, "Song link kept sharing parameters");
        Check(TrackShelfState.TryNormalize("https://youtu.be/abc_12-ABCD?si=discard", out var shortLink) &&
            shortLink == "https://www.youtube.com/watch?v=abc_12-ABCD", "Shared link");
        Check(!TrackShelfState.TryNormalize("https://youtube.com.example.com/watch?v=abc_12-ABCD", out _) &&
              !TrackShelfState.TryNormalize(link + "&v=wrong", out _), "Invalid link accepted");

        var lists = new PlaylistCollection();
        var list = lists.Create("  Study  ") ?? throw new InvalidOperationException("Could not create playlist");
        Check(lists.Create("study") == null && lists.Create("  ") == null, "Duplicate or empty playlist accepted");
        var song = new Track("abc_12-ABCD", "First song", "First artist", "4:08", null);
        Check(lists.Add(list, GuestCatalog.ToEntry(song)) && !lists.Add(list, new("Alias", link)) &&
              lists.Add(list, new("Second", "https://www.youtube.com/watch?v=abcdefghijk")), "Playlist add or duplicate detection");
        Check(lists.Rename(list, "Focus"), "Could not rename playlist");
        var saved = JsonSerializer.Deserialize<PlaylistCollection>(JsonSerializer.Serialize(lists))!.Items.Single();
        Check(saved.Name == "Focus" && saved.Tracks.Count == 2, "Playlist lost on restart");
        Check(GuestCatalog.FromEntry(saved.Tracks[0]) is { Id: "abc_12-ABCD", Title: "First song", Artist: "First artist" } restored &&
              restored.Thumbnail?.Host == "i.ytimg.com", "Playlist song did not turn back into a playable track");
        Check(GuestCatalog.FromEntry(new("Mix", "https://music.youtube.com/playlist?list=PL1234")) == null, "Playlist link treated as a song");
        Console.WriteLine("Links and playlists passed.");
    }

    private static void CheckCatalog()
    {
        var results = GuestCatalog.Parse("""
            {"continuationContents":{"musicShelfContinuation":{"contents":[
            {"musicResponsiveListItemRenderer":{"playlistItemData":{"videoId":"abc_12-ABCD"},
            "flexColumns":[{"musicResponsiveListItemFlexColumnRenderer":{"text":{"runs":[{"text":"First song"}]}}},
            {"musicResponsiveListItemFlexColumnRenderer":{"text":{"runs":[{"text":"First artist"},{"text":" • "},{"text":"4:08"}]}}}]}},
            {"musicResponsiveListItemRenderer":{"playlistItemData":{"videoId":"invalid"}}}]}}}
            """u8.ToArray());
        Check(results.Items.Single() is { Title: "First song", Artist: "First artist", Duration: "4:08" }, "Search result parsing");

        var suggestions = GuestCatalog.ParseSuggestions("""
            {"contents":[{"searchSuggestionsSectionRenderer":{"contents":[
            {"searchSuggestionRenderer":{"suggestion":{"runs":[{"text":"first"},{"text":" song"}]}}},
            {"searchSuggestionRenderer":{"suggestion":{"runs":[{"text":"first artist"}]}}}]}}]}
            """u8.ToArray());
        Check(suggestions.SequenceEqual(["first song", "first artist"]), "Suggestion parsing");
        Check(GuestCatalog.ParseSuggestions("{}"u8.ToArray()).Count == 0, "Empty suggestions");

        var mix = GuestCatalog.ParseRadio("""
            {"contents":{"singleColumnMusicWatchNextResultsRenderer":{"tabbedRenderer":{"watchNextTabbedResultsRenderer":{"tabs":[
            {"tabRenderer":{"content":{"musicQueueRenderer":{"content":{"playlistPanelRenderer":{"contents":[
            {"playlistPanelVideoRenderer":{"videoId":"abc_12-ABCD","title":{"runs":[{"text":"First song"}]},
             "longBylineText":{"runs":[{"text":"First artist"},{"text":" • "},{"text":"Album"},{"text":" • "},{"text":"2020"}]},
             "lengthText":{"runs":[{"text":"4:08"}]},
             "thumbnail":{"thumbnails":[{"url":"https://lh3.googleusercontent.com/cover=w60-h60-l90-rj"}]}}},
            {"playlistPanelVideoRenderer":{"videoId":"bad"}}]}}}}}}]}}}}}
            """u8.ToArray());
        Check(mix.Single() is { Id: "abc_12-ABCD", Title: "First song", Artist: "First artist", Duration: "4:08" },
            "Mix parsing");
        Check(Pictures.Large(new Uri("https://lh3.googleusercontent.com/cover=w60-h60-l90-rj"))!.AbsoluteUri.EndsWith("=w544-h544-l90-rj") &&
              Pictures.Allowed(Pictures.Cover("abc_12-ABCD")) && !Pictures.Allowed(new Uri("https://example.org/a.png")) &&
              !Pictures.Allowed(new Uri("http://i.ytimg.com/a.jpg")), "Picture address rules");
        Console.WriteLine("Search, suggestion and mix parsing passed.");
    }

    private static void CheckDownloads()
    {
        var folder = Directory.CreateTempSubdirectory("MelodySongs-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "First artist - First song [abc_12-ABCD].m4a"), "");
            File.WriteAllText(Path.Combine(folder, "Old recording.mp3"), "");
            File.WriteAllText(Path.Combine(folder, "notes.txt"), "");
            var songs = AudioEngine.ListDownloads(folder);
            Check(songs.Count == 2, "Download folder listing");
            Check(songs.Single(song => song.Id != null) is { Id: "abc_12-ABCD", Title: "First song", Artist: "First artist" },
                "Saved song name was not understood");
            var plain = songs.Single(song => song.Id == null);
            Check(plain.Title == "Old recording" && Player.IsFile(Library.ToTrack(plain)), "Plain audio file");
            Check(AudioEngine.FindDownloaded(folder, "abc_12-ABCD") != null && AudioEngine.FindDownloaded(folder, "abcdefghijk") == null,
                "Saved song lookup");
            Check(AudioEngine.ListDownloads(Path.Combine(folder, "missing")).Count == 0, "Missing folder");

            // A second, older file for the same song: the row and the delete button must both mean the newest one.
            var older = Path.Combine(folder, "First song [abc_12-ABCD].mp3");
            File.WriteAllText(older, "");
            File.SetLastWriteTime(older, DateTime.Now.AddDays(-2));
            Library.Use(() => folder);
            Check(Library.PathOf("abc_12-ABCD") == Library.Songs.First(song => song.Id == "abc_12-ABCD").Path &&
                  Library.PathOf("abc_12-ABCD")!.EndsWith(".m4a"), "A song with two files pointed at the older file");
            Check(Settings.ValidFolder(folder) && !Settings.ValidFolder("Music") && !Settings.ValidFolder(null), "Folder rules");

            // The owner's own logo and background pictures are kept in one folder under fixed names.
            string usual = Pictures.Folder;
            Pictures.Folder = Path.Combine(folder, "Pictures");
            try
            {
                var picture = Path.Combine(folder, "My Photo.PNG");
                using (var file = File.Create(picture))
                {
                    var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(System.Windows.Media.Imaging.BitmapSource.Create(
                        4, 4, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, new byte[64], 16)));
                    encoder.Save(file);
                }
                Check(Pictures.Chosen("logo") == null, "A logo was found before one was chosen");
                Check(Pictures.Choose("logo", picture) && Pictures.Chosen("logo") == Path.Combine(Pictures.Folder, "logo.png") &&
                      Pictures.LoadFile(Pictures.Chosen("logo"), 64) != null, "Choosing a logo picture");
                Check(!Pictures.Choose("window", Path.Combine(folder, "notes.txt")) && Pictures.Chosen("window") == null,
                    "A file that is not a picture was accepted");
                Check(Pictures.Choose("logo", Pictures.Chosen("logo")!) && File.Exists(Pictures.Chosen("logo")),
                    "Choosing the picture already in use removed it");
                Pictures.Clear("logo");
                Check(Pictures.Chosen("logo") == null && File.Exists(picture), "Removing the logo failed or touched the original picture");
            }
            finally
            {
                Pictures.Folder = usual;
            }

            // A song file whose header has an edit list, plus the same four letters inside the audio data.
            static byte[] Box(string kind, params byte[][] parts)
            {
                var body = parts.SelectMany(part => part).ToArray();
                var box = new byte[8 + body.Length];
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(box, (uint)box.Length);
                System.Text.Encoding.ASCII.GetBytes(kind, box.AsSpan(4));
                body.CopyTo(box, 8);
                return box;
            }
            byte[][] parts =
            [
                Box("ftyp", "dash"u8.ToArray()),
                Box("moov", Box("mvhd", new byte[4]),
                    Box("trak", Box("tkhd", new byte[4]), Box("edts", Box("elst", new byte[8])), Box("mdia", new byte[4]))),
                Box("moof", new byte[4]), Box("mdat", Box("edts", new byte[4]))
            ];
            var song = Path.Combine(folder, "edit list.m4a");
            var before = parts.SelectMany(part => part).ToArray();
            File.WriteAllBytes(song, before);
            AudioEngine.MakePlayable(song);
            var after = File.ReadAllBytes(song);
            string header = System.Text.Encoding.ASCII.GetString(after, 0, parts[0].Length + parts[1].Length);
            string audio = System.Text.Encoding.ASCII.GetString(after, after.Length - parts[3].Length, parts[3].Length);
            Check(after.Length == before.Length && !header.Contains("edts") && header.Contains("free") && audio.Contains("edts"),
                "The edit list was not hidden, or the audio data was changed");
        }
        finally
        {
            Directory.Delete(folder, true);
        }
        Console.WriteLine("Download folder checks passed.");
    }

    private static void CheckQueue()
    {
        // Files that do not exist fail at once, so the queue rules can be checked without playing anything.
        Track Missing(string name) => new(Path.Combine(Path.GetTempPath(), $"melody-missing-{name}.m4a"), name, "", "", null);
        var tracks = new[] { Missing("a"), Missing("b"), Missing("c"), Missing("d") };
        using var player = new Player();
        var messages = new List<string>();
        player.Failed += messages.Add;
        player.Play(tracks, 0, "Check");
        Check(messages.Count == 3 && player.Index == 2 && !player.Playing && !player.Loading,
            "Playback should stop after three songs in a row fail");
        Check(player.Source == "Check" && player.Current == tracks[2], "Queue position");

        var extra = Missing("e");
        Check(player.PlayNext(extra) && player.Queue[3] == extra && player.Queue.Count == 5, "Play next");
        player.Shuffle = true;
        Check(player.NextIndex() == 3, "A song queued to play next must come first even with shuffle on");
        player.Shuffle = false;
        Check(!player.PlayNext(tracks[2]), "The current song cannot be queued after itself");
        Check(player.PlayNext(tracks[0]) && player.Queue[2] == tracks[0] && player.Index == 1 && player.Current == tracks[2],
            "Moving an earlier song to play next");
        player.RemoveAt(0);
        Check(player.Index == 0 && player.Current == tracks[2], "Removing an earlier song");
        player.RemoveAt(player.Index);
        Check(player.Queue.Count == 4, "The current song must stay in the queue");
        player.Extend([extra, Missing("f")]);
        Check(player.Queue.Count == 5, "Extending the queue added a duplicate");

        using var single = new Player { Shuffle = true, Repeat = RepeatMode.All };
        single.Play([Missing("solo")], 0, "Check");
        Check(single.NextIndex() == 0, "One song with shuffle and repeat should play again");
        single.Repeat = RepeatMode.Off;
        Check(single.NextIndex() == -1, "Shuffle without repeat should stop after every song has played");
        Console.WriteLine("Queue rules passed.");
    }

    private static void CheckCountdown(DateTimeOffset now)
    {
        var countdown = new Countdown();
        countdown.Start(TimeSpan.FromSeconds(10), now);
        countdown.Pause(now.AddSeconds(4));
        Check(countdown.Remaining(now.AddHours(1)) == TimeSpan.FromSeconds(6), "Paused timer kept ticking");
        countdown.Reset(now.AddHours(1));
        Check(countdown.IsPaused && countdown.Remaining(now.AddHours(1)) == TimeSpan.FromSeconds(10), "Reset");
        countdown.Resume(now.AddHours(1));
        Check(!countdown.TryComplete(now.AddHours(1).AddSeconds(9)), "Early alarm");
        Check(countdown.TryComplete(now.AddHours(2)) && !countdown.TryComplete(now.AddHours(2)), "Alarm missed or repeated");
        countdown.Start(TimeSpan.FromSeconds(2), now);
        countdown.Cancel();
        Check(!countdown.TryComplete(now.AddMinutes(1)), "Cancelled timer rang");
        Console.WriteLine("Countdown passed.");
    }

    private static void CheckScores()
    {
        var match = ScoreFeed.ParseMatches("Cricket", """
            {"scores":[{"leagues":[{"id":"8048","name":"Test League"}],"events":[{"id":"1","date":"2025-01-01T00:00:00Z",
            "status":{"type":{"state":"in","shortDetail":"Live"}},
            "competitions":[{"competitors":[
            {"team":{"id":"2","displayName":"Red","abbreviation":"RED","logo":"https://a.espncdn.com/i/teamlogos/cricket/500/2.png"},"score":"139/3 (17.5)"},
            {"team":{"id":"3","displayName":"Blue","abbreviation":"BLU"},"score":"155/6"}]}]}]}]}
            """u8.ToArray()).Single();
        Check(match is { Sport: "Cricket", Live: true } && match.Home.Score.Contains("139/3") && match.Away.Score.Contains("155/6"),
            "Cricket score lost runs, wickets or state");
        Check(match.Involves(new("team", "Cricket", "3", "Blue", null, null)) &&
              !match.Involves(new("team", "Cricket", "9", "Other", null, null)) &&
              !match.Involves(new("team", "Soccer", "3", "Blue", null, null)), "Followed team matching");
        var card = match.ToCard();
        Check(card.Live && card.HomeScore.Contains("139/3") && card.HomeLogo != null && card.AwayLogo == null, "Widget score card");
        Check(ScoreFeed.ParseMatches("Soccer", "not json"u8.ToArray()).Count == 0, "Bad score data must be ignored");
        Check(ScoreBoard.Valid(new("league", "Soccer", "eng.1", "Premier League", null, null)) &&
              !ScoreBoard.Valid(new("player", "Soccer", "1", "Someone", null, null)) && !ScoreBoard.Valid(null), "Follow rules");
        Check(ScoreCatalog.SoccerLeagues.Length >= 20 && ScoreCatalog.CricketLeagues.Length >= 10, "Built-in competitions");
        Console.WriteLine("Score parsing and follow rules passed.");
    }

    private static void CheckShapes()
    {
        foreach (var (width, height, radius) in new[] { (200d, 80d, 22d), (36d, 36d, 30d), (4d, 2d, 18d), (100d, 50d, 0d) })
        {
            var bounds = SmoothBorder.Shape(new Rect(0, 0, width, height), radius).Bounds;
            Check(Math.Abs(bounds.Width - width) < .01 && Math.Abs(bounds.Height - height) < .01, "Smooth corner outline left its box");
        }
    }

    private static async Task CheckLiveCatalog()
    {
        foreach (var videos in new[] { false, true })
        {
            var page = await GuestCatalog.SearchPageAsync("Coldplay", videos, null, CancellationToken.None);
            Check(page.Items.Any(t => t.Artist.Contains("Coldplay", StringComparison.OrdinalIgnoreCase)), "No live search results");
            Console.WriteLine($"Live {(videos ? "videos" : "songs")}: {page.Items.Count} results");
            if (page.Next == null) continue;
            var more = await GuestCatalog.SearchPageAsync("Coldplay", videos, page.Next, CancellationToken.None);
            Check(more.Items.Any(t => !page.Items.Any(first => first.Id == t.Id)), "No new results on the second page");
        }
        var suggestions = await GuestCatalog.SuggestAsync("coldp", CancellationToken.None);
        Check(suggestions.Count > 0, "No live suggestions");
        var seed = (await GuestCatalog.SearchAsync("Coldplay Yellow", CancellationToken.None))[0];
        var mix = await GuestCatalog.RadioAsync(seed.Id, CancellationToken.None);
        Check(mix.Count > 10 && mix.All(t => t.Title.Length > 0), "No live mix");
        Console.WriteLine($"Live suggestions: {suggestions.Count}; mix for “{seed.Title}”: {mix.Count} songs");
    }

    private static async Task CheckLiveScores()
    {
        var following = new ScoreFollow[]
        {
            new("league", "Soccer", "eng.1", "Premier League", null, "eng.1"),
            new("league", "Cricket", "8044", "Big Bash League", null, "8044")
        };
        var update = await new ScoreLoader().LoadAsync(following, CancellationToken.None);
        Check(!update.Failed && update.Matches.Count > 0, "No live scores received");
        var catalog = new ScoreCatalog();
        Check(await catalog.LoadAsync(CancellationToken.None), "Team list did not load");
        var found = catalog.Search("Arsenal", null, 5);
        Check(found.Any(entry => entry.Follow.Name.Contains("Arsenal") && entry.Follow.Logo != null), "Team search or logo");
        Console.WriteLine($"Live scores: {update.Matches.Count} matches; team search found {found[0].Follow.Name}");
    }

    private static async Task CheckLiveAudio()
    {
        var song = (await GuestCatalog.SearchAsync("Coldplay Yellow", CancellationToken.None))[0];
        await AudioEngine.EnsureAsync(null, CancellationToken.None);
        using var player = new Player { Volume = 0 };
        string? problem = null;
        player.Failed += message => problem = message;
        player.Play([song], 0, "Check");
        await Plays(player, () => problem);
        Check(player.Duration > TimeSpan.FromSeconds(30), $"Unexpected length {player.Duration}");
        player.Seek(player.Duration - TimeSpan.FromSeconds(90));
        await Task.Delay(1500);
        Check(player.Position > player.Duration - TimeSpan.FromSeconds(91), "Seeking failed");
        player.Toggle();
        await Task.Delay(600);
        Check(!player.Playing, "Pause failed");
        Console.WriteLine($"Live audio: “{song.Title}” played, seeked to {player.Position:m\\:ss} of {player.Duration:m\\:ss} and paused.");

        // Different songs come in slightly different files, so a handful from the mix are played as well.
        var mix = (await GuestCatalog.RadioAsync(song.Id, CancellationToken.None)).Where(t => t.Id != song.Id).Take(6).ToArray();
        player.Play(mix, 0, "Mix");
        for (int i = 0; i < mix.Length; i++)
        {
            Check(player.Current == mix[i], $"Queue did not move on to song {i + 1}");
            await Plays(player, () => problem);
            Console.WriteLine($"  played “{mix[i].Title}” ({player.Duration:m\\:ss})");
            if (i + 1 < mix.Length) player.Next();
        }
        Console.WriteLine($"Live audio: {mix.Length} songs from the mix all played.");
    }

    private static async Task Plays(Player player, Func<string?> problem)
    {
        for (int i = 0; i < 600 && problem() == null && (player.Loading || player.Position < TimeSpan.FromSeconds(1.5)); i++)
            await Task.Delay(100);
        Check(problem() == null, $"Playback failed: {problem()}");
        Check(player.Playing && player.Position >= TimeSpan.FromSeconds(1.5) && player.Position < player.Duration,
            $"“{player.Current?.Title}” did not play (position {player.Position}, length {player.Duration})");
    }
}
