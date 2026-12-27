using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace Melody;

internal sealed class ScorePreferences
{
    public bool Enabled { get; set; } = true;
    public bool Commentary { get; set; }
    public List<ScoreFollow> Following { get; set; } = [];
}

// Kind is "team" or "league"; Sport is "Soccer" or "Cricket"; League is the ESPN league slug or id when known.
internal sealed record ScoreFollow(string Kind, string Sport, string Id, string Name, string? Logo, string? League);

// Detail is an optional third line: the batters and bowler in cricket, the last scorer in football.
internal sealed record ScoreCard(string Sport, string League, string HomeName, string? HomeLogo, string HomeScore,
    string AwayName, string? AwayLogo, string AwayScore, string Status, bool Live, string Detail = "");

// Score is the main figure ("2" or "161/3"); Note is the cricket detail in brackets ("18.3/20 ov, target 157").
internal sealed record ScoreSide(string Id, string Name, string Short, string? Logo, string Score, string Note,
    bool Winner = false);

// State is ESPN's "pre", "in" or "post". LeagueId is a slug for football ("eng.1") and a number for cricket ("8048").
// Scorer is the last goal in football ("N. Jackson 16'").
internal sealed record ScoreMatch(string Id, string Sport, string LeagueId, string League, DateTimeOffset Start,
    string State, ScoreSide Home, ScoreSide Away, string Detail, string Summary, string Scorer = "")
{
    public bool Live => State == "in";

    public bool Involves(ScoreFollow follow) => follow.Sport == Sport &&
        (follow.Kind == "league" ? follow.Id == LeagueId : follow.Id == Home.Id || follow.Id == Away.Id);

    public string Status => State switch
    {
        "pre" => Detail == "" ? ScoreBoard.When(Start, DateTimeOffset.Now) : Detail,
        "in" => Join(Detail, Summary),
        _ => Summary != "" ? Summary : Detail != "" ? Detail : "Final"
    };

    public string Caption
    {
        get
        {
            string league = League != "" ? League : Sport == "Soccer" ? "Football" : Sport;
            return State == "post" ? Join(Start.ToLocalTime().ToString("ddd d MMM"), league) : league;
        }
    }

    // The card for the widget. A detail passed in (the batters and bowler from the live feed) replaces the last scorer.
    public ScoreCard ToCard(string detail = "") => new(Sport, League, Home.Short, Home.Logo, CardScore(Home),
        Away.Short, Away.Logo, CardScore(Away), Status, Live, detail == "" ? Scorer : detail);

    private static string CardScore(ScoreSide side) =>
        side.Note == "" ? side.Score : $"{side.Score} ({side.Note.Split(',')[0].Trim()})";

    private static string Join(string first, string second) =>
        first == "" ? second : second == "" ? first : $"{first} · {second}";
}

internal sealed record ScoreEntry(ScoreFollow Follow, string Code);

internal sealed record ScoreUpdate(List<ScoreMatch> Matches, bool Failed);

// The rules for what is shown, in what order, and when to alert. No network or UI here.
internal static class ScoreBoard
{
    internal static string Key(ScoreFollow follow) => $"{follow.Kind}|{follow.Sport}|{follow.Id}";

    // Ids end up inside request addresses, so only plain ESPN ids and slugs are accepted.
    internal static bool Valid(ScoreFollow? follow) =>
        follow is { Kind: "team" or "league", Sport: "Soccer" or "Cricket", Id.Length: > 0 and <= 40, Name.Length: > 0 } &&
        follow.Id.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-');

    // Live matches first, then upcoming by start time, then results with the newest first.
    internal static List<ScoreMatch> Followed(IEnumerable<ScoreMatch> matches, IReadOnlyList<ScoreFollow> following,
        DateTimeOffset now) =>
        matches.Where(m => following.Any(m.Involves) && (m.State != "pre" || m.Start > now.AddHours(-3)))
            .OrderBy(m => m.State switch { "in" => 0, "pre" => 1, _ => 2 })
            .ThenBy(m => m.State == "post" ? -m.Start.UtcTicks : m.Start.UtcTicks)
            .ThenBy(m => m.Id, StringComparer.Ordinal).ToList();

    // The widget rotates through what matters now; with nothing close it falls back to the next match and the last result.
    internal static List<ScoreMatch> WidgetCards(IReadOnlyList<ScoreMatch> followed, DateTimeOffset now)
    {
        var cards = followed.Where(m => m.Live)
            .Concat(followed.Where(m => m.State == "pre" && m.Start < now.AddDays(3)).Take(6))
            .Concat(followed.Where(m => m.State == "post" && m.Start > now.AddHours(-36)).Take(6)).ToList();
        return cards.Count > 0 ? cards : followed.Where(m => m.State == "pre").Take(1)
            .Concat(followed.Where(m => m.State == "post").Take(1)).ToList();
    }

    // True the first time a match is seen live, unless it was already well under way when it was first seen.
    internal static bool StartedNow(ScoreMatch match, string? stateBefore, DateTimeOffset now) =>
        match.Live && (stateBefore == "pre" || (stateBefore is null && now - match.Start <= TimeSpan.FromMinutes(10)));

    internal static TimeSpan RefreshDelay(IReadOnlyList<ScoreMatch> followed, DateTimeOffset now) =>
        followed.Any(m => m.Live || (m.State == "pre" && m.Start < now.AddMinutes(3)))
            ? TimeSpan.FromSeconds(60) : TimeSpan.FromSeconds(150);

