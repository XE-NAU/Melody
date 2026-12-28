using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Melody;

// The large score board: one live match with everything known about it, the score largest of all. It shows
// whatever facts the card carries and leaves out the rest. With no live match it says so, and names the next fixture.
public partial class ScoreBoardView : UserControl
{
    internal event Action? NextRequested;
    internal event Action? PreviousRequested;

    public ScoreBoardView()
    {
        InitializeComponent();
        Show(null);
    }

    internal void Show(ScoreCard? card)
    {
        Hint.Visibility = Visible(card is null);
        Match.Visibility = Visible(card is not null);
        HintText.Text = ScoreBoard.Empty;
        HintNext.Text = ScoreBoard.Upcoming;
        HintNext.Visibility = Visible(ScoreBoard.Upcoming != "");
        if (card is null)
        {
            AutomationProperties.SetName(this, ScoreText.Join(ScoreBoard.Empty, ScoreBoard.Upcoming));
            return;
        }
        var facts = card.Facts ?? new ScoreFacts();

        // The badge: the minute, the break or the innings, in the accent colour while the match is live.
        LiveTag.Visibility = Visible(card.Live);
        State.Text = ScoreText.State(card);
        State.ToolTip = State.Text == "" ? null : State.Text;
        BadgeTint.SetResourceReference(Border.BackgroundProperty, card.Live ? "Accent" : "Muted");
        State.SetResourceReference(ForegroundProperty, card.Live ? "Accent" : "Ink");
        Pager.Visibility = Visible(card.Count > 1);
        Position.Text = $"{card.Position} of {card.Count}";
        League.Text = card.League != "" ? card.League : card.Sport == "Cricket" ? "Cricket" : "Football";
        string place = ScoreText.Join(facts.Stage, facts.Venue);
        Place.Text = place == "" ? "" : $" · {place}";
        Where.ToolTip = League.Text + Place.Text;

        DrawSide(card, facts, true);
        DrawSide(card, facts, false);
        // In a chase the board says what is needed in its own words, so ESPN's "require 4 runs" would only repeat it.
        var crease = facts.Crease;
        Note.Text = crease is { Needed: > 0 } ? ScoreText.Need(crease) : facts.Note;
        Note.Visibility = Visible(Note.Text != "");
        AutomationProperties.SetName(this,
            ScoreText.Join($"{HomeName.Text} {HomeScore.Text}, {AwayName.Text} {AwayScore.Text}", State.Text, Note.Text));

        // Football: the half-time score once the second half is on, and the match statistics.
        // The scorers stand under each side.
        HalfTime.Text = facts.HalfTime == "" || facts.Break != "" ? "" : $"Half time {facts.HalfTime}";
        HalfTime.Visibility = Visible(HalfTime.Text != "");
        Stats.ItemsSource = facts.Stats.Select(stat => new ScoreBoardStat(stat)).ToList();
        bool football = facts.Stats.Count > 0 || HalfTime.Text != "";
        Football.Visibility = Visible(football);

        // Cricket: the batters, the bowler, the over being bowled and the rates.
        Batters.ItemsSource = crease?.Batters.Select(batter => new ScoreBoardBatter(batter.Name,
            batter.Runs.ToString(CultureInfo.InvariantCulture), $"({batter.Balls})", ScoreText.Boundaries(batter), batter.OnStrike)).ToList();
        BowlerRow.Visibility = Visible(crease is { Bowler.Length: > 0 });
        BowlerName.Text = crease?.Bowler ?? "";
        BowlerFigures.Text = crease is null ? "" : $"{crease.BowlerWickets}-{crease.BowlerRuns}";
        BowlerOvers.Text = crease is null ? "" : $"({crease.BowlerOvers} ov)";
        OverLabel.Text = $"Over {crease?.Over}";
        OverBalls.ItemsSource = crease?.OverBalls;
        OverRow.Visibility = Visible(crease is { OverBalls.Count: > 0 });
        var figures = new List<ScoreBoardRow>();
        if (crease is { RunRate: > 0 }) figures.Add(new("Run rate", ScoreText.Rate(crease.RunRate)));
        if (crease is { RequiredRate: > 0 }) figures.Add(new("Required", ScoreText.Rate(crease.RequiredRate)));
        if (crease is { Needed: > 0 }) figures.Add(new("Target", crease.Target.ToString(CultureInfo.InvariantCulture)));
        Figures.ItemsSource = figures;
        Figures.Visibility = Visible(figures.Count > 0);
        Cricket.Visibility = Visible(crease is not null);

        // The toss matters early in a match; once the second innings is on, the room goes to the play.
        bool early = crease is null || facts.HomeInnings.Count + facts.AwayInnings.Count <= 1;
        var extras = new List<ScoreBoardRow>();
        if (crease?.LastWicket is { } wicket) extras.Add(new("Last wicket", ScoreText.Wicket(wicket)));
        if (facts.Toss != "" && early) extras.Add(new("Toss", facts.Toss));
        if (facts.Award != "") extras.Add(new("Player of the match", facts.Award));
        Extras.ItemsSource = extras;
        Extras.Visibility = Visible(extras.Count > 0);
        Divider.Visibility = Visible(football || crease is not null || extras.Count > 0);
    }

