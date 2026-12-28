using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Melody;

// One cricket delivery, reduced to the facts worth saying. Play is ESPN's label for it:
// "no run", "run", "four", "six", "wide", "no ball", "bye", "leg bye" or "out".
internal sealed record ScoreBall
{
    public long Sequence { get; init; }             // grows with every delivery of the match
    public int Innings { get; init; }
    public string Play { get; init; } = "";
    public int Runs { get; init; }                  // runs added by this delivery
    public string Bowler { get; init; } = "";
    public string Batter { get; init; } = "";       // on strike for this delivery
    public int BatterRuns { get; init; }
    public int BatterBalls { get; init; }
    public int BatterFours { get; init; }
    public int BatterSixes { get; init; }
    public string Partner { get; init; } = "";
    public int PartnerRuns { get; init; }
    public int PartnerBalls { get; init; }
    public int PartnerFours { get; init; }
    public int PartnerSixes { get; init; }
    public string BowlerOvers { get; init; } = "";  // the bowler's figures after this delivery
    public int BowlerMaidens { get; init; }
    public int BowlerRuns { get; init; }
    public int BowlerWickets { get; init; }
    public double RunRate { get; init; }            // of the innings so far
    public string Team { get; init; } = "";         // the batting side
    public int Total { get; init; }                 // innings score after this delivery
    public int Wickets { get; init; }
    public string Overs { get; init; } = "";        // "12.3"
    public int Over { get; init; }                  // the over this delivery belongs to, counted from 1
    public bool OverDone { get; init; }
    public string Out { get; init; } = "";          // "caught", "bowled", "leg before wicket", "run out", ... or empty
    public string OutBatter { get; init; } = "";
    public string Fielder { get; init; } = "";
    public bool Keeper { get; init; }               // the fielder is the wicketkeeper
    public int Target { get; init; }                // 0 unless the side is chasing
    public int BallsLeft { get; init; }
    public int Lead { get; init; }                  // runs ahead in a match of two innings each; negative when behind
    public string Card { get; init; } = "";         // "Paudel 34* (21) · Airee 12 (9) · Bumrah 2-18 (3.2)"
}

// A football incident worth mentioning. Kind is "goal", "penalty", "own goal" or "red card"; Team gets the goal or the card.
internal sealed record ScorePlay(string Kind, string Minute, string Player, string Short, string Team);

// A football match at one moment. Phase is ESPN's status name, such as "STATUS_FIRST_HALF" or "STATUS_HALFTIME".
internal sealed record ScoreGame(string State, string Phase, string Clock, string Home, int HomeGoals,
    string Away, int AwayGoals, List<ScorePlay> Plays);