    internal static string When(DateTimeOffset start, DateTimeOffset now)
    {
        var local = start.ToLocalTime();
        string time = local.ToString("t");
        return (local.Date - now.ToLocalTime().Date).Days switch
        {
            0 => $"Today {time}",
            1 => $"Tomorrow {time}",
            _ => $"{local:ddd d MMM} {time}"
        };
    }
}

// Talks to ESPN's public score service. The Parse methods are pure: they take the downloaded JSON and never throw.
internal static class ScoreFeed
{
    internal const string Site = "https://site.api.espn.com/apis/site/v2/sports/";
    private const string Finder = "https://site.web.api.espn.com/apis/common/v3/search";

    private static readonly HttpClient Client = new(new HttpClientHandler
    {
        AutomaticDecompression = DecompressionMethods.All, UseCookies = false, AllowAutoRedirect = false
    })
    {
        Timeout = TimeSpan.FromSeconds(15),
        MaxResponseContentBufferSize = 16 * 1024 * 1024
    };
    private static readonly SemaphoreSlim Gate = new(12);

    // Returns null when the request fails, times out or is cancelled.
    internal static async Task<byte[]?> GetAsync(string address, CancellationToken cancellation)
    {
        try
        {
            await Gate.WaitAsync(cancellation).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        try
        {
            return await Client.GetByteArrayAsync(address, cancellation).ConfigureAwait(false);
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or IOException)
        {
            return null;
        }
        finally
        {
            Gate.Release();
        }
    }

    // ESPN's own search, used to find teams and series that are not in the downloaded lists. It is often busy.
    internal static async Task<List<ScoreEntry>> SearchAsync(string text, CancellationToken cancellation)
    {
        string query = Uri.EscapeDataString(text.Trim().ToLowerInvariant());
        var replies = await Task.WhenAll(new[] { "soccer", "cricket" }.Select(sport =>
            GetAsync($"{Finder}?query={query}&limit=8&sport={sport}", cancellation))).ConfigureAwait(false);
        return replies.SelectMany(reply => reply is null ? [] : ParseSearch(reply)).ToList();
    }

    // Reads a football scoreboard, a football team schedule, the cricket score panel or a cricket league scoreboard.
    internal static List<ScoreMatch> ParseMatches(string sport, ReadOnlyMemory<byte> json)
    {
        var matches = new List<ScoreMatch>();
        try
        {
            using var document = JsonDocument.Parse(json);
            var panel = Field(document.RootElement, "scores");
            if (panel.ValueKind == JsonValueKind.Array)
                foreach (var series in panel.EnumerateArray()) ReadEvents(sport, series, matches);
            else ReadEvents(sport, document.RootElement, matches);
        }
        catch (JsonException)
        {
        }
        return matches.DistinctBy(m => m.Id).ToList();
    }

    private static void ReadEvents(string sport, JsonElement board, List<ScoreMatch> matches)
    {
        var events = Field(board, "events");
        if (events.ValueKind != JsonValueKind.Array) return;
        var boardLeague = First(Field(board, "leagues"));
        foreach (var game in events.EnumerateArray())
        {
            var competition = First(Field(game, "competitions"));
            var sides = Field(competition, "competitors");
            string id = Text(game, "id");
            if (id == "" || sides.ValueKind != JsonValueKind.Array || sides.GetArrayLength() != 2 ||
                !DateTimeOffset.TryParse(Text(game, "date"), CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out var start)) continue;

            var status = Field(game, "status");
            if (status.ValueKind != JsonValueKind.Object) status = Field(competition, "status");
            var type = Field(status, "type");
            string state = Text(type, "state");
            if (state is not ("pre" or "in" or "post")) continue;
            string description = Text(type, "description"), brief = Text(type, "shortDetail");
            string detail = state switch
            {
                "pre" => description is "" or "Scheduled" ? "" : description,
                "in" when brief is "" or "Live" => description == "Live" ? "" : description,
                _ => brief
            };
            // Postponed and cancelled games are "post" but were never played, so they have no score.
            bool played = state == "in" || (state == "post" && Field(type, "completed").ValueKind != JsonValueKind.False);

            var home = Side(sport, sides[0], played);
            var away = Side(sport, sides[1], played);
            if (home is null || away is null) continue;
            if (Text(sides[1], "homeAway") == "home") (home, away) = (away, home);

            var league = Field(game, "league");
            if (league.ValueKind != JsonValueKind.Object) league = boardLeague;
            string leagueId = Text(league, sport == "Soccer" ? "slug" : "id"), leagueName = Text(league, "name");
            if (leagueId == "" && sport == "Soccer")
            {
                // The all-leagues scoreboard only names the league inside the event uid: "s:600~l:700~e:401878737".
                string number = Text(game, "uid").Split('~').FirstOrDefault(part => part.StartsWith("l:", StringComparison.Ordinal)) ?? "";
                var known = ScoreCatalog.SoccerLeagues.FirstOrDefault(l => "l:" + l.Id == number);
                (leagueId, leagueName) = (known.Slug ?? "", known.Name ?? "");
            }
            matches.Add(new($"{sport}:{id}", sport, leagueId, leagueName, start, state, home, away, detail,
                state == "pre" ? "" : Text(status, "summary"),
                sport == "Soccer" && played ? ScoreVoice.Scorer(ScoreVoice.Plays(competition)) : ""));
        }
    }

    private static ScoreSide? Side(string sport, JsonElement side, bool played)
    {
        var team = Field(side, "team");
        string id = Text(team, "id"), name = Text(team, "displayName");
        if (id == "" || name == "") return null;
        // Cricket repeats the abbreviation as the short name, so the full name reads better there.
        string brief = sport == "Soccer" ? Text(team, "shortDisplayName") : "";
        var score = Field(side, "score");
        string text = !played ? "" : score.ValueKind == JsonValueKind.Object ? Text(score, "displayValue") : Text(side, "score");
        var parts = text.Split('(', 2);
        // The winner flag is a real true in football and the text "true" in cricket.
        var winner = Field(side, "winner");
        return new(id, name, brief == "" ? name : brief, Logo(team), parts[0].Trim(),
            parts.Length > 1 ? parts[1].Trim(' ', ')') : "",
            winner.ValueKind == JsonValueKind.True || (winner.ValueKind == JsonValueKind.String && winner.GetString() == "true"));
    }

    // Reads the teams of one league: a football "teams" reply or the team list inside a cricket league scoreboard.
    internal static List<ScoreEntry> ParseTeams(string sport, ReadOnlyMemory<byte> json)
    {
        var entries = new List<ScoreEntry>();
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var league = First(Field(First(Field(root, "sports")), "leagues"));
            var teams = Field(league, "teams");
            if (league.ValueKind != JsonValueKind.Object)
            {
                league = First(Field(root, "leagues"));
                teams = Field(root, "teams");
            }
            string leagueId = Text(league, sport == "Soccer" ? "slug" : "id");
            if (teams.ValueKind != JsonValueKind.Array) return entries;
            foreach (var item in teams.EnumerateArray())
            {
                var team = Field(item, "team");
                if (team.ValueKind != JsonValueKind.Object) team = item;
                string id = Text(team, "id"), name = Text(team, "displayName");
                if (id == "" || name == "") continue;
                entries.Add(new(new("team", sport, id, name, Logo(team), leagueId == "" ? null : leagueId),
                    Text(team, "abbreviation")));
            }
        }
        catch (JsonException)
        {
        }
        return entries;
    }

