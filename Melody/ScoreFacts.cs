using System.Globalization;
using System.Text.RegularExpressions;

namespace Melody;

// One innings a side has batted: 239 for 4 after 59.3 overs. Ten wickets means all out.
internal sealed record ScoreInnings(int Runs, int Wickets, string Overs, bool Declared = false);

// One line of the football statistics: ("Possession", "28%", "72%").
internal sealed record ScoreStat(string Name, string Home, string Away);

// A batter at the crease. OnStrike marks the one who faced the last ball.
internal sealed record ScoreBatter(string Name, int Runs, int Balls, int Fours, int Sixes, bool OnStrike);

// The last wicket to fall: who, for how many, how ("c Carey b Hazlewood") and the score it left ("56/1").
internal sealed record ScoreWicket(string Batter, int Runs, int Balls, string How, string Score, string Overs);

// What is happening in the middle of a live cricket match, worked out from the newest deliveries.
internal sealed record ScoreCrease
{
    public string Team { get; init; } = "";                              // the batting side
    public IReadOnlyList<ScoreBatter> Batters { get; init; } = [];
    public string Bowler { get; init; } = "";
    public string BowlerOvers { get; init; } = "";
    public int BowlerMaidens { get; init; }
    public int BowlerRuns { get; init; }
    public int BowlerWickets { get; init; }
    public double RunRate { get; init; }
    public int Target { get; init; }                                     // 0 unless the side is chasing
    public int Needed { get; init; }
    public int BallsLeft { get; init; }                                  // 0 when the chase has no ball limit
    public double RequiredRate { get; init; }
    public ScoreWicket? LastWicket { get; init; }
    public int Over { get; init; }                                       // the over being bowled, counted from 1
    public IReadOnlyList<string> OverBalls { get; init; } = [];          // its deliveries: "1", "0", "4", "W", "wd"
}

// Everything known about a match beyond the two short names and scores on the card. The score board shows
// what is filled in and leaves out the rest, so every member has an empty default.
internal sealed record ScoreFacts
{
    public string State { get; init; } = "";                             // "pre", "in" or "post"
    public DateTimeOffset Start { get; init; }
    public string HomeFull { get; init; } = "";
    public string AwayFull { get; init; } = "";
    public string Stage { get; init; } = "";                             // "2nd T20I", "League Phase"
    public string Venue { get; init; } = "";
    public string Clock { get; init; } = "";                             // football, live: "67'"
    public string Break { get; init; } = "";                             // live: "Half time", "Stumps", "Innings break"
    public string Session { get; init; } = "";                           // cricket, live: "Day 3 · Session 2"
    public string Result { get; init; } = "";                            // "Full time", "India won by 17 runs", "Postponed"
    public string Note { get; init; } = "";                              // cricket, live: "South Africa lead by 219 runs"

    public IReadOnlyList<ScoreInnings> HomeInnings { get; init; } = [];  // cricket
    public IReadOnlyList<ScoreInnings> AwayInnings { get; init; } = [];
    public string Batting { get; init; } = "";                           // "home", "away" or empty
    public ScoreCrease? Crease { get; init; }
    public string Toss { get; init; } = "";                              // "Strikers won the toss and fielded"
    public string Award { get; init; } = "";                             // the player of the match

    public IReadOnlyList<ScorePlay> HomePlays { get; init; } = [];       // football: goals and red cards
    public IReadOnlyList<ScorePlay> AwayPlays { get; init; } = [];
    public string HalfTime { get; init; } = "";                          // "1 - 0"
    public IReadOnlyList<ScoreStat> Stats { get; init; } = [];
    public string HomeForm { get; init; } = "";                          // last results, newest first: "WWDLW"
    public string AwayForm { get; init; } = "";
}

