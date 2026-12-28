using System.IO;
using System.Net.Http;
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
        CheckVoice();
        CheckNotch();
        CheckTools();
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
                 "WidgetScale":9,"WidgetView":"Huge","SaveWhenPlayed":true,"NotchFocus":"Everything","NotchOnTop":false,"NotchMusic":false,
                 "NotchAbove":true,"NotchOpacity":0.2,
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
                    WidgetScale: 1.5, WidgetView: "Full", NotchFocus: "Auto", NotchPinned: false, NotchOpacity: .4 },
                "Earlier settings were not carried over or cleaned up, or an older notch did not start on the desktop only");
            Check(old.Scores.Enabled && old.Scores.Following.Count == 0, "Earlier score settings broke loading");
            Check(old.Playlists.Items[0].Tracks.Single().Link == "https://www.youtube.com/watch?v=abc_12-ABCD",
                "Earlier playlists were lost");
            Check(old.Playlists.Items.Count == 2 && old.Playlists.Items[1] is { Name: "Saved songs" } kept &&
                  kept.Tracks.Select(track => track.Title).SequenceEqual(["Kept — Artist", "Queued — Artist"]) &&
                  !JsonSerializer.Serialize(old).Contains("Shelf"), "Songs kept in version 3 were not moved into a playlist");

            var state = new Settings
            {
                DownloadFolder = @"C:\Music\Melody", WidgetView = "Scores", WidgetScale = .7, Volume = .4, Repeat = RepeatMode.One, Shuffle = true,
                WidgetStyle = "Notch", NotchFocus = "Score", NotchPinned = true, NotchOpacity = .5
            };
            state.Scores.Following.Add(new("team", "Soccer", "359", "Arsenal", null, "eng.1"));
            state.Scores.Commentary = true;
            File.WriteAllText(newFile, JsonSerializer.Serialize(state));
            var loaded = Load();
            Check(loaded is { DownloadFolder: @"C:\Music\Melody", WidgetView: "Scores", WidgetScale: .7, Volume: .4, Repeat: RepeatMode.One, Shuffle: true,
                      WidgetStyle: "Notch", NotchFocus: "Score", NotchPinned: true, NotchOpacity: .5 } &&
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

        // Only matches being played right now are shown. With none, the widgets say so and name the next fixture.
        var moment = DateTimeOffset.Now;
        DateTimeOffset kickOff = moment.AddDays(3).Date.AddHours(14);
        ScoreMatch Game(string id, string state, DateTimeOffset start) => new($"Cricket:{id}", "Cricket", "", "", start, state,
            new("2", "Red", "Red", null, "", ""), new("3", "Blue", "Blue", null, "", ""), "", "");
        var followed = ScoreBoard.Followed([Game("1", "post", moment.AddHours(-5)), Game("2", "pre", kickOff), Game("3", "in", moment.AddHours(-1))],
            [new("team", "Cricket", "3", "Blue", null, null)], moment);
        Check(followed.Count == 3 && ScoreBoard.WidgetCards(followed).Single().Id == "Cricket:3" &&
              ScoreBoard.WidgetCards(followed.Where(game => !game.Live).ToList()).Count == 0, "Only live matches may be shown as cards");
        Check(ScoreBoard.Nothing(true, 1) == "No live match right now" && ScoreBoard.Nothing(true, 0) == "Follow teams in Scores" &&
              ScoreBoard.Next(followed, moment) == $"Next: Red v Blue · {kickOff:ddd} {kickOff:t}" &&
              ScoreBoard.Next(followed.Where(game => game.State != "pre").ToList(), moment) == "", "Empty state wording or next fixture");
        Check(ScoreBoard.RefreshDelay([Game("4", "pre", moment.AddMinutes(2))], moment) == TimeSpan.FromSeconds(60) &&
              ScoreBoard.RefreshDelay([Game("4", "pre", moment.AddHours(2)), Game("1", "post", moment.AddHours(-5))], moment) == TimeSpan.FromSeconds(150) &&
              ScoreBoard.StartedNow(Game("3", "in", moment), "pre", moment), "A match about to start must be watched closely and announced");
        Check(ScoreDetails.Life(Game("1", "post", moment), true) is null && ScoreDetails.Life(Game("3", "in", moment), false) is not null,
            "Only live matches are looked up");
        Console.WriteLine("Score parsing, follow rules and the live-only line-up passed.");
    }

    // Answers for ElevenLabs without the internet.
    private sealed class VoiceReply(Func<HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation) =>
            Task.FromResult(answer());
    }

    // The ElevenLabs voice: where its key is kept, what its refusals mean, and when the Windows voice takes over.
    private static void CheckVoice()
    {
        // A made-up key of the right shape, put together here so that no key-like text sits in the source.
        string key = "sk" + "_" + string.Concat(Enumerable.Repeat("0123456789abcdef", 3));
        const string limit = """{"detail":{"status":"quota_exceeded","message":"This request exceeds your quota of 10000. You have 12 credits remaining."}}""";
        string real = VoiceKey.FilePath, folder = Directory.CreateTempSubdirectory("MelodyVoice-").FullName;
        try
        {
            // The key lives in a temporary folder here, so the owner's own key is never touched.
            VoiceKey.FilePath = Path.Combine(folder, "voice.key");
            Check(!VoiceKey.Has && VoiceKey.Read() is null, "A missing key file must read as no key");
            VoiceKey.Save($" {key}\n");
            byte[] stored = File.ReadAllBytes(VoiceKey.FilePath);
            VoiceKey.FilePath = VoiceKey.FilePath;
            Check(VoiceKey.Read() == key && VoiceKey.Ending == "cdef", "The saved key did not read back from its file");
            Check(!System.Text.Encoding.Latin1.GetString(stored).Contains("0123456789abcdef") &&
                  !JsonSerializer.Serialize(new Settings()).Contains("sk_"), "The key must be stored encrypted, and never in the settings");
            File.WriteAllBytes(VoiceKey.FilePath, stored.Reverse().ToArray());
            VoiceKey.FilePath = VoiceKey.FilePath;
            Check(VoiceKey.Read() is null && !VoiceKey.Has, "A damaged key file must read as no key");
            bool refused = false;
            try { VoiceKey.Save("not a key\r\nX: 1"); } catch (ArgumentException) { refused = true; }
            Check(refused && !VoiceKey.Has, "Text that is not a key must be refused");

            // A refusal means the Windows voice speaks, and ElevenLabs is left alone until the key changes.
            VoiceKey.Save(key);
            int asked = 0;
            CloudVoice.Reset(new VoiceReply(() =>
            {
                asked++;
                return new(System.Net.HttpStatusCode.Unauthorized) { Content = new StringContent(limit) };
            }));
            var first = CloudVoice.SayAsync("Four runs.", null, false, default).GetAwaiter().GetResult();
            var second = CloudVoice.SayAsync("Six runs.", null, false, default).GetAwaiter().GetResult();
            Check(first is (null, VoiceProblem.Limit) && second is (null, VoiceProblem.Limit) && asked == 1,
                "After a refusal the Windows voice must speak without asking ElevenLabs again");
            VoiceKey.Save(key);
            CloudVoice.SayAsync("Six runs.", null, false, default).GetAwaiter().GetResult();
            Check(asked == 2, "A newly saved key must be tried");
            VoiceKey.Clear();
            Check(!File.Exists(VoiceKey.FilePath) && CloudVoice.SayAsync("Six runs.", null, false, default).GetAwaiter().GetResult() is (null, VoiceProblem.NoKey) &&
                  asked == 2, "A removed key must be gone, and nothing sent without one");
        }
        finally
        {
            CloudVoice.Reset();
            VoiceKey.FilePath = real;
            Directory.Delete(folder, true);
        }

        // ElevenLabs answers 401 for a used-up limit and 400 for an unknown key, so the status inside the reply decides.
        Check(CloudVoice.Classify(401, limit) == VoiceProblem.Limit &&
              CloudVoice.Classify(401, """{"detail":{"status":"quota_exceeded","message":"This request exceeds your API key (Name) quota of 0."}}""") == VoiceProblem.KeyLimit &&
              CloudVoice.Classify(400, """{"detail":{"status":"invalid_api_key","message":"API key is invalid."}}""") == VoiceProblem.BadKey &&
              CloudVoice.Classify(401, """{"detail":{"code":"unauthorized","status":"missing_permissions","message":"missing the permission"}}""") == VoiceProblem.NoAccess &&
              CloudVoice.Classify(402, """{"detail":{"status":"payment_required","message":"Free users cannot use library voices via the API."}}""") == VoiceProblem.Voice &&
              CloudVoice.Classify(503, "busy") == VoiceProblem.Busy && CloudVoice.Classify(400, "not json") == VoiceProblem.Failed,
            "Refusals from ElevenLabs were told apart wrongly");
        Check(CloudVoice.Classify(new HttpRequestException(HttpRequestError.NameResolutionError)) == VoiceProblem.Offline &&
              CloudVoice.Classify(new TaskCanceledException()) == VoiceProblem.Timeout, "No reply at all was told apart wrongly");
        Check(CloudVoice.Describe(VoiceProblem.BadKey) == "Key not accepted" &&
              CloudVoice.Describe(VoiceProblem.Limit) == "Monthly limit reached, using the Windows voice" &&
              CloudVoice.Describe(VoiceProblem.Offline) == "No internet, using the Windows voice" &&
              CloudVoice.Rest(VoiceProblem.BadKey) > CloudVoice.Rest(VoiceProblem.Timeout) && CloudVoice.Rest(VoiceProblem.None) == TimeSpan.Zero,
            "Voice status wording or the pause after a refusal");
        Check(JsonSerializer.Deserialize<ScorePreferences>("""{"Enabled":true,"Commentary":true}""") is { CloudVoice: true, VoiceId: null } &&
              CloudVoice.VoiceId("../v1/user") == CloudVoice.Default.Id, "Earlier score settings, or a voice id that is not one");
        Console.WriteLine("Voice key storage, failure classes and fallback passed.");
    }

    private static void CheckNotch()
    {
        NotchKind[] none = [], musicThenTimer = [NotchKind.Timer, NotchKind.Music], scoreLast = [NotchKind.Score, NotchKind.Timer, NotchKind.Music];
        Check(Notch.Choose(none, null, false, false, false, false, false) == NotchKind.Clock, "An idle notch should show the clock");
        Check(Notch.Choose(musicThenTimer, null, true, true, false, true, false) == NotchKind.Timer, "The newest activity should win");
        Check(Notch.Choose(musicThenTimer, null, true, false, false, true, false) == NotchKind.Music, "A finished timer should give way to the song");
        Check(Notch.Choose(scoreLast, null, true, true, true, true, true) == NotchKind.Score, "A live match that started last should show");
        Check(Notch.Choose(scoreLast, null, true, true, false, true, true) == NotchKind.Timer, "A match that is not live must not win by itself");
        Check(Notch.Choose(scoreLast, null, false, false, false, true, true) == NotchKind.Music &&
              Notch.Choose(scoreLast, null, false, false, false, false, true) == NotchKind.Score, "Paused song, then an upcoming match");
        // The owner's choice: scores stay up while a newer song plays, and give way only when there is no match to show.
        Check(Notch.Choose(musicThenTimer, NotchKind.Score, true, true, false, true, true) == NotchKind.Score, "Chosen scores must beat music");
        Check(Notch.Choose(musicThenTimer, NotchKind.Score, true, false, false, true, false) == NotchKind.Music &&
              Notch.Choose(none, NotchKind.Timer, false, false, false, false, false) == NotchKind.Clock &&
              Notch.Choose(scoreLast, NotchKind.Music, false, true, true, true, true) == NotchKind.Music,
            "A chosen kind with nothing to show should fall back, and a paused song still counts");
        Check(Notch.Split("161/3 (18.3/20 ov)") == ("161/3", "18.3/20 ov") && Notch.Split("2") == ("2", "") && Notch.Split("") == ("", ""),
            "A score should split into its main figure and the small print after it");
        // The body flares into the top of the screen through thin ears and is round at the bottom.
        var outline = NotchShell.Outline(300, 38, 10, 24);
        static System.Windows.Point At(double x, double y) => new(x, y);
        Check(Math.Abs(outline.Bounds.Width - 300) < .01 && Math.Abs(outline.Bounds.Height - 38) < .01 &&
              outline.FillContains(At(150, 37)) && outline.FillContains(At(8, 1)) && outline.FillContains(At(292, 1)) &&
              !outline.FillContains(At(8, 6)) && !outline.FillContains(At(11, 37)) && !outline.FillContains(At(289, 37)),
            "The notch outline lost its ears or its round bottom corners");
        Console.WriteLine("Notch choice passed.");
    }

    private static void CheckTools()
    {
        var time = new DateTimeOffset(2026, 1, 10, 12, 0, 0, TimeSpan.Zero);
        var clips = new List<ClipboardEntry>();
        Check(ClipboardRules.Add(clips, "one", time) && ClipboardRules.Add(clips, "two", time.AddSeconds(1)), "Copied text was not kept");
        ClipboardRules.Add(clips, "one", time.AddSeconds(2));
        Check(clips.Count == 2 && ClipboardRules.Ordered(clips)[0].Text == "one", "Copying the same text again should move it up, not repeat it");
        Check(!ClipboardRules.Add(clips, "   ", time) && !ClipboardRules.Accepts(new string('x', ClipboardRules.TextLimit + 1)),
            "Blank or huge text was kept");
        for (int i = 0; i < 50; i++) ClipboardRules.Add(clips, $"clip {i}", time.AddMinutes(i + 1));
        Check(clips.Count == ClipboardRules.HistoryLimit, "The clipboard history grew past its limit");
        clips.Add(new ClipboardEntry { Text = "kept", Copied = time, Pinned = true });
        Check(ClipboardRules.Saved(clips, false).Single().Text == "kept" && ClipboardRules.Saved(clips, true).Count == clips.Count,
            "Only pinned text may be saved unless history is kept");
        Check(ClipboardRules.Clean(null, false).Count == 0 && ClipboardRules.Clean([null, new ClipboardEntry { Text = "" }], true).Count == 0,
            "Broken clipboard settings were not cleaned");

        var next = ReminderRules.NextSlot(time.AddHours(-5), 30, time);
        Check(next > time && next <= time.AddMinutes(30), "A repeating reminder must skip missed slots without a burst");
        var reminders = new List<Reminder>
        {
            new() { Message = "Water", Next = time.AddMinutes(-1) }, new() { Message = "  ", Next = time },
            new() { Message = "Later", Next = time.AddHours(1) }, new() { Message = "Off", Next = time.AddMinutes(-5), Enabled = false }
        };
        ReminderRules.CleanUp(reminders, time);
        Check(reminders.Count == 3 && reminders.All(reminder => reminder.Message.Trim().Length > 0), "A blank reminder was kept");
        Check(ReminderRules.Due(reminders, time).Single().Message == "Water", "Only the enabled, overdue reminder is due");
        Check(ReminderRules.TryMinutes("45", out int minutes) && minutes == 45 && !ReminderRules.TryMinutes("0", out _) &&
              !ReminderRules.TryMinutes("2000", out _), "Reminder minutes rules");

        var state = new Settings();
        state.Reminders.Items.Add(new Reminder { Message = "Stretch", Next = time, RepeatMinutes = 60 });
        state.Clipboard.Remember = true;
        state.Clipboard.Items.Add(new ClipboardEntry { Text = "kept", Copied = time, Pinned = true });
        var loaded = JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(state))!;
        Check(loaded.Reminders.Items.Single() is { Message: "Stretch", RepeatMinutes: 60 } saved && saved.Next == time &&
              loaded.Clipboard is { Remember: true } && loaded.Clipboard.Items.Single() is { Text: "kept", Pinned: true },
            "Reminders or pinned clipboard text did not survive a restart");
        Check(AudioMixer.Snapshot() != null && !AudioMixer.SetAppVolume("no such app", 50), "The sound mixer must answer without failing");

        // A two-step GIF where the second step only repaints one corner, as real GIFs do.
        var gif = Path.Combine(Path.GetTempPath(), $"melody-check-{Guid.NewGuid():N}.gif");
        try
        {
            // Written by hand, byte by byte, because the built-in GIF writer cannot say what happens between steps.
            static byte[] Gif(params (int Left, int Top, int Size, byte Colour, int After, int Delay)[] steps)
            {
                var bytes = new List<byte>("GIF89a"u8.ToArray()) { 8, 0, 8, 0, 0x91, 0, 0 };
                bytes.AddRange([0, 0, 0, 255, 0, 0, 0, 255, 0, 0, 0, 255]);
                foreach (var step in steps)
                {
                    bytes.AddRange([0x21, 0xF9, 4, (byte)(step.After << 2), (byte)step.Delay, 0, 0, 0]);
                    bytes.AddRange([0x2C, (byte)step.Left, 0, (byte)step.Top, 0, (byte)step.Size, 0, (byte)step.Size, 0, 0, 2]);
                    var data = new List<byte>();
                    int bits = 0, count = 0;
                    void Emit(int code)
                    {
                        bits |= code << count;
                        for (count += 3; count >= 8; count -= 8, bits >>= 8) data.Add((byte)bits);
                    }
                    for (int i = 0; i < step.Size * step.Size; i++)
                    {
                        if (i % 2 == 0) Emit(4);
                        Emit(step.Colour);
                    }
                    Emit(5);
                    if (count > 0) data.Add((byte)bits);
                    bytes.Add((byte)data.Count);
                    bytes.AddRange(data);
                    bytes.Add(0);
                }
                bytes.Add(0x3B);
                return bytes.ToArray();
            }
            static byte Alpha(System.Windows.Media.Imaging.BitmapSource picture, int x, int y)
            {
                var pixel = new byte[4];
                picture.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
                return pixel[3];
            }
            // The first step fills the picture and asks to be wiped afterwards; the second asks to stay; the third sits in a corner.
            File.WriteAllBytes(gif, Gif((0, 0, 8, 1, 2, 5), (0, 0, 4, 2, 1, 0), (6, 6, 2, 3, 0, 20)));
            var frames = GifFrames.LoadAsync(gif).GetAwaiter().GetResult();
            Check(frames is { Pictures.Count: 3 } && frames.Pictures.All(picture => picture is { PixelWidth: 8, PixelHeight: 8 }),
                "An animated GIF was not read as full pictures");
            Check(frames!.Delays.Select(delay => (int)delay.TotalMilliseconds).SequenceEqual([50, 100, 200]), "GIF step timing");
            Check(Alpha(frames.Pictures[0], 7, 7) == 255 && Alpha(frames.Pictures[1], 7, 7) == 0 && Alpha(frames.Pictures[1], 1, 1) == 255 &&
                  Alpha(frames.Pictures[2], 1, 1) == 255 && Alpha(frames.Pictures[2], 7, 7) == 255 && Alpha(frames.Pictures[2], 5, 5) == 0,
                "A GIF step was not cleared, kept or placed as the file asks");
            Check(GifFrames.LoadAsync(Path.Combine(Path.GetTempPath(), "melody-no-such.gif")).GetAwaiter().GetResult() == null,
                "A missing GIF must be reported, not thrown");
        }
        finally
        {
            File.Delete(gif);
        }
        Console.WriteLine("Clipboard, reminder and mixer rules passed.");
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