    // Reads ESPN search results, keeping football and cricket teams and leagues.
    internal static List<ScoreEntry> ParseSearch(ReadOnlyMemory<byte> json)
    {
        var entries = new List<ScoreEntry>();
        try
        {
            using var document = JsonDocument.Parse(json);
            var items = Field(document.RootElement, "items");
            if (items.ValueKind != JsonValueKind.Array) return entries;
            foreach (var item in items.EnumerateArray())
            {
                string? sport = Text(item, "sport") switch { "soccer" => "Soccer", "cricket" => "Cricket", _ => null };
                string kind = Text(item, "type"), name = Text(item, "displayName");
                string slug = Text(item, "defaultLeagueSlug");
                string id = kind == "league" && sport == "Soccer" ? slug : Text(item, "id");
                string? league = kind == "league" ? id : sport == "Soccer" && slug != "" ? slug : null;
                var entry = new ScoreEntry(new(kind, sport ?? "", id, name, Logo(item), league), Text(item, "abbreviation"));
                if (ScoreBoard.Valid(entry.Follow)) entries.Add(entry);
            }
        }
        catch (JsonException)
        {
        }
        return entries;
    }

    private static string? Logo(JsonElement team)
    {
        string logo = Text(team, "logo");
        if (logo == "") logo = Text(First(Field(team, "logos")), "href");
        if (logo.StartsWith("http://", StringComparison.Ordinal)) logo = "https://" + logo[7..];
        return logo == "" ? null : logo;
    }

    internal static JsonElement Field(JsonElement node, string key) =>
        node.ValueKind == JsonValueKind.Object && node.TryGetProperty(key, out var value) ? value : default;

    internal static JsonElement First(JsonElement list) =>
        list.ValueKind == JsonValueKind.Array && list.GetArrayLength() > 0 ? list[0] : default;

    internal static string Text(JsonElement node, string key)
    {
        var value = Field(node, key);
        return value.ValueKind is JsonValueKind.String or JsonValueKind.Number
            ? value.ToString().ReplaceLineEndings(" ").Trim() : "";
    }
}

// Downloads the matches for what the user follows. Today's scores are fetched every time;
// fixtures and results for other days change slowly, so they are kept for half an hour.
internal sealed class ScoreLoader
{
    private const int MostFollows = 40;
    private static readonly TimeSpan Keep = TimeSpan.FromMinutes(30);
    private static readonly TimeZoneInfo Eastern = FindEastern();
    private readonly Dictionary<string, (DateTimeOffset Loaded, List<ScoreMatch> Matches)> kept = [];

    // State and Take trim a reply: "post" keeps the newest results, "pre" the nearest fixtures.
    private sealed record Source(string Sport, string Path, string? State = null, int Take = int.MaxValue);