// What to say. Every sentence is put together here from names and numbers; ESPN's written commentary is never read.
// Nothing in this class touches the network or the speakers, so it can be checked with saved replies.
internal static class ScoreVoice
{
    private static readonly string[] GoalWords =
        ["nil", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten"];

    // Commentary follows a few live matches at a time, the followed teams before the followed leagues.
    internal static List<ScoreMatch> Covered(IReadOnlyList<ScoreMatch> followed, IReadOnlyList<ScoreFollow> following)
    {
        var live = followed.Where(match => match.Live)
            .OrderBy(match => following.Any(follow => follow.Kind == "team" && match.Involves(follow)) ? 0 : 1).ToList();
        return live.Where(match => match.Sport == "Cricket").Take(2)
            .Concat(live.Where(match => match.Sport == "Soccer").Take(4)).ToList();
    }

    // Cricket

    // Reads one page of ESPN's ball-by-ball feed. Pages is the number of pages the feed has; the newest balls are on the last.
    internal static (List<ScoreBall> Balls, int Pages) ParseBalls(ReadOnlyMemory<byte> json)
    {
        var balls = new List<ScoreBall>();
        int pages = 0;
        try
        {
            using var document = JsonDocument.Parse(json);
            var feed = ScoreFeed.Field(document.RootElement, "commentary");
            pages = (int)Number(feed, "pageCount");
            var items = ScoreFeed.Field(feed, "items");
            if (items.ValueKind != JsonValueKind.Array) return (balls, pages);
            foreach (var item in items.EnumerateArray())
            {
                long sequence = (long)Number(item, "sequence");
                string play = ScoreFeed.Text(ScoreFeed.Field(item, "playType"), "description").ToLowerInvariant();
                if (sequence <= 0 || play == "") continue;
                var innings = ScoreFeed.Field(item, "innings");
                var over = ScoreFeed.Field(item, "over");
                var batter = ScoreFeed.Field(item, "batsman");
                var partner = ScoreFeed.Field(item, "otherBatsman");
                var bowler = ScoreFeed.Field(item, "bowler");
                var dismissal = ScoreFeed.Field(item, "dismissal");
                bool isOut = ScoreFeed.Field(dismissal, "dismissal").ValueKind == JsonValueKind.True;
                var fielder = ScoreFeed.Field(dismissal, "fielder");

                var ball = new ScoreBall
                {
                    Sequence = sequence,
                    Innings = (int)Number(item, "period"),
                    Play = play,
                    Runs = (int)Number(item, "scoreValue"),
                    Bowler = Player(bowler),
                    Batter = Player(batter),
                    BatterRuns = (int)Number(batter, "totalRuns"),
                    BatterBalls = (int)Number(batter, "faced"),
                    BatterFours = (int)Number(batter, "fours"),
                    BatterSixes = (int)Number(batter, "sixes"),
                    Partner = Player(partner),
                    PartnerRuns = (int)Number(partner, "totalRuns"),
                    PartnerBalls = (int)Number(partner, "faced"),
                    PartnerFours = (int)Number(partner, "fours"),
                    PartnerSixes = (int)Number(partner, "sixes"),
                    BowlerOvers = Overs(Number(bowler, "overs")),
                    BowlerMaidens = (int)Number(bowler, "maidens"),
                    BowlerRuns = (int)Number(bowler, "conceded"),
                    BowlerWickets = (int)Number(bowler, "wickets"),
                    RunRate = Number(innings, "runRate"),
                    Team = ScoreFeed.Text(ScoreFeed.Field(item, "team"), "displayName"),
                    Total = (int)Number(innings, "runs"),
                    Wickets = (int)Number(innings, "wickets"),
                    Overs = Overs(Number(over, "overs")),
                    Over = (int)Number(over, "number"),
                    OverDone = ScoreFeed.Field(over, "complete").ValueKind == JsonValueKind.True,
                    Out = isOut ? ScoreFeed.Text(dismissal, "type").ToLowerInvariant() : "",
                    OutBatter = isOut ? Player(ScoreFeed.Field(dismissal, "batsman")) : "",
                    Fielder = isOut ? Player(fielder) : "",
                    Keeper = isOut && ScoreFeed.Field(fielder, "isKeeper").ValueKind == JsonValueKind.True,
                    Target = (int)Number(innings, "target"),
                    BallsLeft = (int)Number(innings, "remainingBalls"),
                    Lead = (int)(Number(innings, "leadBy") - Number(innings, "trailBy"))
                };
                // Between the deliveries the feed carries notes without players or an over; they are not balls.
                if (ball.Over == 0 && ball.Batter == "" && ball.Bowler == "") continue;
                // ESPN sometimes closes an innings with a wicket it labels "not out"; then only the fact of the wicket is said.
                if (isOut && ball.Out is "" or "not out") ball = ball with { Out = "out", OutBatter = "", Fielder = "" };

                var card = new List<string>();
                if (ball.Batter != "" && (!isOut || ball.OutBatter != ball.Batter))
                    card.Add($"{ball.Batter} {ball.BatterRuns}* ({Number(batter, "faced")})");
                if (ball.Partner != "" && (!isOut || ball.OutBatter != ball.Partner))
                    card.Add($"{ball.Partner} {ball.PartnerRuns} ({Number(partner, "faced")})");
                if (ball.Bowler != "")
                    card.Add($"{ball.Bowler} {Number(bowler, "wickets")}-{Number(bowler, "conceded")} ({Overs(Number(bowler, "overs"))})");
                balls.Add(ball with { Card = string.Join(" · ", card) });
            }
        }
        catch (JsonException)
        {
        }
        return (balls.OrderBy(ball => ball.Sequence).ToList(), pages);
    }

    // The deliveries bowled since the last one heard, oldest first. When many arrive together only the newest few
    // are kept so speech cannot fall behind, but a wicket among the older ones is still worth saying.
    internal static List<ScoreBall> NewBalls(IEnumerable<ScoreBall> balls, ScoreBall? last, int most = 3)
    {
        var fresh = balls.Where(ball => last is null || ball.Sequence > last.Sequence).DistinctBy(ball => ball.Sequence)
            .OrderBy(ball => ball.Sequence).ToList();
        int skipped = Math.Max(0, fresh.Count - most);
        return fresh.Where((ball, position) => position >= skipped || ball.Out != "").ToList();
    }

    // "Bumrah to Paudel, 1 run." A wicket adds how and the score; the last ball of an over adds the score.
    internal static string Ball(ScoreBall ball)
    {
        string what = ball.Play switch
        {
            "no run" => "no run",
            "run" => Count(ball.Runs, "run"),
            "four" => "four",
            "six" => "six",
            "wide" => ball.Runs > 1 ? $"{ball.Runs} wides" : "wide",
            "no ball" => ball.Runs > 1 ? $"no ball, {ball.Runs} runs in all" : "no ball",
            "bye" => Count(ball.Runs, "bye"),
            "leg bye" => Count(ball.Runs, "leg bye"),
            "out" => "",
            _ => ball.Play
        };
        string between = ball.Bowler != "" && ball.Batter != "" ? $"{ball.Bowler} to {ball.Batter}, " : "";
        var parts = new List<string>();
        if (ball.Out == "") parts.Add(Sentence(between + what));
        else
        {
            parts.Add(Sentence(between + (what == "" || ball.Runs == 0 ? "out!" : $"{what} and out!")));
            if (ball.Out != "out") parts.Add(Sentence(HowOut(ball)));
        }
        if (ball.OverDone) parts.Add($"End of over {ball.Over}.");
        if (ball.Out != "" || ball.OverDone) parts.Add(Sentence(Score(ball) + (ball.OverDone ? Chase(ball) : "")));
        return string.Join(" ", parts);
    }

    private static string HowOut(ScoreBall ball)
    {
        string how = ball.Out switch
        {
            "caught" when ball.Fielder != "" && ball.Fielder == ball.Bowler => "caught and bowled",
            "caught" when ball.Keeper => ball.Fielder == "" ? "caught behind" : $"caught behind by {ball.Fielder}",
            "caught" => ball.Fielder == "" ? "caught" : $"caught by {ball.Fielder}",
            "leg before wicket" or "lbw" => "L B W",
            "stumped" or "run out" => ball.Fielder == "" ? ball.Out : $"{ball.Out} by {ball.Fielder}",
            _ => ball.Out
        };
        return ball.OutBatter == "" || ball.OutBatter == ball.Batter
            ? $"{how} for {ball.BatterRuns}" : $"{ball.OutBatter} is {how}";
    }

    // "Nepal 86 for 2", or "Nepal all out for 143".
    private static string Score(ScoreBall ball) => ball.Wickets >= 10
        ? $"{Name(ball.Team)} all out for {ball.Total}" : $"{Name(ball.Team)} {ball.Total} for {ball.Wickets}";

    // What the batting side still needs in a chase, or how far ahead or behind it is in a longer match.
    private static string Chase(ScoreBall ball) =>
        ball.Target > ball.Total && ball.Wickets < 10
            ? ball.BallsLeft > 0 ? $", needing {ball.Target - ball.Total} from {Count(ball.BallsLeft, "ball")}"
                : $", needing {ball.Target - ball.Total} more"
        : ball.Target > 0 || ball.Lead == 0 ? ""
        : ball.Lead > 0 ? $", leading by {ball.Lead}" : $", trailing by {-ball.Lead}";

    // Said before the first ball of a new innings.
    internal static string NewInnings(ScoreBall ball) =>
        $"New innings. {Name(ball.Team)} batting{(ball.Target > 0 ? $", chasing {ball.Target}" : "")}.";

    // The one sentence said when commentary starts on a match that is already under way.
    internal static string CricketNow(ScoreMatch match, ScoreBall? ball)
    {
        string interval = match.Detail == "" ? "" : match.Detail + ": ";
        if (ball is null) return $"{interval}{Name(match.Home.Name)} against {Name(match.Away.Name)} is under way.";
        string score = ball.Wickets >= 10 ? $"{Name(ball.Team)} are all out for {ball.Total}"
            : $"{Name(ball.Team)} are {ball.Total} for {ball.Wickets} after {ball.Overs} overs";
        string chase = ball.Target > ball.Total ? $", chasing {ball.Target}" : "";
        string crease = ball.Out != "" || ball.Batter == "" ? ""
            : ball.Partner == "" ? $", with {ball.Batter} on {ball.BatterRuns}"
            : $", with {ball.Batter} on {ball.BatterRuns} and {ball.Partner} on {ball.PartnerRuns}";
        return $"{interval}{score}{chase}{crease}.";
    }

    // A break in play as ESPN names it: "Stumps. New Zealand 150 for 3."
    internal static string Interval(ScoreMatch match, ScoreBall? ball) =>
        Sentence(match.Detail) + (ball is null ? "" : " " + Sentence(Score(ball)));

    // Said once when a match that was being covered has finished.
    internal static string Result(ScoreMatch match)
    {
        if (match.Sport == "Soccer")
            return $"Full time. {Name(match.Home.Name)} {Goals(match.Home.Score)}, {Name(match.Away.Name)} {Goals(match.Away.Score)}.";
        var winner = match.Home.Winner ? match.Home : match.Away.Winner ? match.Away : null;
        var margin = Regex.Match(match.Summary, @"won by (\d+) (run|wkt|wicket)", RegexOptions.IgnoreCase);
        if (winner is not null && margin.Success)
        {
            int amount = int.Parse(margin.Groups[1].Value, CultureInfo.InvariantCulture);
            string unit = margin.Groups[2].Value.StartsWith('r') ? "run" : "wicket";
            return $"{Name(winner.Name)} won by {Count(amount, unit)}.";
        }
        string summary = Regex.Replace(match.Summary, @"\([^)]*\)", "").Replace("wkts", "wickets").Replace("wkt", "wicket").Trim();
        return summary == "" ? $"{Name(match.Home.Name)} against {Name(match.Away.Name)} has finished." : Sentence(summary);
    }

    // Football

    // Reads ESPN's reply for a single football match (soccer/all/scoreboard/{id}).
    internal static ScoreGame? ParseGame(ReadOnlyMemory<byte> json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var competition = ScoreFeed.First(ScoreFeed.Field(document.RootElement, "competitions"));
            var sides = ScoreFeed.Field(competition, "competitors");
            if (sides.ValueKind != JsonValueKind.Array || sides.GetArrayLength() != 2) return null;
            var status = ScoreFeed.Field(document.RootElement, "status");
            if (status.ValueKind != JsonValueKind.Object) status = ScoreFeed.Field(competition, "status");
            var type = ScoreFeed.Field(status, "type");
            string state = ScoreFeed.Text(type, "state");
            if (state is not ("pre" or "in" or "post")) return null;

            var home = sides[0];
            var away = sides[1];
            if (ScoreFeed.Text(away, "homeAway") == "home") (home, away) = (away, home);
            var homeTeam = ScoreFeed.Field(home, "team");
            var awayTeam = ScoreFeed.Field(away, "team");
            string homeName = ScoreFeed.Text(homeTeam, "displayName"), awayName = ScoreFeed.Text(awayTeam, "displayName");
            string homeId = ScoreFeed.Text(homeTeam, "id");
            var plays = Plays(competition).Select(play => play with { Team = play.Team == homeId ? homeName : awayName }).ToList();
            // ESPN updates the score and the list of scorers separately, in either order, so a goal counts as soon as either shows it.
            int Scored(JsonElement side, string name) =>
                Math.Max(Whole(ScoreFeed.Text(side, "score")), plays.Count(play => play.Kind != "red card" && play.Team == name));
            return new(state, ScoreFeed.Text(type, "name"), ScoreFeed.Text(status, "displayClock"),
                homeName, Scored(home, homeName), awayName, Scored(away, awayName), plays);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // The goals and red cards listed for a match on a scoreboard. Team is the id of the side that gets the goal or card.
    internal static List<ScorePlay> Plays(JsonElement competition)
    {
        var plays = new List<ScorePlay>();
        var details = ScoreFeed.Field(competition, "details");
        if (details.ValueKind != JsonValueKind.Array) return plays;
        foreach (var detail in details.EnumerateArray())
        {
            bool Has(string flag) => ScoreFeed.Field(detail, flag).ValueKind == JsonValueKind.True;
            if (Has("shootout")) continue;
            string kind = Has("redCard") ? "red card" : !Has("scoringPlay") ? "" : Has("ownGoal") ? "own goal"
                : Has("penaltyKick") ? "penalty" : "goal";
            if (kind == "") continue;
            var player = ScoreFeed.First(ScoreFeed.Field(detail, "athletesInvolved"));
            string name = ScoreFeed.Text(player, "displayName"), brief = ScoreFeed.Text(player, "shortName");
            plays.Add(new(kind, ScoreFeed.Text(ScoreFeed.Field(detail, "clock"), "displayValue"), name,
                brief == "" ? name : brief, ScoreFeed.Text(ScoreFeed.Field(detail, "team"), "id")));
        }
        return plays;
    }

    // The last goal as a short line for the widget card: "N. Jackson 16'".
    internal static string Scorer(List<ScorePlay> plays)
    {
        var goal = plays.LastOrDefault(play => play.Kind != "red card");
        if (goal is null) return "";
        string mark = goal.Kind == "own goal" ? " (og)" : goal.Kind == "penalty" ? " (pen)" : "";
        return $"{goal.Short} {goal.Minute}{mark}".Trim();
    }

    // What has happened between two looks at a football match. With no earlier look it gives one sentence on where the match stands.
    internal static List<string> Football(ScoreGame? before, ScoreGame now)
    {
        var lines = new List<string>();
        if (now.State == "pre") return lines;
        string score = $"{Name(now.Home)} {Goals(now.HomeGoals)}, {Name(now.Away)} {Goals(now.AwayGoals)}.";
        bool halfTime = now.Phase.Contains("HALFTIME", StringComparison.OrdinalIgnoreCase);
        if (before is null || before.State == "pre")
        {
            int minutes = Whole(now.Clock);
            lines.Add(now.State == "post" ? $"Full time. {score}"
                : halfTime ? $"Half time: {score}"
                : minutes < 3 && now.HomeGoals + now.AwayGoals == 0 ? $"Kick-off: {Name(now.Home)} against {Name(now.Away)}."
                : $"{Count(minutes, "minute")} played: {score}");
            return lines;
        }

        // ESPN usually changes the score first and names the scorer up to a minute later. A goal is announced as soon
        // as the score moves; when its scorer arrives, only the name is added.
        var heard = before.Plays.ToHashSet();
        int owed = Unnamed(before), named = 0;
        string? last = null;
        foreach (var play in now.Plays.Where(play => !heard.Contains(play)))
        {
            bool late = play.Kind != "red card" && owed > 0;
            if (late) owed--;
            else if (play.Kind != "red card") named++;
            lines.Add(Incident(play, late));
            if (play.Kind != "red card" && !late) last = lines[^1];
        }
        int rise = now.HomeGoals + now.AwayGoals - before.HomeGoals - before.AwayGoals;
        if (last is not null) lines[lines.LastIndexOf(last)] += " " + score;
        if (rise > named)
        {
            bool home = now.HomeGoals > before.HomeGoals, away = now.AwayGoals > before.AwayGoals;
            lines.Add(home == away ? $"Goal! {score}" : $"Goal for {Name(home ? now.Home : now.Away)}! {score}");
        }
        else if (rise < 0) lines.Add($"A goal has been ruled out. {score}");

        if (halfTime && !before.Phase.Contains("HALFTIME", StringComparison.OrdinalIgnoreCase)) lines.Add($"Half time. {score}");
        if (now.State == "post" && before.State != "post") lines.Add($"Full time. {score}");
        return lines;
    }

    // Goals in the score that no listed scorer accounts for yet.
    private static int Unnamed(ScoreGame game) =>
        Math.Max(0, game.HomeGoals + game.AwayGoals - game.Plays.Count(play => play.Kind != "red card"));

    // One goal or red card as a sentence. A late goal is one already announced from the score, so only its scorer is added.
    private static string Incident(ScorePlay play, bool late)
    {
        string when = play.Minute == "" ? "" : play.Minute.Contains('+') ? " in added time" : $" in the {Ordinal(Whole(play.Minute))} minute";
        string team = Name(play.Team), who = play.Player == "" ? "A player" : play.Player;
        return play.Kind switch
        {
            "red card" => $"Red card for {who}{(team == "" ? "" : " of " + team)}{when}.",
            "own goal" when late => $"It was an own goal by {who}{when}.",
            "penalty" when late => $"{who} scored it from the penalty spot{when}.",
            _ when late => $"{who} scored it{when}.",
            "own goal" => $"Own goal by {who}{when}{(team == "" ? "" : ", a goal for " + team)}.",
            "penalty" => $"Goal{(team == "" ? "" : " for " + team)}! {who} scores from the penalty spot{when}.",
            _ => $"Goal{(team == "" ? "" : " for " + team)}! {who} scores{when}."
        };
    }

    // Wording

    // The name people say: "Kathmandu Gorkhas (NPL)" becomes "Kathmandu Gorkhas", "Melbourne City FC" drops its "FC",
    // and "Brighton & Hove Albion" gets its "and".
    internal static string Name(string team)
    {
        string plain = Regex.Replace(team, @"\s*\([^)]*\)", "").Replace("&", "and").Trim();
        string spoken = Regex.Replace(plain, @"^(AFC|FC|CF|SC)\s+|\s+(AFC|FC|CF|SC)$", "").Trim();
        return spoken == "" ? plain : spoken;
    }

    // Football scores as they are read out: "nil", "one", "two".
    private static string Goals(int goals) => goals >= 0 && goals < GoalWords.Length ? GoalWords[goals] : goals.ToString(CultureInfo.InvariantCulture);
    private static string Goals(string goals) => Goals(Whole(goals));

    private static string Count(long amount, string thing) => amount == 1 ? $"1 {thing}" : $"{amount} {thing}s";

    private static string Ordinal(int number)
    {
        string ending = (number % 100) is 11 or 12 or 13 ? "th" : (number % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" };
        return number + ending;
    }

    private static string Sentence(string text)
    {
        text = text.Trim();
        if (text == "") return "";
        text = char.ToUpperInvariant(text[0]) + text[1..];
        return text[^1] is '.' or '!' or '?' ? text : text + ".";
    }

    // The digits at the start of a text: 67 from "67'", 90 from "90'+4'", 0 when there are none.
    private static int Whole(string text)
    {
        string digits = new(text.TakeWhile(char.IsAsciiDigit).ToArray());
        return int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out int value) ? value : 0;
    }

    private static string Player(JsonElement person)
    {
        var athlete = ScoreFeed.Field(person, "athlete");
        string name = ScoreFeed.Text(athlete, "shortName");
        return name != "" ? name : ScoreFeed.Text(athlete, "displayName");
    }

    internal static double Number(JsonElement node, string key)
    {
        var value = ScoreFeed.Field(node, key);
        return value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double number) ? number : 0;
    }

    // Overs as people say them: 12.3 stays "12.3", 12.0 is "12", and ESPN's "12.6" (six balls bowled) is "13".
    internal static string Overs(double overs)
    {
        int whole = (int)Math.Floor(overs + .001), balls = (int)Math.Round((overs - whole) * 10);
        return balls >= 6 ? (whole + 1).ToString(CultureInfo.InvariantCulture)
            : balls <= 0 ? whole.ToString(CultureInfo.InvariantCulture) : string.Create(CultureInfo.InvariantCulture, $"{whole}.{balls}");
    }
}

// Follows the live matches and returns what should be said next. It remembers what it has already said for
// each match, so a match is introduced with one sentence and after that only new events are mentioned.
internal sealed class ScoreCommentary
{
    private static readonly TimeSpan FootballPause = TimeSpan.FromSeconds(28);
    private readonly Dictionary<string, Heard> heard = [];