// Turns the facts of a match into the short labels the card and the board show. Every label is put together
// here from names and numbers; nothing ESPN wrote as commentary is shown. No network and no UI, so it can be checked.
internal static class ScoreText
{
    internal static ScoreFacts Facts(ScoreMatch match, ScoreCrease? crease, string toss)
    {
        bool football = match.Sport == "Soccer", halfTime = football && match.Live && match.Detail == "HT";
        bool tossLine = match.Summary.Contains("won toss", StringComparison.OrdinalIgnoreCase);
        return new()
        {
            State = match.State,
            Start = match.Start,
            HomeFull = match.Home.Name,
            AwayFull = match.Away.Name,
            Stage = match.Stage,
            Venue = match.Venue,
            Clock = football && match.Live && !halfTime ? match.Detail : "",
            Break = !match.Live ? "" : halfTime ? "Half time" : football ? "" : match.Detail,
            Session = match.Live ? match.Session : "",
            Result = match.State == "post" ? Result(match) : match.State == "pre" ? match.Detail : "",
            Note = football || !match.Live || tossLine ? "" : match.Summary,
            HomeInnings = match.Home.Innings,
            AwayInnings = match.Away.Innings,
            Batting = match.Home.Batting ? "home" : match.Away.Batting ? "away" : "",
            Crease = match.Live ? crease : null,
            Toss = Toss(tossLine ? match.Summary : toss),
            Award = match.Award,
            HomePlays = match.Home.Plays,
            AwayPlays = match.Away.Plays,
            HalfTime = HalfTime(match),
            Stats = match.Stats,
            HomeForm = match.Home.Form,
            AwayForm = match.Away.Form
        };
    }

    // The third line of the small card: the one fact that says most about the match right now.
    internal static string Line(ScoreMatch match, ScoreCrease? crease)
    {
        string where = Join(match.Stage, match.Venue);
        if (match.Sport == "Soccer") return match.State == "pre" ? where : Join(match.Scorer, where);
        if (match.Live && crease is { Batters.Count: > 0 })
            return Join([.. crease.Batters.Select(batter => $"{batter.Name} {batter.Runs}{(batter.OnStrike ? "*" : "")} ({batter.Balls})"),
                crease.Bowler == "" ? "" : $"{crease.Bowler} {crease.BowlerWickets}-{crease.BowlerRuns} ({crease.BowlerOvers})"]);
        if (match.State == "post" && match.Award != "") return Join($"Player of the match: {match.Award}", match.Stage);
        // "19.4/20 ov, target 199" on the batting side: the part after the overs is the chase.
        string note = match.Home.Batting ? match.Home.Note : match.Away.Batting ? match.Away.Note : "";
        int comma = note.IndexOf(',');
        return Join(comma < 0 ? "" : Capital(note[(comma + 1)..].Trim()), where);
    }

    // Cricket

    // Who is batting and bowling, the rates, the last wicket and the current over, from the newest deliveries.
    internal static ScoreCrease? Crease(IReadOnlyList<ScoreBall> balls)
    {
        if (balls.Count == 0) return null;
        var last = balls[^1];
        var innings = balls.Where(ball => ball.Innings == last.Innings).ToList();
        // After a wicket the batter who is out has left; the next one is not known until a ball is bowled to them.
        bool strikerOut = last.Out != "" && (last.OutBatter == "" || last.OutBatter == last.Batter);
        var batters = new List<ScoreBatter>();
        if (last.Batter != "" && !strikerOut)
            batters.Add(new(last.Batter, last.BatterRuns, last.BatterBalls, last.BatterFours, last.BatterSixes, true));
        if (last.Partner != "" && last.OutBatter != last.Partner)
            batters.Add(new(last.Partner, last.PartnerRuns, last.PartnerBalls, last.PartnerFours, last.PartnerSixes, false));

        // The target is sometimes missing on single balls, so the largest one seen in the innings is used.
        int target = innings.Max(ball => ball.Target);
        int needed = target > last.Total && last.Wickets < 10 ? target - last.Total : 0;
        int left = needed > 0 ? last.BallsLeft : 0;
        return new()
        {
            Team = last.Team,
            Batters = batters,
            Bowler = last.Bowler,
            BowlerOvers = last.BowlerOvers,
            BowlerMaidens = last.BowlerMaidens,
            BowlerRuns = last.BowlerRuns,
            BowlerWickets = last.BowlerWickets,
            RunRate = last.RunRate,
            Target = target,
            Needed = needed,
            BallsLeft = left,
            RequiredRate = left > 0 ? Math.Round(needed * 6.0 / left, 2) : 0,
            LastWicket = innings.LastOrDefault(ball => ball.Out != "") is { } fallen ? Wicket(fallen) : null,
            Over = last.Over,
            OverBalls = innings.Where(ball => ball.Over == last.Over).Select(Chip).ToList()
        };
    }