    internal async Task<ScoreUpdate> LoadAsync(IReadOnlyList<ScoreFollow> following, CancellationToken cancellation)
    {
        var now = DateTimeOffset.UtcNow;
        var follows = following.Where(ScoreBoard.Valid).Take(MostFollows).ToList();
        var today = TodaySources(follows, now);
        var other = OtherDaySources(follows, now);
        foreach (string path in kept.Keys.Except(other.Select(s => s.Path)).ToList()) kept.Remove(path);
        var due = other.Where(s => !kept.TryGetValue(s.Path, out var old) || now - old.Loaded > Keep).ToList();

        var replies = await Task.WhenAll(today.Concat(due).Select(s => ReadAsync(s, cancellation)));
        for (int i = 0; i < due.Count; i++)
            if (replies[today.Count + i] is { } matches) kept[due[i].Path] = (now, matches);

        var merged = new Dictionary<string, ScoreMatch>();
        foreach (var match in kept.Values.SelectMany(k => k.Matches)) merged[match.Id] = match;
        foreach (var match in replies.Take(today.Count).SelectMany(r => r ?? []))
        {
            // The all-leagues scoreboard does not always name the league; keep the name already known.
            if (match.LeagueId == "" && merged.TryGetValue(match.Id, out var known))
                merged[match.Id] = match with { LeagueId = known.LeagueId, League = known.League };
            else merged[match.Id] = match;
        }
        bool failed = today.Count > 0 && replies.Take(today.Count).All(r => r is null);
        return new(merged.Values.ToList(), failed);
    }

    private static async Task<List<ScoreMatch>?> ReadAsync(Source source, CancellationToken cancellation)
    {
        var bytes = await ScoreFeed.GetAsync(ScoreFeed.Site + source.Path, cancellation).ConfigureAwait(false);
        if (bytes is null) return null;
        var matches = ScoreFeed.ParseMatches(source.Sport, bytes).Where(m => source.State is null || m.State == source.State);
        matches = source.State == "post" ? matches.OrderByDescending(m => m.Start) : matches.OrderBy(m => m.Start);
        return matches.Take(source.Take).ToList();
    }

    private static List<Source> TodaySources(List<ScoreFollow> follows, DateTimeOffset now)
    {
        var sources = new List<Source>();
        // ESPN files football under the US Eastern date, so a late game can still sit on yesterday's page.
        foreach (string day in new[] { EspnDay(now.AddHours(-3.5)), EspnDay(now) }.Distinct())
        {
            if (follows.Any(f => f is { Sport: "Soccer", Kind: "team" }))
                sources.Add(new("Soccer", $"soccer/all/scoreboard?dates={day}"));
            foreach (var league in follows.Where(f => f is { Sport: "Soccer", Kind: "league" }))
                sources.Add(new("Soccer", $"soccer/{league.Id}/scoreboard?dates={day}"));
        }
        if (follows.Any(f => f.Sport == "Cricket")) sources.Add(new("Cricket", "cricket/scorepanel"));
        foreach (string league in CricketLeagues(follows)) sources.Add(new("Cricket", $"cricket/{league}/scoreboard"));
        return sources;
    }

    private static List<Source> OtherDaySources(List<ScoreFollow> follows, DateTimeOffset now)
    {
        var sources = new List<Source>();
        foreach (var team in follows.Where(f => f is { Sport: "Soccer", Kind: "team" }))
        {
            sources.Add(new("Soccer", $"soccer/all/teams/{team.Id}/schedule", "post", 3));
            sources.Add(new("Soccer", $"soccer/all/teams/{team.Id}/schedule?fixture=true", "pre", 3));
        }

        // A month of fixtures per followed league, plus the neighbouring month near either end.
        var eastern = TimeZoneInfo.ConvertTime(now, Eastern);
        var months = new List<DateTimeOffset> { eastern };
        if (eastern.Day <= 5) months.Add(eastern.AddMonths(-1));
        if (eastern.Day >= 22) months.Add(eastern.AddMonths(1));
        foreach (var league in follows.Where(f => f is { Sport: "Soccer", Kind: "league" }))
            foreach (var month in months)
                sources.Add(new("Soccer", $"soccer/{league.Id}/scoreboard?dates={Stamp(month, "yyyyMM")}&limit=200"));

        // Cricket: yesterday's results and the fixtures of the next two days.
        if (!follows.Any(f => f.Sport == "Cricket")) return sources;
        var boards = CricketLeagues(follows).Select(league => $"cricket/{league}/scoreboard").Prepend("cricket/scorepanel").ToList();
        foreach (int offset in new[] { -1, 1, 2 })
            foreach (string board in boards)
                sources.Add(new("Cricket", $"{board}?dates={Stamp(now.AddDays(offset), "yyyyMMdd")}", offset < 0 ? "post" : "pre"));
        return sources;
    }

    // Followed cricket leagues, plus the home league of each followed franchise team.
    private static List<string> CricketLeagues(List<ScoreFollow> follows) =>
        follows.Where(f => f.Sport == "Cricket").Select(f => f.Kind == "league" ? f.Id : f.League ?? "")
            .Where(id => id != "" && id.All(char.IsAsciiDigit)).Distinct().ToList();

    private static string EspnDay(DateTimeOffset moment) => Stamp(TimeZoneInfo.ConvertTime(moment, Eastern), "yyyyMMdd");

    private static string Stamp(DateTimeOffset moment, string format) => moment.ToString(format, CultureInfo.InvariantCulture);

    private static TimeZoneInfo FindEastern()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
        }
        catch (Exception error) when (error is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return TimeZoneInfo.CreateCustomTimeZone("Eastern", TimeSpan.FromHours(-5), "Eastern", "Eastern");
        }
    }
}

// Everything that can be searched and followed. Leagues and the main cricket sides are built in;
// league team lists are downloaded the first time the user searches and then kept on disk for a week.
internal sealed class ScoreCatalog
{
    private const int CacheVersion = 1;
    private static readonly string CachePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Melody", "scores-cache.json");
    private readonly List<(ScoreEntry Entry, string Name, string Code)> entries = [];
    private readonly HashSet<string> keys = [];