    private sealed class Heard
    {
        public bool Introduced;         // the opening sentence has been said
        public bool Finished;           // the final score has been said
        public ScoreBall? Ball;         // cricket: the last delivery heard
        public int Pages = 1;           // cricket: how many pages the ball-by-ball feed had last time
        public string Interval = "";    // cricket: the break in play last announced
        public ScoreGame? Game;         // football: the match as last seen
        public DateTimeOffset Next;     // football: when to look again
    }

    internal void Clear() => heard.Clear();

    // Looks at every covered live match once and returns the sentences to speak, in order. Never throws.
    internal async Task<List<string>> PollAsync(IReadOnlyList<ScoreMatch> followed, IReadOnlyList<ScoreFollow> following,
        CancellationToken cancellation)
    {
        var lines = new List<string>();
        var now = DateTimeOffset.UtcNow;
        foreach (var match in followed.Where(match => match.State == "post"))
            if (heard.Remove(match.Id, out var memory) && memory.Introduced && !memory.Finished) lines.Add(ScoreVoice.Result(match));

        var covered = ScoreVoice.Covered(followed, following);
        foreach (string id in heard.Keys.Except(covered.Select(match => match.Id)).ToList()) heard.Remove(id);
        foreach (var match in covered) heard.TryAdd(match.Id, new Heard());

        var cricket = covered.Where(match => match.Sport == "Cricket" && Playing(match, heard[match.Id])).ToList();
        var football = covered.Where(match => match.Sport == "Soccer" && !heard[match.Id].Finished && heard[match.Id].Next <= now).ToList();
        var balls = Task.WhenAll(cricket.Select(match => BallsAsync(match, heard[match.Id].Pages, cancellation)));
        var games = Task.WhenAll(football.Select(match => GameAsync(match, cancellation)));
        await Task.WhenAll(balls, games);
        if (cancellation.IsCancellationRequested) return lines;

        foreach (var match in covered)
        {
            var memory = heard[match.Id];
            int ball = cricket.IndexOf(match), game = football.IndexOf(match);
            if (match.Sport == "Cricket") lines.AddRange(HearCricket(match, memory, ball < 0 ? null : balls.Result[ball]));
            else if (game >= 0 && games.Result[game] is { } seen)
            {
                // The single-match reply can lag a minute behind the scoreboard; until it shows the kick-off there is nothing to say.
                memory.Next = now + FootballPause;
                if (seen.State == "pre") continue;
                lines.AddRange(ScoreVoice.Football(memory.Game, seen));
                memory.Game = seen;
                memory.Introduced = true;
                memory.Finished = seen.State == "post";
            }
        }
        return lines;
    }