    // A wicket in scorecard shorthand, built from the dismissal type and the names: "c Carey b Hazlewood".
    private static ScoreWicket Wicket(ScoreBall ball)
    {
        bool striker = ball.OutBatter == "" || ball.OutBatter == ball.Batter;
        string how = ball.Out switch
        {
            "caught" when ball.Fielder != "" && ball.Fielder == ball.Bowler => $"c & b {ball.Bowler}",
            "caught" => $"c {ball.Fielder} b {ball.Bowler}",
            "bowled" => $"b {ball.Bowler}",
            "leg before wicket" or "lbw" => $"lbw b {ball.Bowler}",
            "stumped" => $"st {ball.Fielder} b {ball.Bowler}",
            "run out" => ball.Fielder == "" ? "run out" : $"run out ({ball.Fielder})",
            "out" => "",
            _ => ball.Out
        };
        return new(striker ? ball.Batter : ball.OutBatter, striker ? ball.BatterRuns : ball.PartnerRuns,
            striker ? ball.BatterBalls : ball.PartnerBalls, Regex.Replace(how, @"\s+", " ").Trim(),
            $"{ball.Total}/{ball.Wickets}", ball.Overs);
    }

    // One delivery as it is written on an over-by-over strip.
    internal static string Chip(ScoreBall ball) => ball.Out != "" ? "W" : ball.Play switch
    {
        "no run" => "0",
        "four" => "4",
        "six" => "6",
        "wide" => ball.Runs > 1 ? $"{ball.Runs}wd" : "wd",
        "no ball" => ball.Runs > 1 ? $"{ball.Runs}nb" : "nb",
        "bye" => $"{ball.Runs}b",
        "leg bye" => $"{ball.Runs}lb",
        _ => ball.Runs.ToString(CultureInfo.InvariantCulture)
    };

    // "247 & 239/4": every innings a side has batted. All out shows the runs alone, a declaration ends in "d".
    internal static string Innings(IReadOnlyList<ScoreInnings> innings) => string.Join(" & ", innings.Select(one =>
        one.Wickets >= 10 ? $"{one.Runs}" : $"{one.Runs}/{one.Wickets}{(one.Declared ? "d" : "")}"));

    internal static string Batter(ScoreBatter batter) => $"{batter.Runs} ({batter.Balls})";

    // "3×4  1×6", or nothing when the batter has hit no boundary.
    internal static string Boundaries(ScoreBatter batter) =>
        Join([batter.Fours > 0 ? $"{batter.Fours}×4" : "", batter.Sixes > 0 ? $"{batter.Sixes}×6" : ""], "  ");

    internal static string Bowler(ScoreCrease crease) =>
        $"{crease.BowlerWickets}-{crease.BowlerRuns} ({crease.BowlerOvers} ov)";

    // "Target 199 · need 4 from 2 balls · required rate 12.00"
    internal static string Chase(ScoreCrease crease) => crease.Needed <= 0 ? "" : Join(
        $"Target {crease.Target}",
        crease.BallsLeft > 0 ? $"need {crease.Needed} from {Count(crease.BallsLeft, "ball")}" : $"need {crease.Needed}",
        crease.BallsLeft > 0 ? $"required rate {Rate(crease.RequiredRate)}" : "");

    internal static string Rate(double rate) => rate.ToString("0.00", CultureInfo.InvariantCulture);

    // "Latham 29 (77), c Carey b Hazlewood · 56/1"
    internal static string Wicket(ScoreWicket wicket) => Join(
        $"{wicket.Batter} {wicket.Runs} ({wicket.Balls})" + (wicket.How == "" ? "" : $", {wicket.How}"), wicket.Score);

    // ESPN's "Strikers won toss & fielded" in full words.
    private static string Toss(string summary)
    {
        var words = Regex.Match(summary, @"^(.+?) won toss(?: & (batted|fielded))?$", RegexOptions.IgnoreCase);
        return !words.Success ? "" : words.Groups[2].Success
            ? $"{words.Groups[1].Value} won the toss and {words.Groups[2].Value.ToLowerInvariant()}"
            : $"{words.Groups[1].Value} won the toss";
    }