    private sealed record Cache(int Version, DateTimeOffset Saved, List<ScoreEntry> Entries);

    internal ScoreCatalog() => Add(BuiltIn());

    internal bool Loaded { get; private set; }
    internal int Count => entries.Count;
    internal event Action? Changed;

    internal void Add(IEnumerable<ScoreEntry> more)
    {
        foreach (var entry in more)
            if (ScoreBoard.Valid(entry?.Follow) && keys.Add(ScoreBoard.Key(entry!.Follow)))
                entries.Add((entry, Fold(entry.Follow.Name), Fold(entry.Code ?? "")));
    }

    // Best matches first: exact name, name starting with the text, exact code, a word starting with it, then anywhere.
    internal List<ScoreEntry> Search(string text, string? sport, int limit)
    {
        string query = Fold(text);
        if (query == "") return [];
        string[] words = query.Split(' ');
        return entries.Where(e => sport is null || e.Entry.Follow.Sport == sport)
            .Select(e => (e.Entry, Rank: Rank(e.Name, e.Code, query, words)))
            .Where(found => found.Rank < 9).OrderBy(found => found.Rank).Take(limit).Select(found => found.Entry).ToList();
    }

    private static int Rank(string name, string code, string query, string[] words) =>
        name == query ? 0
        : name.StartsWith(query, StringComparison.Ordinal) ? 1
        : code == query ? 2
        : name.Contains(" " + query, StringComparison.Ordinal) ? 3
        : name.Contains(query, StringComparison.Ordinal) ? 4
        : words.Length > 1 && words.All(word => name.Contains(word, StringComparison.Ordinal)) ? 5 : 9;

    // Lower case, no accents, single spaces: "Atlético  Madrid" becomes "atletico madrid".
    private static string Fold(string text)
    {
        var folded = new StringBuilder();
        foreach (char c in text.Normalize(NormalizationForm.FormD))
        {
            if (char.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsLetterOrDigit(c)) folded.Append(char.ToLowerInvariant(c));
            else if (folded.Length > 0 && folded[^1] != ' ') folded.Append(' ');
        }
        return folded.ToString().Trim();
    }

    // Returns false when too little could be downloaded; calling again retries.
    // The lists arrive a few leagues at a time, best-known leagues first, and Changed is raised after each group.
    internal async Task<bool> LoadAsync(CancellationToken cancellation)
    {
        if (Loaded) return true;
        var teams = await Task.Run(ReadCache);
        if (teams is null)
        {
            var leagues = SoccerLeagues.Select(l => (Sport: "Soccer", Path: $"soccer/{l.Slug}/teams"))
                .Concat(CricketLeagues.Select(l => (Sport: "Cricket", Path: $"cricket/{l.Id}/scoreboard"))).ToList();
            teams = [];
            int missing = 0;
            foreach (var group in leagues.Chunk(12))
            {
                var lists = await Task.WhenAll(group.Select(l => TeamsAsync(l.Sport, l.Path, cancellation)));
                if (cancellation.IsCancellationRequested) return false;
                missing += lists.Count(list => list is null);
                var arrived = lists.SelectMany(list => list ?? []).ToList();
                teams.AddRange(arrived);
                Add(arrived);
                Changed?.Invoke();
            }
            if (missing > leagues.Count / 4) return false;
            await Task.Run(() => WriteCache(teams));
        }
        else
        {
            Add(teams);
            Changed?.Invoke();
        }

        // Today's cricket adds the domestic sides and touring series that have no fixed league list.
        var panel = await ScoreFeed.GetAsync(ScoreFeed.Site + "cricket/scorepanel", cancellation);
        if (panel is not null) Add(FromMatches(ScoreFeed.ParseMatches("Cricket", panel)));
        return Loaded = true;
    }

    private static async Task<List<ScoreEntry>?> TeamsAsync(string sport, string path, CancellationToken cancellation)
    {
        var bytes = await ScoreFeed.GetAsync(ScoreFeed.Site + path, cancellation).ConfigureAwait(false)
            ?? await ScoreFeed.GetAsync(ScoreFeed.Site + path, cancellation).ConfigureAwait(false);
        return bytes is null ? null : ScoreFeed.ParseTeams(sport, bytes);
    }

    internal static List<ScoreEntry> FromMatches(IEnumerable<ScoreMatch> matches)
    {
        var entries = new List<ScoreEntry>();
        foreach (var match in matches)
        {
            string? league = match.LeagueId == "" ? null : match.LeagueId;
            if (league is not null && match.League != "")
                entries.Add(new(new("league", match.Sport, league, match.League, null, league), ""));
            foreach (var side in new[] { match.Home, match.Away })
                entries.Add(new(new("team", match.Sport, side.Id, side.Name, side.Logo, league), ""));
        }
        return entries;
    }

    private static List<ScoreEntry>? ReadCache()
    {
        try
        {
            if (!File.Exists(CachePath)) return null;
            var cache = JsonSerializer.Deserialize<Cache>(File.ReadAllBytes(CachePath));
            return cache is { Version: CacheVersion, Entries: not null } && DateTimeOffset.UtcNow - cache.Saved < TimeSpan.FromDays(7)
                ? cache.Entries : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static void WriteCache(List<ScoreEntry> teams)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CachePath)!);
            File.WriteAllBytes(CachePath + ".tmp",
                JsonSerializer.SerializeToUtf8Bytes(new Cache(CacheVersion, DateTimeOffset.UtcNow, teams)));
            File.Move(CachePath + ".tmp", CachePath, true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }

