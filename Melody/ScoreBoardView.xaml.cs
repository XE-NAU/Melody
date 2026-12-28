using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Melody;

// The large score board: one followed match with everything known about it. It shows whatever facts the card
// carries and leaves out the rest, so the same board serves a live Test, a finished cup tie and next week's fixture.
public partial class ScoreBoardView : UserControl
{
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromSeconds(20) };
    private ScoreCard? card;

    internal event Action? NextRequested;
    internal event Action? PreviousRequested;

    public ScoreBoardView()
    {
        InitializeComponent();
        // The countdown to an upcoming match moves on even when no new card arrives.
        clock.Tick += (_, _) => DrawState();
        IsVisibleChanged += (_, _) => RunClock();
        Show(null);
    }

    internal void Show(ScoreCard? card)
    {
        this.card = card;
        Hint.Visibility = Visible(card is null);
        Match.Visibility = Visible(card is not null);
        HintText.Text = ScoreBoard.Empty;
        RunClock();
        if (card is null)
        {
            AutomationProperties.SetName(this, ScoreBoard.Empty);
            return;
        }
        var facts = card.Facts ?? new ScoreFacts();

        League.Text = card.League != "" ? card.League : card.Sport == "Cricket" ? "Cricket" : "Football";
        Where.Text = ScoreText.Join(facts.Stage, facts.Venue);
        Where.ToolTip = Where.Text;
        Where.Visibility = Visible(Where.Text != "");
        Pager.Visibility = Visible(card.Count > 1);
        Position.Text = $"{card.Position} of {card.Count}";
        DrawState();

        HomeLogo.Logo = card.HomeLogo;
        HomeLogo.Label = card.HomeName;
        HomeName.Text = facts.HomeFull != "" ? facts.HomeFull : card.HomeName;
        HomeScore.Text = facts.HomeInnings.Count > 0 ? ScoreText.Innings(facts.HomeInnings) : card.HomeScore;
        HomeNote.Text = Aside(facts.HomeInnings, facts.HomeForm, facts.State);
        HomeMark.Visibility = Visible(facts.Batting == "home");
        AwayLogo.Logo = card.AwayLogo;
        AwayLogo.Label = card.AwayName;
        AwayName.Text = facts.AwayFull != "" ? facts.AwayFull : card.AwayName;
        AwayScore.Text = facts.AwayInnings.Count > 0 ? ScoreText.Innings(facts.AwayInnings) : card.AwayScore;
        AwayNote.Text = Aside(facts.AwayInnings, facts.AwayForm, facts.State);
        AwayMark.Visibility = Visible(facts.Batting == "away");
        HomeNote.ToolTip = AwayNote.ToolTip = facts.State == "pre" ? "Recent results, newest first" : null;
        // In a chase the line below says what is needed, so ESPN's "require 4 runs" would only repeat it.
        Note.Text = facts.Crease is { Needed: > 0 } ? "" : facts.Note;
        Note.Visibility = Visible(Note.Text != "");
        AutomationProperties.SetName(this, $"{HomeName.Text} {HomeScore.Text}, {AwayName.Text} {AwayScore.Text}, {State.Text}");

        // Football: who scored, the half-time score and the match statistics.
        // Each side's scorers wrap inside its half of the board; a side with none leaves its half to the other.
        HomeGoals.Text = Scorers(facts.HomePlays);
        AwayGoals.Text = Scorers(facts.AwayPlays);
        Grid.SetColumnSpan(HomeGoals, AwayGoals.Text == "" ? 3 : 1);
        Grid.SetColumn(AwayGoals, HomeGoals.Text == "" ? 0 : 2);
        Grid.SetColumnSpan(AwayGoals, HomeGoals.Text == "" ? 3 : 1);
        Goals.Visibility = Visible(HomeGoals.Text + AwayGoals.Text != "");
        HalfTime.Text = facts.HalfTime == "" ? "" : $"Half time {facts.HalfTime}";
        HalfTime.Visibility = Visible(facts.HalfTime != "");
        Stats.ItemsSource = facts.Stats;
        Stats.Visibility = Visible(facts.Stats.Count > 0);
        bool football = Goals.Visibility == Visibility.Visible || facts.Stats.Count > 0 || facts.HalfTime != "";
        Football.Visibility = Visible(football);

        // Cricket: the batters, the bowler, the rates and the over being bowled.
        var crease = facts.Crease;
        Batters.ItemsSource = crease?.Batters.Select(batter => new ScoreBoardBatter(batter.Name,
            batter.Runs.ToString(), $"({batter.Balls})", ScoreText.Boundaries(batter), batter.OnStrike)).ToList();
        BowlerRow.Visibility = Visible(crease is { Bowler.Length: > 0 });
        BowlerName.Text = crease?.Bowler ?? "";
        BowlerFigures.Text = crease is null ? "" : ScoreText.Bowler(crease);
        RunRate.Text = crease is { RunRate: > 0 } ? $"Run rate {ScoreText.Rate(crease.RunRate)}" : "";
        Chase.Text = crease is null ? "" : ScoreText.Chase(crease);
        Chase.Visibility = Visible(Chase.Text != "");
        OverLabel.Text = $"Over {crease?.Over}";
        OverBalls.ItemsSource = crease?.OverBalls;
        OverRow.Visibility = Visible(crease is { OverBalls.Count: > 0 });
        Cricket.Visibility = Visible(crease is not null);

        // The toss matters before and early in a match; once the second innings is on, the room goes to the play.
        bool early = crease is null || facts.HomeInnings.Count + facts.AwayInnings.Count <= 1;
        var extras = new List<ScoreBoardRow>();
        if (crease?.LastWicket is { } wicket) extras.Add(new("Last wicket", ScoreText.Wicket(wicket)));
        if (facts.Toss != "" && early) extras.Add(new("Toss", facts.Toss));
        if (facts.Award != "") extras.Add(new("Player of the match", facts.Award));
        Extras.ItemsSource = extras;
        Extras.Visibility = Visible(extras.Count > 0);
        Divider.Visibility = Visible(football || crease is not null || extras.Count > 0);
    }

    // The line beside the LIVE mark. For an upcoming match it holds a countdown, so the clock redraws it.
    private void DrawState()
    {
        if (card is null) return;
        LiveTag.Visibility = Visible(card.Live);
        State.Text = ScoreText.State(card, DateTimeOffset.Now);
        State.ToolTip = State.Text;
    }

    private void RunClock()
    {
        if (IsVisible && card?.Facts?.State == "pre") clock.Start();
        else clock.Stop();
    }

    // The small figure before a side's score: the overs of its latest innings, or its recent form before kick-off.
    private static string Aside(IReadOnlyList<ScoreInnings> innings, string form, string state) =>
        innings.Count > 0 ? $"{innings[^1].Overs} ov" : state == "pre" ? string.Join(" ", form.ToCharArray()) : "";

    // The scorers of one side as running text. A line may only break between two scorers, never inside one.
    private static string Scorers(IReadOnlyList<ScorePlay> plays) =>
        string.Join("\u00A0· ", ScoreText.Scorers(plays).Select(scorer => scorer.Replace(' ', '\u00A0')));

    private static Visibility Visible(bool show) => show ? Visibility.Visible : Visibility.Collapsed;

    private void NextClick(object sender, RoutedEventArgs e) => NextRequested?.Invoke();

    private void PreviousClick(object sender, RoutedEventArgs e) => PreviousRequested?.Invoke();
}

// A batter as the board lists them: "Bedingham  140  (158)  18×4".
internal sealed record ScoreBoardBatter(string Name, string Runs, string Balls, string Boundaries, bool OnStrike);

// A labelled fact at the foot of the board.
internal sealed record ScoreBoardRow(string Label, string Value);