    // During lunch, tea, stumps or an innings break there are no new balls, so the ball-by-ball feed is left alone.
    private static bool Playing(ScoreMatch match, Heard memory) => !memory.Introduced || match.Detail == "";

    private static List<string> HearCricket(ScoreMatch match, Heard memory, (List<ScoreBall> Balls, int Pages)? reply)
    {
        var lines = new List<string>();
        if (reply is { } feed) memory.Pages = Math.Max(1, feed.Pages);
        if (!memory.Introduced)
        {
            if (reply is null) return lines;
            memory.Introduced = true;
            memory.Ball = reply.Value.Balls.LastOrDefault();
            memory.Interval = match.Detail;
            lines.Add(ScoreVoice.CricketNow(match, memory.Ball));
            return lines;
        }
        if (match.Detail != memory.Interval)
        {
            memory.Interval = match.Detail;
            if (match.Detail != "") lines.Add(ScoreVoice.Interval(match, memory.Ball));
        }
        var fresh = ScoreVoice.NewBalls(reply?.Balls ?? [], memory.Ball);
        foreach (var ball in fresh)
        {
            // The target is sometimes missing on the very first ball of a chase, so it is taken from the newest ball that has one.
            if (memory.Ball is { } last && ball.Innings > last.Innings)
                lines.Add(ScoreVoice.NewInnings(fresh.LastOrDefault(later => later.Innings == ball.Innings && later.Target > 0) ?? ball));
            lines.Add(ScoreVoice.Ball(ball));
            memory.Ball = ball;
        }
        return lines;
    }

