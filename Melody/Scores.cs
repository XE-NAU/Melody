using System.Globalization;
using System.Net.Http;
using System.Text.Json;

namespace Melody;

internal sealed class ScorePreferences
{
    public bool Enabled { get; set; }
    public bool Cricket { get; set; } = true;
    public bool Soccer { get; set; } = true;
    public Dictionary<string, string> CricketTeams { get; set; } = [];
    public Dictionary<string, string> SoccerTeams { get; set; } = [];
}

internal sealed record ScoreTeam(string Id, string Name, string Code, string Score);

internal sealed record ScoreMatch(string Id, string Sport, DateTimeOffset Start, string State,
    ScoreTeam Home, ScoreTeam Away, string Status, string Summary)
{
    public bool Matches(Dictionary<string, string> teams) =>
        teams.Count == 0 || teams.ContainsKey(Home.Id) || teams.ContainsKey(Away.Id);

    public string Card
    {
        get
        {
            string sides = State == "pre" || (Home.Score == "" && Away.Score == "")
                ? $"{Home.Code} v {Away.Code}"
                : Sport == "Soccer"
                    ? $"{Home.Code} {Home.Score}–{Away.Score} {Away.Code}"
                    : $"{Home.Code} {Home.Score}".TrimEnd() + " · " + $"{Away.Code} {Away.Score}".TrimEnd();
            return $"{sides}\n{Sport} · {Status}";
        }
    }
}

internal static class ScoreFeed
{
    private static readonly HttpClient Client = new()
    {
        BaseAddress = new Uri("https://site.api.espn.com/apis/site/v2/sports/"),
        Timeout = TimeSpan.FromSeconds(15),
        MaxResponseContentBufferSize = 8 * 1024 * 1024
    };

    public static async Task<List<ScoreMatch>?> FetchAsync(string sport, CancellationToken cancellation)
    {
        string path = sport == "Cricket" ? "cricket/scorepanel" : "soccer/all/scoreboard";
        try
        {
            var bytes = await Client.GetByteArrayAsync(path, cancellation).ConfigureAwait(false);
            return Parse(sport, bytes);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException)
        {
            return null;
        }
    }

    internal static List<ScoreMatch> Parse(string sport, ReadOnlyMemory<byte> bytes)
    {
        using var document = JsonDocument.Parse(bytes);
        var root = document.RootElement;
        var matches = new List<ScoreMatch>();
        if (sport == "Cricket")
        {
            var series = Field(root, "scores");
            if (series.ValueKind != JsonValueKind.Array) throw new JsonException();
            foreach (var league in series.EnumerateArray()) ReadEvents(league);
        }
        else ReadEvents(root);
        return matches.DistinctBy(m => m.Id).ToList();

        void ReadEvents(JsonElement league)
        {
            var events = Field(league, "events");
            if (events.ValueKind != JsonValueKind.Array) throw new JsonException();
            foreach (var game in events.EnumerateArray())
            {
                var competitions = Field(game, "competitions");
                if (competitions.ValueKind != JsonValueKind.Array || competitions.GetArrayLength() == 0) continue;
                var sides = Field(competitions[0], "competitors");
                if (sides.ValueKind != JsonValueKind.Array || sides.GetArrayLength() != 2) continue;
                var home = Team(sides[0]);
                var away = Team(sides[1]);
                string id = Text(game, "id");
                if (id == "" || home is null || away is null ||
                    !DateTimeOffset.TryParse(Text(game, "date"), CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal, out var start)) continue;

                var status = Field(game, "status");
                var type = Field(status, "type");
                string state = Text(type, "state");
                string detail = Text(type, "shortDetail");
                string label = state switch
                {
                    "pre" when detail is "" or "Scheduled" => start.ToLocalTime().ToString("d MMM · HH:mm"),
                    "in" when detail is not ("" or "Live") => $"Live · {detail}",
                    "in" => "Live",
                    "post" when detail == "" => "Final",
                    _ => detail == "" ? "Pending" : detail
                };
                matches.Add(new($"{sport}:{id}", sport, start, state, home, away, label,
                    state == "pre" ? "" : Text(status, "summary")));
            }
        }
    }

    private static ScoreTeam? Team(JsonElement side)
    {
        var team = Field(side, "team");
        string id = Text(team, "id");
        string name = Text(team, "displayName");
        if (id == "" || name == "") return null;
        string code = Text(team, "abbreviation");
        if (code == "") code = name;
        // Keep runs and wickets but omit the parenthesized overs and target on the widget.
        string score = Text(side, "score").Split('(', 2)[0].Trim();
        return new(id, name, code, score);
    }

    private static JsonElement Field(JsonElement node, string key) =>
        node.ValueKind == JsonValueKind.Object && node.TryGetProperty(key, out var value) ? value : default;

    private static string Text(JsonElement node, string key)
    {
        var value = Field(node, key);
        return value.ValueKind is JsonValueKind.String or JsonValueKind.Number
            ? value.ToString().ReplaceLineEndings(" ").Trim() : "";
    }
}