    // Football

    // The goals of one side, one line per scorer, then its red cards: "João Pedro 7', 56', 62'", "B. Fernandes 45'+3' (pen)".
    internal static List<string> Scorers(IReadOnlyList<ScorePlay> plays)
    {
        var lines = new List<string>();
        foreach (var scorer in plays.Where(play => play.Kind != "red card").GroupBy(play => play.Short))
            lines.Add($"{(scorer.Key == "" ? "Goal" : scorer.Key)} " + string.Join(", ", scorer.Select(goal =>
                goal.Minute + (goal.Kind == "own goal" ? " (og)" : goal.Kind == "penalty" ? " (pen)" : ""))));
        foreach (var card in plays.Where(play => play.Kind == "red card"))
            lines.Add($"{(card.Short == "" ? "Player" : card.Short)} {card.Minute} (red card)".Replace("  ", " "));
        return lines;
    }

    // The half-time score, counted from the goal minutes once the second half has begun and every goal has its scorer.
    private static string HalfTime(ScoreMatch match)
    {
        if (match.Sport != "Soccer" || match.State == "pre" || match.Home.Score == "") return "";
        bool second = match.State == "post" || match.Detail == "HT" || Whole(match.Detail) > 45;
        int Goals(ScoreSide side) => side.Plays.Count(play => play.Kind != "red card");
        int Early(ScoreSide side) => side.Plays.Count(play => play.Kind != "red card" && Whole(play.Minute) <= 45);
        return second && Goals(match.Home) == Whole(match.Home.Score) && Goals(match.Away) == Whole(match.Away.Score)
            ? $"{Early(match.Home)} - {Early(match.Away)}" : "";
    }

    // Both sports

    // How a finished match ended, in words.
    private static string Result(ScoreMatch match)
    {
        if (match.Sport == "Cricket") return ScoreVoice.Result(match).TrimEnd('.');
        return match.Detail switch
        {
            "FT" => "Full time",
            "AET" => "Full time, after extra time",
            "FT-Pens" => "Full time, after penalties",
            "" => "Final",
            _ => match.Detail
        };
    }

    // The line next to the LIVE mark on the board: where a live match stands, when an upcoming one starts,
    // or how a finished one ended.
    internal static string State(ScoreCard card, DateTimeOffset now)
    {
        if (card.Facts is not { } facts) return card.Status;
        if (facts.State == "post") return facts.Result;
        if (facts.State == "pre")
            return facts.Result != "" ? facts.Result : Join(ScoreBoard.When(facts.Start, now), Until(facts.Start, now));
        if (card.Sport == "Soccer") return facts.Break != "" ? facts.Break : facts.Clock;

        // In a match of several days each side counts its own innings; in a one-day match the chase is the second innings.
        var batting = facts.Batting == "home" ? facts.HomeInnings : facts.Batting == "away" ? facts.AwayInnings : [];
        int number = facts.Session != "" ? batting.Count : facts.HomeInnings.Count + facts.AwayInnings.Count;
        string innings = batting.Count == 0 || facts.Break != "" ? "" : Join($"{Ordinal(number)} innings", $"{batting[^1].Overs} ov");
        return Join(facts.Break, innings, facts.Session);
    }

    // "in 35 min", "in 2 h 20 min", "in 1 day 7 h", "in 6 days".
    internal static string Until(DateTimeOffset start, DateTimeOffset now)
    {
        int minutes = (int)Math.Ceiling((start - now).TotalMinutes), days = minutes / (24 * 60), hours = minutes / 60 % 24;
        return minutes <= 0 ? "about to start"
            : minutes < 60 ? $"in {minutes} min"
            : days == 0 ? minutes % 60 == 0 ? $"in {hours} h" : $"in {hours} h {minutes % 60} min"
            : days < 3 && hours > 0 ? $"in {Count(days, "day")} {hours} h" : $"in {Count(days, "day")}";
    }

    internal static string Join(params string[] parts) => Join(parts, " · ");

