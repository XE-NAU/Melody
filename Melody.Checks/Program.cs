using System.IO;
using System.Text.Json;
using System.Windows;
using Melody;
using RepeatMode = Windows.Media.MediaPlaybackAutoRepeatMode;

internal static class Program
{
    private static void Check(bool result, string message)
    {
        if (!result) throw new InvalidOperationException(message);
    }

    [STAThread]
    private static void Main(string[] args)
    {
        Check(YouTube.ValidLink("https://music.youtube.com/playlist?list=example"), "Music playlist");
        Check(YouTube.ValidLink("https://youtu.be/example?t=24"), "Shared video");
        foreach (var bad in new[] { "file:///C:/app.exe", "https://youtube.com.example.org/watch",
                     "https://user@youtube.com/watch", "http://youtube.com/watch", "not a link" })
            Check(!YouTube.ValidLink(bad), "Invalid link accepted");

        var timer = new SleepTimer();
        var now = DateTimeOffset.UtcNow;
        timer.Start(now, 2, "edge");
        Check(timer.TakeExpired(now.AddSeconds(119)) == null, "Paused early");
        Check(timer.TakeExpired(now.AddMinutes(2)) == "edge", "Did not pause original player");
        Check(timer.TakeExpired(now.AddMinutes(3)) == null, "Paused twice");
        timer.Start(now, 1, "local");
        timer.Cancel();
        Check(timer.TakeExpired(now.AddMinutes(2)) == null, "Cancelled timer fired");
        CheckWallpaper();
        CheckPreviousSettings();
        CheckTrackShelf();
        CheckGuestLibrary();
        if (args.Contains("--catalog")) CheckLiveSearch().GetAwaiter().GetResult();
        CheckPlaybackAndClock(now);
        CheckDashboard(now);
        Console.WriteLine("Links, sleep timer and wallpaper recovery passed.");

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
                int clipIndex = Array.IndexOf(args, "--clip");
                if (clipIndex >= 0)
                {
                    var path = Path.GetFullPath(args[clipIndex + 1]);
                    art.Failed += Console.Error.WriteLine;
                    art.SetScene("Clip", path);
                    art.SetPlaying(true);
                    var clip = (System.Windows.Controls.MediaElement)art.ClipHost.Children[0];
                    clip.MediaFailed += (_, e) => Console.Error.WriteLine(e.ErrorException);
                    for (var i = 0; i < 50 && (!clip.HasVideo || clip.Position == TimeSpan.Zero); i++)
                        await Task.Delay(100);
                    Check(clip.HasVideo && clip.IsMuted && clip.Position > TimeSpan.Zero,
                        $"Clip: video={clip.HasVideo}, muted={clip.IsMuted}, position={clip.Position}, loaded={clip.IsLoaded}");
                    var ended = false;
                    clip.MediaEnded += (_, _) => ended = true;
                    clip.Position = clip.NaturalDuration.TimeSpan - TimeSpan.FromMilliseconds(200);
                    await Task.Delay(1200);
                    Check(ended && clip.Position > TimeSpan.Zero && clip.Position < TimeSpan.FromSeconds(2),
                        "Clip did not loop");
                    art.SetPlaying(false);
                    Console.WriteLine("Muted clip playback and looping passed.");
                }
                try
                {
                    _ = Desktop.Current();
                    Console.WriteLine("Windows wallpaper read passed (no changes).");
                }
                catch (InvalidOperationException error)
                {
                    Console.WriteLine(error.Message);
                }
                var browser = new BrowserMedia();
                var sources = await browser.RefreshAsync();
                Console.WriteLine($"Windows media API returned {sources.Count} supported sessions.");
                if (args.Contains("--scores"))
                {
                    foreach (var sport in new[] { "Cricket", "Soccer" })
                    {
                        var matches = await ScoreFeed.FetchAsync(sport, CancellationToken.None);
                        Check(matches != null && matches.Count > 0, $"No {sport} scores received");
                        Console.WriteLine($"{sport} feed: {matches!.Count} games, example: {matches[0].Card}");
                    }
                }
                if (args.Contains("--fixture"))
                {
                    var fixture = sources.SingleOrDefault(s => s.Title == "Melody-Check-9147" && s.App == "Edge");
                    if (fixture == null)
                    {
                        var manager = await Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
                        foreach (var session in manager.GetSessions())
                        {
                            var track = await session.TryGetMediaPropertiesAsync();
                            if (track.Title == "Melody-Check-9147")
                                Console.WriteLine($"Fixture identifier: {session.SourceAppUserModelId}");
                        }
                        Console.Error.WriteLine("Edge fixture session not found.");
                        Environment.ExitCode = 1;
                        return;
                    }
                    Check(fixture.Playing, "Fixture not playing");
                    Check(await fixture.PauseAsync(), "Browser declined pause");
                    await Task.Delay(900);
                    var paused = (await browser.RefreshAsync()).Single(s => s.Id == fixture.Id);
                    Check(!paused.Playing, "Pause not reflected in Windows");
                    Check(await paused.ToggleAsync(), "Browser declined resume");
                    await Task.Delay(900);
                    Check((await browser.RefreshAsync()).Any(s => s.Id == fixture.Id && s.Playing), "Resume failed");
                    Check(await paused.NextAsync(), "Browser declined next track");
                    await Task.Delay(900);
                    var next = (await browser.RefreshAsync()).Single(s => s.Id == fixture.Id);
                    Check(next.Title == "Melody-Check-9147-next", "Next track not reflected in Windows");
                    Check(await next.PreviousAsync(), "Browser declined previous track");
                    await Task.Delay(900);
                    Check((await browser.RefreshAsync()).Any(s => s.Id == fixture.Id && s.Title == fixture.Title),
                        "Previous track not reflected in Windows");
                    Console.WriteLine("Edge pause, resume, next, previous and session continuity passed.");
                }
            }
            finally { host.Close(); }
        };
        app.Run(host);
    }

    private static void CheckPreviousSettings()
    {
        var root = Directory.CreateTempSubdirectory("MelodyUpgrade-").FullName;
        var oldFolder = Directory.CreateDirectory(Path.Combine(root, "Melo")).FullName;
        var newFolder = Directory.CreateDirectory(Path.Combine(root, "Melody")).FullName;
        var oldFile = Path.Combine(oldFolder, "settings.json");
        var newFile = Path.Combine(newFolder, "settings.json");
        try
        {
            Settings Load() => Settings.Load(Settings.ExistingPath(root, "settings.json"));
            File.WriteAllText(oldFile, """{"Scene":"Buddy","WidgetOpacity":0.65}""");
            Check(Load() is { Scene: "Buddy", WidgetOpacity: .65 }, "Previous widget preferences were not found");
            File.WriteAllText(newFile, """{"Scene":"Clip","WidgetOpacity":0.8}""");
            Check(Load() is { Scene: "Clip", WidgetOpacity: .8 }, "Old preferences overrode Melody settings");
        }
        finally
        {
            File.Delete(oldFile);
            File.Delete(newFile);
            Directory.Delete(oldFolder);
            Directory.Delete(newFolder);
            Directory.Delete(root);
        }
        Console.WriteLine("Previous settings import and Melody preference priority passed.");
    }

    private static void CheckTrackShelf()
    {
        const string link = "https://music.youtube.com/watch?v=abc_12-ABCD";
        var item = TrackShelfState.Create("Test", link + "&list=PL1234&si=discard");
        Check(item?.Link == link, "Song link retained sharing parameters");
        Check(TrackShelfState.TryNormalize("https://youtu.be/abc_12-ABCD?si=discard", out var shortLink) &&
            shortLink == "https://www.youtube.com/watch?v=abc_12-ABCD", "Shared YouTube link");
        Check(!TrackShelfState.TryNormalize("https://youtube.com.example.com/watch?v=abc_12-ABCD", out _) &&
              !TrackShelfState.TryNormalize(link + "&v=wrong", out _), "Invalid queue target accepted");
        var shelf = new TrackShelfState
        {
            Queue = [new("A", link), new("Duplicate", link + "&t=5"), new("Bad", "not music")],
            Favorites = [new("Playlist", "https://music.youtube.com/playlist?list=PL1234&si=discard")]
        };
        var loaded = JsonSerializer.Deserialize<TrackShelfState>(JsonSerializer.Serialize(shelf))!;
        Check(loaded.Queue.Single().Title == "A" &&
            loaded.Favorites.Single().Link == "https://music.youtube.com/playlist?list=PL1234", "Queue persistence or deduplication");
        var playlist = loaded.Favorites.Single().Link;
        Check(TrackShelfState.MatchesPlayback(link, "abc_12-ABCD", null) &&
              !TrackShelfState.MatchesPlayback(link, "differentId", null), "Manual track change must detach the Melody queue");
        Check(TrackShelfState.MatchesPlayback(playlist, "abc_12-ABCD", "PL1234") &&
              !TrackShelfState.MatchesPlayback(playlist, "abc_12-ABCD", null), "A single track cannot finish a playlist");
        Console.WriteLine("Online tracks, saved playlists and share parameter removal passed.");
    }

    private static void CheckGuestLibrary()
    {
        var catalog = GuestCatalog.Parse("""
            {"continuationContents":{"musicShelfContinuation":{"contents":[
            {"musicResponsiveListItemRenderer":{"playlistItemData":{"videoId":"abc_12-ABCD"},
            "flexColumns":[{"musicResponsiveListItemFlexColumnRenderer":{"text":{"runs":[{"text":"First song"}]}}},
            {"musicResponsiveListItemFlexColumnRenderer":{"text":{"runs":[{"text":"First artist"},{"text":" • "},{"text":"4:08"}]}}}]}},
            {"musicResponsiveListItemRenderer":{"playlistItemData":{"videoId":"invalid"}}}]}}}
            """u8.ToArray());
        Check(catalog.Items.Single() is { Title: "First song", Artist: "First artist", Duration: "4:08" },
            "Search metadata or invalid result filtering failed");
        var lists = new PlaylistCollection();
        var list = lists.Create("  Study  ") ?? throw new InvalidOperationException("Could not create playlist");
        Check(lists.Create("study") == null && lists.Create("  ") == null, "Duplicate or empty playlist accepted");
        Check(lists.Add(list, new("First", "https://youtu.be/abc_12-ABCD")) &&
              !lists.Add(list, new("Alias", "https://music.youtube.com/watch?v=abc_12-ABCD")) &&
              lists.Add(list, new("Second", "https://www.youtube.com/watch?v=abcdefghijk")),
            "Playlist duplicate detection or add failed");
        Check(lists.Rename(list, "Focus"), "Could not rename playlist");
        var settings = JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(new Settings { Playlists = lists }))!;
        var saved = settings.Playlists.Items.Single();
        Check(saved.Name == "Focus" && saved.Tracks.Select(t => t.Title).SequenceEqual(["First", "Second"]),
            "Named playlist or song order was lost on restart");
        Console.WriteLine("Guest search parsing, playlist persistence, order and duplicate checks passed.");
    }

    private static async Task CheckLiveSearch()
    {
        foreach (var videos in new[] { false, true })
        {
            var page = await GuestCatalog.SearchPageAsync("Coldplay", videos, null, CancellationToken.None);
            Check(page.Items.Count > 0 && page.Items.Any(t => t.Artist.Contains("Coldplay", StringComparison.OrdinalIgnoreCase)),
                "Missing guest results for the requested artist");
            Console.WriteLine($"Guest {(videos ? "videos" : "songs")}: {page.Items.Count} results");
            if (page.Next == null) continue;
            var more = await GuestCatalog.SearchPageAsync("Coldplay", videos, page.Next, CancellationToken.None);
            Check(more.Items.Any(t => !page.Items.Any(first => first.Id == t.Id)), "No new results on the second page");
            Console.WriteLine($"Next page: {more.Items.Count} results");
        }
    }

    private static void CheckPlaybackAndClock(DateTimeOffset now)
    {
        var countdown = new Countdown();
        countdown.Start(TimeSpan.FromSeconds(10), now);
        countdown.Pause(now.AddSeconds(4));
        Check(countdown.Remaining(now.AddHours(1)) == TimeSpan.FromSeconds(6), "Paused timer kept ticking");
        countdown.Reset(now.AddHours(1));
        Check(countdown.IsPaused && countdown.Remaining(now.AddHours(1)) == TimeSpan.FromSeconds(10),
            "Reset did not restore paused duration");
        countdown.Resume(now.AddHours(1));
        Check(!countdown.TryComplete(now.AddHours(1).AddSeconds(9)), "Early countdown alarm");
        Check(countdown.TryComplete(now.AddHours(2)) && !countdown.TryComplete(now.AddHours(2)), "Wake alarm was missed or repeated");
        countdown.Start(TimeSpan.FromSeconds(2), now);
        countdown.Cancel();
        Check(!countdown.TryComplete(now.AddMinutes(1)), "Cancelled countdown rang");
        Check(MainWindow.FollowingTrack(0, 3, RepeatMode.Track) == 0, "Repeat one advanced");
        Check(MainWindow.FollowingTrack(2, 3, RepeatMode.List) == 0, "Queue did not wrap");
        Check(MainWindow.FollowingTrack(2, 3, RepeatMode.None) == null, "Queue wrapped with repeat off");
        Check(MainWindow.FollowingTrack(0, 3, RepeatMode.List) == 1, "Repeat queue blocked advancement");
        Check(OfflineMusic.Allowed(new Uri("https://example.org/demo.mp3")) &&
            !OfflineMusic.Allowed(new Uri("https://music.youtube.com/demo.mp3")) &&
            !OfflineMusic.Allowed(new Uri("https://example.org/file.exe")) &&
            !OfflineMusic.Allowed(new Uri("http://example.org/file.wav")), "Direct audio download rules");
        Check(OfflineMusic.MatchesAudio("RIFF1234WAVE"u8, ".wav") &&
            !OfflineMusic.MatchesAudio("<html>Not audio"u8, ".mp3"), "File type mismatch");
        Console.WriteLine("Independent countdown, repeat modes and offline file rules passed.");
    }

    private static void CheckDashboard(DateTimeOffset now)
    {
        var previous = JsonSerializer.Deserialize<Routine>(
            """{"Name":"Chill","Link":"https://music.youtube.com/playlist?list=example","Scene":"Buddy","Light":true}""");
        Check(previous is { Valid: true, Apps: null, Notifications: false }, "Demo routines no longer load");
        var routine = new Routine("Focus", "", "Vinyl", false, null, [@"C:\Music\Player.exe"], true);
        Check(routine.Valid, "Routine without playlist rejected");
        Check(!(routine with { Apps = [@"\\server\share\app.exe"] }).Valid, "Remote app allowed");
        Check(!(routine with { Apps = [@"C:\Music\open.cmd"] }).Valid, "Script accepted as app");

        var reminder = new Reminder { Message = "Water", IntervalMinutes = 35 };
        reminder.Reschedule(now, 5);
        Check(reminder.NextUtc == now.AddMinutes(5), "Wrong snooze deadline");
        reminder.Reschedule(now.AddMinutes(5));
        Check(reminder.NextUtc == now.AddMinutes(40), "Snooze overwrote interval");
        var state = new Settings { Routines = [routine], WidgetOpacity = .65, Reminders = new() { Items = [reminder] } };
        var loaded = JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(state))!;
        Check(loaded.Reminders.Items.Single().NextUtc == reminder.NextUtc &&
            loaded.Routines.Single().Apps!.Single() == routine.Apps![0] && loaded.WidgetOpacity == .65,
            "Dashboard preferences did not survive restart");

        var match = ScoreFeed.Parse("Cricket", """
            {"scores":[{"events":[{"id":"1","date":"2025-01-01T00:00:00Z",
            "status":{"type":{"state":"in","shortDetail":"Live"}},
            "competitions":[{"competitors":[{"team":{"id":"2","displayName":"Red"},"score":"139/3 (17.5)"},
            {"team":{"id":"3","displayName":"Blue"},"score":"155/6"}]}]}]}]}
            """u8.ToArray()).Single();
        Check(match.Card.Contains("139/3") && match.Card.Contains("155/6") && match.Card.Contains("Live"),
            "Cricket card lost wickets or state");
        Check(match.Matches(new() { ["3"] = "Blue" }) && !match.Matches(new() { ["9"] = "Other" }),
            "Team filter did not match the away side");
        Console.WriteLine("Routine migration, app selection, reminder snooze, persistence and score cards passed.");
    }

    private static void CheckWallpaper()
    {
        var original = Path.GetTempFileName();
        var picture = Path.GetTempFileName();
        try
        {
            var state = new Settings();
            var current = original;
            WallpaperChange? saved = null;
            Wallpaper Make() => new(state, () => current, path => current = path, () => saved = state.PendingRestore);
            Make().Apply(picture);
            Check(current == picture && saved?.Before == original, "Previous wallpaper not saved");
            Make().Restore();
            Check(current == original && saved == null, "Recovery after restart");
            Make().Apply(picture);
            current = "changed by user";
            Make().Restore();
            Check(current == "changed by user" && saved == null, "Overwrote user's wallpaper");
        }
        finally
        {
            File.Delete(original);
            File.Delete(picture);
        }
    }
}