    // "Football · English Premier League", "Cricket · International", "Football competition" and so on.
    internal static string Describe(ScoreFollow follow)
    {
        string sport = follow.Sport == "Soccer" ? "Football" : "Cricket";
        if (follow.Kind == "league") return $"{sport} competition";
        string? league = follow.Sport == "Soccer"
            ? SoccerLeagues.FirstOrDefault(l => l.Slug == follow.League).Name
            : CricketLeagues.FirstOrDefault(l => l.Id == follow.League).Name;
        if (league is null && follow.Sport == "Cricket" && CricketNations.Any(t => t.Id == follow.Id)) league = "International";
        return league is null ? $"{sport} team" : $"{sport} · {league}";
    }

    private static List<ScoreEntry> BuiltIn()
    {
        var entries = new List<ScoreEntry>();
        foreach (var team in CricketNations)
            entries.Add(new(new("team", "Cricket", team.Id, team.Name, team.Logo ? CricketTeamLogo(team.Id) : null, null), team.Code));
        foreach (var league in SoccerLeagues) entries.Add(new(SoccerLeague(league.Slug), ""));
        foreach (var league in CricketLeagues) entries.Add(new(CricketLeague(league.Id), league.Code));
        foreach (var team in PremierLeagueCricket)
            entries.Add(new(new("team", "Cricket", team.Id, team.Name, CricketTeamLogo(team.Id), "8048"), team.Code));
        return entries;
    }

    private static string CricketTeamLogo(string id) => $"https://a.espncdn.com/i/teamlogos/cricket/500/{id}.png";
    private static string SoccerTeamLogo(string id) => $"https://a.espncdn.com/i/teamlogos/soccer/500/{id}.png";

    private static ScoreFollow SoccerLeague(string slug)
    {
        var league = SoccerLeagues.First(l => l.Slug == slug);
        return new("league", "Soccer", slug, league.Name,
            league.Logo == "" ? null : $"https://a.espncdn.com/i/leaguelogos/soccer/500/{league.Logo}.png", slug);
    }

    private static ScoreFollow CricketLeague(string id)
    {
        var league = CricketLeagues.First(l => l.Id == id);
        return new("league", "Cricket", id, league.Name,
            league.Logo ? $"https://a.espncdn.com/i/leaguelogos/cricket/500/{id}.png" : null, id);
    }