    private static string Join(IEnumerable<string> parts, string between) =>
        string.Join(between, parts.Where(part => part != ""));

    private static string Count(int amount, string thing) => amount == 1 ? $"1 {thing}" : $"{amount} {thing}s";

    private static string Capital(string text) => text == "" ? "" : char.ToUpperInvariant(text[0]) + text[1..];

    private static string Ordinal(int number)
    {
        string ending = (number % 100) is 11 or 12 or 13 ? "th" : (number % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" };
        return number + ending;
    }

    // The digits at the start of a text: 67 from "67'", 45 from "45'+2'", 0 when there are none.
    private static int Whole(string text)
    {
        string digits = new(text.TakeWhile(char.IsAsciiDigit).ToArray());
        return int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out int value) ? value : 0;
    }
}

// Looks up the extra facts for the one match on the card: the newest deliveries of a live cricket match, and the
// page of a single football match (its scorers, statistics and form). What it learns is kept, so a match is only
// asked for again when it is due. Never throws.
internal sealed class ScoreDetails
{
    private const int MostBalls = 120;
    private static readonly TimeSpan Retry = TimeSpan.FromMinutes(1);
    private readonly Dictionary<string, Kept> kept = [];
    private readonly Dictionary<string, string> tosses = [];

    private sealed class Kept
    {
        public DateTimeOffset Loaded;       // when this match was last asked for
        public DateTimeOffset Got;          // football: when its own page last answered
        public bool Failed;                 // the last request got no answer
        public string Phase = "";           // the state and break the match was in then
        public ScoreMatch? Game;            // football: the match as its own page shows it
        public List<ScoreBall> Balls = [];  // cricket: the newest deliveries, oldest first
        public int Pages;                   // cricket: how many pages the ball-by-ball feed had
    }

    // How long what is known about a match stays good. Null means there is nothing to ask for: a cricket match
    // that is not being played shows only what the scores already carry, and so does a football match that came
    // from a scoreboard. A live football match arrives complete with the scores every minute, so its own page is
    // only read while someone is looking at the board.
    internal static TimeSpan? Life(ScoreMatch match, bool held) =>
        match.Sport == "Cricket"
            ? !match.Live ? null : match.Detail != "" ? TimeSpan.FromHours(1) : TimeSpan.FromSeconds(held ? 15 : 30)
            : match.Live ? held ? TimeSpan.FromSeconds(25) : null
            : !Thin(match) ? null
            : match.State == "pre" ? TimeSpan.FromHours(1) : TimeSpan.FromHours(12);

    // A football match from a team's schedule has the score but no form, scorers or statistics.
    private static bool Thin(ScoreMatch match) =>
        match.State == "pre" ? match.Home.Form == "" && match.Away.Form == "" : match.Stats.Count == 0;

    // How long until the match should be looked at again: no time at all, a while, or never (null).
    internal TimeSpan? Wait(ScoreMatch match, bool held, DateTimeOffset now)
    {
        if (Life(match, held) is not { } life) return null;
        if (!kept.TryGetValue(match.Id, out var known) || known.Phase != Phase(match)) return TimeSpan.Zero;
        var left = known.Loaded + (known.Failed && life > Retry ? Retry : life) - now;
        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }

    internal async Task LoadAsync(ScoreMatch match, CancellationToken cancellation)
    {
        if (!kept.TryGetValue(match.Id, out var known)) kept[match.Id] = known = new Kept();
        string id = match.Id[(match.Id.IndexOf(':') + 1)..];
        bool loaded = false;
        if (!id.All(char.IsAsciiDigit)) loaded = true;
        else if (match.Sport == "Soccer")
        {
            var bytes = await ScoreFeed.GetRecentAsync($"{ScoreFeed.Site}soccer/all/scoreboard/{id}", cancellation);
            var game = bytes is null ? null : ScoreFeed.ParseMatches("Soccer", bytes).FirstOrDefault();
            if (game is not null)
            {
                known.Game = game;
                known.Got = DateTimeOffset.UtcNow;
            }
            loaded = game is not null;
        }
        else if (match.LeagueId != "" && match.LeagueId.All(char.IsAsciiDigit))
            loaded = await BallsAsync(known, $"{ScoreFeed.Site}cricket/{match.LeagueId}/playbyplay?event={id}&page=", cancellation);
        known.Loaded = DateTimeOffset.UtcNow;
        known.Failed = !loaded;
        known.Phase = Phase(match);
    }