    // One side: its logo and name, its score, and under the name what belongs to it. In football that is its
    // scorers. In cricket it is the overs of the innings, with the first innings beside them in a longer match;
    // the side at the crease keeps the large figure and the other side's score steps back a little.
    private void DrawSide(ScoreCard card, ScoreFacts facts, bool home)
    {
        var (logo, name, score, mark, below, aside, overs) = home
            ? (HomeLogo, HomeName, HomeScore, HomeMark, HomeBelow, HomeAside, HomeOvers)
            : (AwayLogo, AwayName, AwayScore, AwayMark, AwayBelow, AwayAside, AwayOvers);
        string brief = home ? card.HomeName : card.AwayName, full = home ? facts.HomeFull : facts.AwayFull;
        string shown = home ? card.HomeScore : card.AwayScore;
        var innings = home ? facts.HomeInnings : facts.AwayInnings;
        bool cricket = card.Sport == "Cricket", batting = facts.Batting == (home ? "home" : "away");
        bool fielding = cricket && facts.Batting != "" && !batting;

        logo.Logo = home ? card.HomeLogo : card.AwayLogo;
        logo.Label = brief;
        name.Text = full != "" ? full : brief;
        var (figure, bowled) = cricket ? ScoreText.Split(shown) : (shown, "");
        score.Text = innings.Count > 0 ? ScoreText.Innings([innings[^1]]) : figure;
        score.FontSize = fielding ? 24 : 34;
        score.FontWeight = fielding ? FontWeights.SemiBold : FontWeights.Bold;
        mark.Visibility = Visible(batting);

        overs.Text = !cricket ? "" : bowled != "" ? bowled : innings.Count > 0 ? $"{innings[^1].Overs} ov" : "";
        overs.FontWeight = fielding ? FontWeights.Normal : FontWeights.SemiBold;
        overs.SetResourceReference(ForegroundProperty, fielding ? "Muted" : "Ink");
        aside.Text = !cricket ? Scorers(home ? facts.HomePlays : facts.AwayPlays)
            : innings.Count > 1 ? $"First innings {ScoreText.Innings(innings.Take(innings.Count - 1).ToList())}"
            : card.Live && score.Text == "" ? "Yet to bat" : "";
        aside.SetResourceReference(ForegroundProperty, cricket ? "Muted" : "Ink");
        below.Visibility = Visible(aside.Text != "" || overs.Text != "");
        // The smaller figure leaves more room under it, so its line moves up to sit as close as the large one's.
        below.Margin = new Thickness(12, fielding ? -6 : -2, 0, 5);
    }

    // The scorers of one side as running text. A line may only break between two scorers, never inside one.
    private static string Scorers(IReadOnlyList<ScorePlay> plays) =>
        string.Join("\u00A0· ", ScoreText.Scorers(plays).Select(scorer => scorer.Replace(' ', '\u00A0')));

    private static Visibility Visible(bool show) => show ? Visibility.Visible : Visibility.Collapsed;

    private void NextClick(object sender, RoutedEventArgs e) => NextRequested?.Invoke();

    private void PreviousClick(object sender, RoutedEventArgs e) => PreviousRequested?.Invoke();
}

// A batter as the board lists them: "Bedingham  140  (158)  18×4".
internal sealed record ScoreBoardBatter(string Name, string Runs, string Balls, string Boundaries, bool OnStrike);

// A labelled fact or figure on the board.
internal sealed record ScoreBoardRow(string Label, string Value);

// A football statistic with the bar that goes with it: each side's share of the two figures together.
internal sealed class ScoreBoardStat(ScoreStat stat)
{
    private readonly double home = Number(stat.Home), away = Number(stat.Away);

    public string Name => stat.Name;
    public string Home => stat.Home;
    public string Away => stat.Away;
    public GridLength HomeShare => Share(home);
    public GridLength AwayShare => Share(away);
    public double HomeStrength => home >= away ? 1 : .32;
    public double AwayStrength => away >= home ? 1 : .32;

    // A side with nothing to show still gets a sliver of the bar.
    private GridLength Share(double mine) =>
        new(home + away <= 0 ? 1 : Math.Max(mine, (home + away) * .04), GridUnitType.Star);

    // The number a figure starts with: 58 from "58%", 13 from "13 (4)".
    private static double Number(string figure)
    {
        string digits = new(figure.TakeWhile(c => char.IsAsciiDigit(c) || c == '.').ToArray());
        return double.TryParse(digits, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? value : 0;
    }
}