    // Every id below was read from a live ESPN reply; Logo says whether ESPN has a picture for it.
    // Football: slug, ESPN league number (as used in event uids), name, league logo number.
    internal static readonly (string Slug, string Id, string Name, string Logo)[] SoccerLeagues =
    [
        ("eng.1", "700", "English Premier League", "23"),
        ("esp.1", "740", "Spanish LALIGA", "15"),
        ("ger.1", "720", "German Bundesliga", "10"),
        ("ita.1", "730", "Italian Serie A", "12"),
        ("fra.1", "710", "French Ligue 1", "9"),
        ("uefa.champions", "775", "UEFA Champions League", "2"),
        ("uefa.europa", "776", "UEFA Europa League", "2310"),
        ("uefa.europa.conf", "20296", "UEFA Conference League", "20296"),
        ("ned.1", "725", "Dutch Eredivisie", "11"),
        ("por.1", "715", "Portuguese Primeira Liga", "14"),
        ("sco.1", "735", "Scottish Premiership", "45"),
        ("tur.1", "3946", "Turkish Super Lig", "18"),
        ("bel.1", "3901", "Belgian Pro League", "6"),
        ("usa.1", "770", "MLS", "19"),
        ("ksa.1", "21231", "Saudi Pro League", "2488"),
        ("ind.1", "8316", "Indian Super League", "2334"),
        ("bra.1", "630", "Brazilian Serie A", "85"),
        ("arg.1", "745", "Argentine Liga Profesional de Fútbol", "1"),
        ("mex.1", "760", "Mexican Liga BBVA MX", "22"),
        ("aus.1", "3906", "Australian A-League Men", "1308"),
        ("jpn.1", "750", "Japanese J.League", "2199"),
        ("chn.1", "8376", "Chinese Super League", "2350"),
        ("gre.1", "3955", "Greek Super League", "98"),
        ("sui.1", "3944", "Swiss Super League", "17"),
        ("aut.1", "3907", "Austrian Bundesliga", "5"),
        ("den.1", "3913", "Danish Superliga", ""),
        ("swe.1", "3945", "Swedish Allsvenskan", "16"),
        ("nor.1", "3960", "Norwegian Eliteserien", ""),
        ("rus.1", "3939", "Russian Premier League", "106"),
        ("col.1", "650", "Colombian Primera A", "1543"),
        ("chi.1", "640", "Chilean Primera División", "86"),
        ("per.1", "670", "Peruvian Liga 1", "1813"),
        ("ecu.1", "660", "LigaPro Ecuador", "1944"),
        ("uru.1", "680", "Liga AUF Uruguaya", "1592"),
        ("par.1", "3934", "Paraguayan Primera División", "1892"),
        ("rsa.1", "3937", "South African Premiership", ""),
        ("nga.1", "8345", "Nigerian Professional League", ""),
        ("gha.1", "11052", "Ghanaian Premier League", ""),
        ("idn.1", "8339", "Indonesian Super League", "2336"),
        ("tha.1", "8344", "Thai League 1", "2341"),
        ("mys.1", "8340", "Malaysian Super League", "2340"),
        ("wal.1", "3963", "Welsh Premier League", ""),
        ("eng.2", "3914", "English League Championship", "24"),
        ("eng.3", "3915", "English League One", "25"),
        ("eng.4", "3916", "English League Two", "26"),
        ("eng.5", "3917", "English National League", ""),
        ("esp.2", "3921", "Spanish LALIGA 2", "107"),
        ("ger.2", "3927", "German 2. Bundesliga", "97"),
        ("ita.2", "3931", "Italian Serie B", "99"),
        ("fra.2", "3926", "French Ligue 2", "96"),
        ("sco.2", "3940", "Scottish Championship", ""),
        ("bra.2", "4007", "Brazilian Serie B", "2299"),
        ("arg.2", "3903", "Argentine Nacional B", "2294"),
        ("ind.2", "18505", "Indian Football League", ""),
        ("eng.w.1", "8097", "English Women's Super League", "2314"),
        ("usa.nwsl", "8301", "NWSL", "2323"),
        ("uefa.wchampions", "19483", "UEFA Women's Champions League", "2408"),
        ("eng.fa", "3918", "English FA Cup", "40"),
        ("eng.league_cup", "3920", "English Carabao Cup", "41"),
        ("esp.copa_del_rey", "3951", "Spanish Copa del Rey", "80"),
        ("ger.dfb_pokal", "3954", "German Cup", "2061"),
        ("ita.coppa_italia", "3956", "Coppa Italia", "2192"),
        ("conmebol.libertadores", "783", "CONMEBOL Libertadores", "58"),
        ("conmebol.sudamericana", "5454", "CONMEBOL Sudamericana", "1208"),
        ("concacaf.champions", "5699", "Concacaf Champions Cup", "2298"),
        ("concacaf.leagues.cup", "19425", "Leagues Cup", "2410"),
        ("afc.champions", "3902", "AFC Champions League Elite", "2200"),
        ("afc.cup", "2466", "AFC Champions League Two", "2243"),
        ("caf.champions", "2391", "CAF Champions League", "2391"),
        ("fifa.cwc", "5501", "FIFA Club World Cup", "1932"),
        ("fifa.world", "606", "FIFA World Cup", "4"),
        ("uefa.euro", "781", "UEFA European Championship", "74"),
        ("conmebol.america", "780", "Copa América", "83"),
        ("caf.nations", "3908", "Africa Cup of Nations", "76"),
        ("afc.asian.cup", "20219", "AFC Asian Cup", "2243"),
        ("concacaf.gold", "4004", "Concacaf Gold Cup", "59"),
        ("uefa.nations", "2395", "UEFA Nations League", "2395"),
        ("concacaf.nations.league", "19267", "Concacaf Nations League", "2406"),
        ("fifa.worldq.uefa", "786", "FIFA World Cup Qualifying - UEFA", "67"),
        ("fifa.worldq.conmebol", "787", "FIFA World Cup Qualifying - CONMEBOL", "65"),
        ("fifa.worldq.afc", "789", "FIFA World Cup Qualifying - AFC", "62"),
        ("fifa.worldq.caf", "790", "FIFA World Cup Qualifying - CAF", "63"),
        ("fifa.worldq.concacaf", "788", "FIFA World Cup Qualifying - Concacaf", "64"),
        ("afc.cupq", "5662", "AFC Asian Cup Qualifiers", "2246"),
        ("afc.saff.championship", "18914", "SAFF Championship", ""),
        ("fifa.friendly", "3922", "International Friendly", "53"),
        ("fifa.wwc", "795", "FIFA Women's World Cup", "60"),
        ("uefa.weuro", "17915", "UEFA Women's European Championship", "2381"),
        ("afc.w.asian.cup", "23537", "AFC Women's Asian Cup", ""),
        ("fifa.olympics", "3924", "Men's Olympic Soccer Tournament", "71")
    ];

    // Cricket competitions: ESPN league id, name, short code. ESPN lists the teams inside each league scoreboard.
    internal static readonly (string Id, string Name, string Code, bool Logo)[] CricketLeagues =
    [
        ("8048", "Indian Premier League", "IPL", true),
        ("8044", "Big Bash League", "BBL", true),
        ("8679", "Pakistan Super League", "PSL", false),
        ("8623", "Caribbean Premier League", "CPL", true),
        ("21275", "SA20", "SA20", false),
        ("19601", "The Hundred Men's Competition", "The Hundred", false),
        ("21376", "The Hundred Women's Competition", "The Hundred", false),
        ("20921", "International League T20", "ILT20", false),
        ("21266", "Major League Cricket", "MLC", false),
        ("19943", "Lanka Premier League", "LPL", false),
        ("8653", "Bangladesh Premier League", "BPL", false),
        ("23081", "Nepal Premier League", "NPL", false),
        ("21282", "Women's Premier League", "WPL", false),
        ("21284", "Women's Big Bash League", "WBBL", false),
        ("18746", "Global T20 Canada", "GT20", true),
        ("18522", "Abu Dhabi T10", "T10", false),
        ("8039", "World Cup", "CWC", false),
        ("8604", "ICC Men's T20 World Cup", "T20 World Cup", false),
        ("8037", "ICC Champions Trophy", "Champions Trophy", false),
        ("19430", "ICC World Test Championship", "WTC", false),
        ("20957", "Men's T20 Asia Cup", "Asia Cup", false),
        ("22545", "Asia Cup (ODI)", "Asia Cup", false),
        ("8584", "Women's World Cup", "WWC", true),
        ("8634", "ICC Women's T20 World Cup", "Women's T20 World Cup", false),
        ("8659", "Women's Twenty20 Asia Cup", "Women's Asia Cup", false),
        ("8368", "Under-19s World Cup", "U19 World Cup", false),
        ("19439", "ICC Men's Cricket World Cup League 2", "CWC League 2", false),
        ("8715", "County Championship", "", false),
        ("8050", "Ranji Trophy", "", false),
        ("8890", "Vijay Hazare Trophy", "", false),
        ("8661", "Syed Mushtaq Ali Trophy", "SMAT", false),
        ("8630", "Duleep Trophy", "", false),
        ("8043", "Sheffield Shield", "", true),
        ("8654", "New Zealand Domestic Twenty20", "Super Smash", false)
    ];