    // The ball-by-ball feed is paged oldest first, 25 balls to a page, so the newest balls are on the last page.
    private static async Task<bool> BallsAsync(Kept known, string address, CancellationToken cancellation)
    {
        if (known.Pages == 0)
        {
            // The first look. A page far past the end comes back empty, but says how many pages there are.
            var count = await ScoreFeed.GetRecentAsync(address + "999", cancellation);
            if (count is null) return false;
            int last = ScoreVoice.ParseBalls(count).Pages;
            // Then two pages at a time, going back until the whole current over and the last wicket are in hand.
            for (int newer = last; newer >= 1 && newer > last - 4 && Short(known.Balls); newer -= 2)
            {
                var replies = await Task.WhenAll(new[] { newer, newer - 1 }.Where(number => number >= 1)
                    .Select(number => ScoreFeed.GetRecentAsync(address + number, cancellation)));
                if (replies.Any(reply => reply is null)) return false;
                foreach (var reply in replies) Keep(known, ScoreVoice.ParseBalls(reply!).Balls);
            }
            known.Pages = last;
            return true;
        }

        // Later looks read the last page again, and the next one once the feed has grown onto it.
        int page = known.Pages;
        for (int request = 0; request < 3; request++)
        {
            var bytes = await ScoreFeed.GetRecentAsync(address + page, cancellation);
            if (bytes is null) return false;
            var (balls, pages) = ScoreVoice.ParseBalls(bytes);
            Keep(known, balls);
            if (pages <= 0 || page == pages) break;
            page = pages;
        }
        known.Pages = page;
        return true;
    }

    // Too little in hand to show the current over, or the last wicket of an innings that has lost one.
    private static bool Short(List<ScoreBall> balls) =>
        balls.Count < 20 || (balls[^1].Wickets > 0 && !balls.Any(ball => ball.Innings == balls[^1].Innings && ball.Out != ""));

    private static void Keep(Kept known, List<ScoreBall> balls) =>
        known.Balls = balls.Concat(known.Balls).DistinctBy(ball => ball.Sequence).OrderBy(ball => ball.Sequence)
            .TakeLast(MostBalls).ToList();

    private static string Phase(ScoreMatch match) => $"{match.State}|{match.Detail}";

    // Called with every fresh list of followed matches: remembers who won each toss while ESPN still says so,
    // and forgets the matches that are no longer followed.
    internal void See(IReadOnlyList<ScoreMatch> matches)
    {
        var ids = matches.Select(match => match.Id).ToHashSet();
        foreach (string gone in kept.Keys.Where(id => !ids.Contains(id)).ToList()) kept.Remove(gone);
        foreach (string gone in tosses.Keys.Where(id => !ids.Contains(id)).ToList()) tosses.Remove(gone);
        foreach (var match in matches)
            if (match.Summary.Contains("won toss", StringComparison.OrdinalIgnoreCase)) tosses[match.Id] = match.Summary;
    }

    internal string Toss(ScoreMatch match) => tosses.GetValueOrDefault(match.Id, "");

    // The football match with everything its own page added. The page wins when it answered after the list of
    // scores arrived (listed). For a match that is not live it also wins when the list has no detail of its own;
    // a list that does have the detail is the fresher of the two and is used as it is.
    internal ScoreMatch Newest(ScoreMatch match, DateTimeOffset listed) =>
        kept.TryGetValue(match.Id, out var known) && known.Game is { } game &&
        (known.Got > listed || (!match.Live && game.State == match.State && Thin(match)))
            ? game with { LeagueId = match.LeagueId, League = match.League } : match;

    // Who is batting and bowling in a live cricket match. Not during an innings break, when nobody is.
    internal ScoreCrease? Crease(ScoreMatch match) =>
        match is { Sport: "Cricket", Live: true } && match.Detail != "Innings break" && kept.TryGetValue(match.Id, out var known)
            ? ScoreText.Crease(known.Balls) : null;
}