    // The feed is paged oldest first, so this asks for the last page it knows and moves on if a newer page has started.
    private static async Task<(List<ScoreBall> Balls, int Pages)?> BallsAsync(ScoreMatch match, int page, CancellationToken cancellation)
    {
        string id = match.Id[(match.Id.IndexOf(':') + 1)..];
        if (!id.All(char.IsAsciiDigit) || match.LeagueId == "" || !match.LeagueId.All(char.IsAsciiDigit)) return null;
        var balls = new List<ScoreBall>();
        int pages = 0;
        for (int request = 0; request < 3; request++)
        {
            var bytes = await ScoreFeed.GetRecentAsync(
                $"{ScoreFeed.Site}cricket/{match.LeagueId}/playbyplay?event={id}&page={page}", cancellation).ConfigureAwait(false);
            if (bytes is null) return null;
            (var found, pages) = ScoreVoice.ParseBalls(bytes);
            balls.AddRange(found);
            if (pages <= 0 || page == pages) break;
            page = pages;
        }
        return (balls, pages);
    }

    private static async Task<ScoreGame?> GameAsync(ScoreMatch match, CancellationToken cancellation)
    {
        string id = match.Id[(match.Id.IndexOf(':') + 1)..];
        if (!id.All(char.IsAsciiDigit)) return null;
        var bytes = await ScoreFeed.GetRecentAsync($"{ScoreFeed.Site}soccer/all/scoreboard/{id}", cancellation).ConfigureAwait(false);
        return bytes is null ? null : ScoreVoice.ParseGame(bytes);
    }
}