    // International cricket sides: ESPN team id, name, code.
    private static readonly (string Id, string Name, string Code, bool Logo)[] CricketNations =
    [
        ("6", "India", "IND", true),
        ("2", "Australia", "AUS", true),
        ("1", "England", "ENG", true),
        ("7", "Pakistan", "PAK", true),
        ("3", "South Africa", "SA", true),
        ("5", "New Zealand", "NZ", true),
        ("8", "Sri Lanka", "SL", true),
        ("25", "Bangladesh", "BAN", true),
        ("4", "West Indies", "WI", true),
        ("40", "Afghanistan", "AFG", true),
        ("29", "Ireland", "IRE", true),
        ("9", "Zimbabwe", "ZIM", true),
        ("33", "Nepal", "NEP", true),
        ("15", "Netherlands", "NED", true),
        ("30", "Scotland", "SCOT", true),
        ("27", "United Arab Emirates", "UAE", true),
        ("37", "Oman", "OMA", true),
        ("28", "Namibia", "NAM", true),
        ("11", "United States of America", "USA", true),
        ("17", "Canada", "CAN", true),
        ("20", "Papua New Guinea", "PNG", true),
        ("19", "Hong Kong", "HKG", true),
        ("35", "Uganda", "UGA", true),
        ("26", "Kenya", "KENYA", true),
        ("31", "Italy", "ITA", true),
        ("218211", "Jersey", "JER", true),
        ("16", "Malaysia", "MAS", true),
        ("136", "Qatar", "QAT", true),
        ("38", "Kuwait", "KUW", true),
        ("57", "Bahrain", "BHR", true),
        ("23", "Singapore", "SGP", true),
        ("103", "Saudi Arabia", "KSA", true),
        ("12", "Bermuda", "BER", true),
        ("32", "Japan", "JPN", true),
        ("156", "Thailand", "THA", true),
        ("160", "Tanzania", "TAN", true),
        ("36", "Germany", "GER", true),
        ("1812", "India Women", "IND-W", true),
        ("238", "Australia Women", "AUS-W", true),
        ("975", "England Women", "ENG-W", true),
        ("2971", "Pakistan Women", "PAK-W", true),
        ("3328", "South Africa Women", "SA-W", true),
        ("2563", "New Zealand Women", "NZ-W", true),
        ("3621", "Sri Lanka Women", "SL-W", true),
        ("299037", "Bangladesh Women", "BAN-W", true),
        ("3816", "West Indies Women", "WI-W", true),
        ("2234", "Ireland Women", "IRE-W", false),
        ("299043", "Nepal Women", "NEP-W", false),
        ("299041", "Thailand Women", "THA-W", true),
        ("3454", "Scotland Women", "SCO-W", false),
        ("1781", "India A", "IND-A", true),
        ("1803", "India Under-19s", "IND19", true),
        ("2320", "Nepal Under-19s", "NEP19", false)
    ];

    // The IPL is the one league whose scoreboard lists no teams outside its season, so they are built in.
    private static readonly (string Id, string Name, string Code)[] PremierLeagueCricket =
    [
        ("335974", "Chennai Super Kings", "CSK"),
        ("335978", "Mumbai Indians", "MI"),
        ("335970", "Royal Challengers Bengaluru", "RCB"),
        ("335971", "Kolkata Knight Riders", "KKR"),
        ("628333", "Sunrisers Hyderabad", "SRH"),
        ("335977", "Rajasthan Royals", "RR"),
        ("335975", "Delhi Capitals", "DC"),
        ("335973", "Punjab Kings", "PBKS"),
        ("1298768", "Lucknow Super Giants", "LSG"),
        ("1298769", "Gujarat Titans", "GT")
    ];

    // Shown as suggestions while nothing is followed.
    internal static readonly ScoreFollow[] Popular =
    [
        SoccerLeague("eng.1"),
        SoccerLeague("uefa.champions"),
        new("team", "Soccer", "86", "Real Madrid", SoccerTeamLogo("86"), "esp.1"),
        new("team", "Soccer", "83", "Barcelona", SoccerTeamLogo("83"), "esp.1"),
        new("team", "Soccer", "359", "Arsenal", SoccerTeamLogo("359"), "eng.1"),
        new("team", "Soccer", "360", "Manchester United", SoccerTeamLogo("360"), "eng.1"),
        new("team", "Soccer", "364", "Liverpool", SoccerTeamLogo("364"), "eng.1"),
        new("team", "Cricket", "6", "India", CricketTeamLogo("6"), null),
        new("team", "Cricket", "33", "Nepal", CricketTeamLogo("33"), null),
        new("team", "Cricket", "2", "Australia", CricketTeamLogo("2"), null),
        CricketLeague("8048"),
        CricketLeague("8044")
    ];
}
