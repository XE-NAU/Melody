using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Melody;

public partial class ScoresPanel : UserControl
{
    private readonly DispatcherTimer refresh = new() { Interval = TimeSpan.FromMinutes(2) };
    private readonly DispatcherTimer rotation = new() { Interval = TimeSpan.FromSeconds(12) };
    private ScorePreferences prefs = new();
    private Action? save;
    private CancellationTokenSource? pending;
    private List<ScoreMatch> games = [];
    private List<ScoreMatch> cards = [];
    private int index;
    private string feedStatus = "";
    private string emptyCard = "";

    internal event Action<string>? CardChanged;

    public ScoresPanel()
    {
        InitializeComponent();
        refresh.Tick += (_, _) => _ = RefreshAsync();
        rotation.Tick += (_, _) => NextCard();
    }

    internal void Initialize(ScorePreferences prefs, Action save)
    {
        this.prefs = prefs;
        this.save = save;
        prefs.CricketTeams ??= [];
        prefs.SoccerTeams ??= [];
        if (!prefs.Cricket && !prefs.Soccer) prefs.Cricket = true;
        EnabledBox.IsChecked = prefs.Enabled;
        CricketBox.IsChecked = prefs.Cricket;
        SoccerBox.IsChecked = prefs.Soccer;
        foreach (var box in new[] { EnabledBox, CricketBox, SoccerBox })
        {
            box.Checked += OptionsChanged;
            box.Unchecked += OptionsChanged;
        }
        ApplyOptions();
    }

    internal void Stop()
    {
        refresh.Stop();
        rotation.Stop();
        pending?.Cancel();
        pending = null;
        games.Clear();
        cards.Clear();
    }

    private void OptionsChanged(object sender, RoutedEventArgs e)
    {
        prefs.Enabled = EnabledBox.IsChecked == true;
        prefs.Cricket = CricketBox.IsChecked == true;
        prefs.Soccer = SoccerBox.IsChecked == true;
        ApplyOptions();
        save?.Invoke();
    }

    private void ApplyOptions()
    {
        Stop();
        Options.Visibility = prefs.Enabled ? Visibility.Visible : Visibility.Collapsed;
        CricketBox.IsEnabled = prefs.Soccer;
        SoccerBox.IsEnabled = prefs.Cricket;
        CricketColumn.Visibility = prefs.Cricket ? Visibility.Visible : Visibility.Collapsed;
        SoccerColumn.Visibility = prefs.Soccer ? Visibility.Visible : Visibility.Collapsed;
        if (!prefs.Enabled)
        {
            CardChanged?.Invoke("Choose teams in Scores");
            return;
        }
        emptyCard = "Loading scores…";
        feedStatus = "Contacting ESPN…";
        DrawTeams();
        FilterCards();
        _ = RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        refresh.Stop();
        using var request = new CancellationTokenSource();
        pending = request;
        var sports = new List<string>();
        if (prefs.Cricket) sports.Add("Cricket");
        if (prefs.Soccer) sports.Add("Soccer");
        var results = await Task.WhenAll(sports.Select(s => ScoreFeed.FetchAsync(s, request.Token)));
        if (request.IsCancellationRequested) return;
        pending = null;

        games = results.SelectMany(list => list ?? []).ToList();
        var unavailable = sports.Where((_, i) => results[i] is null).ToList();
        feedStatus = unavailable.Count == 0 ? $"Updated {DateTime.Now:HH:mm}"
            : $"{string.Join(" and ", unavailable)} unavailable · Retrying in 2 min";
        emptyCard = unavailable.Count == sports.Count ? "Scores unavailable\nRetrying in 2 min"
            : games.Count == 0 ? "No matches listed" : "No matches for your teams";
        DrawTeams();
        FilterCards();
        refresh.Start();
    }

    private void FilterCards()
    {
        string? current = cards.Count == 0 ? null : cards[index].Id;
        cards = games.Where(g => g.Matches(g.Sport == "Cricket" ? prefs.CricketTeams : prefs.SoccerTeams))
            .OrderBy(g => g.State switch { "in" => 0, "pre" => 1, _ => 2 })
            .ThenBy(g => g.State == "post" ? -g.Start.UtcTicks : g.Start.UtcTicks).ToList();
        index = Math.Max(0, cards.FindIndex(g => g.Id == current));
        CricketHeading.Text = $"Cricket · {prefs.CricketTeams.Count} picked";
        SoccerHeading.Text = $"Soccer · {prefs.SoccerTeams.Count} picked";
        ClearButton.IsEnabled = prefs.CricketTeams.Count + prefs.SoccerTeams.Count > 0;
        ShowCard();
    }

    private void NextClick(object sender, RoutedEventArgs e) => NextCard();

    internal void NextCard()
    {
        if (cards.Count < 2) return;
        index = (index + 1) % cards.Count;
        ShowCard();
    }

    private void ShowCard()
    {
        rotation.Stop();
        if (cards.Count > 1) rotation.Start();
        NextButton.IsEnabled = cards.Count > 1;
        var game = cards.Count == 0 ? null : cards[index];
        Preview.Text = game?.Card ?? emptyCard;
        MatchDetail.Text = game is null ? "" : $"{game.Home.Name} v {game.Away.Name}" +
            (game.Summary.Length == 0 ? "" : $" · {game.Summary}");
        FeedStatus.Text = game is null ? feedStatus : $"{index + 1} of {cards.Count}  ·  {feedStatus}";
        CardChanged?.Invoke(Preview.Text);
    }

    private void ClearClick(object sender, RoutedEventArgs e)
    {
        prefs.CricketTeams.Clear();
        prefs.SoccerTeams.Clear();
        DrawTeams();
        FilterCards();
        save?.Invoke();
    }

    private void SearchChanged(object sender, TextChangedEventArgs e)
    {
        if (save is not null) DrawTeams();
    }

    private void DrawTeams()
    {
        FillList(CricketList, "Cricket", prefs.CricketTeams);
        FillList(SoccerList, "Soccer", prefs.SoccerTeams);
    }

    private void FillList(StackPanel panel, string sport, Dictionary<string, string> selected)
    {
        panel.Children.Clear();
        string search = SearchBox.Text.Trim();
        var teams = games.Where(g => g.Sport == sport).SelectMany(g => new[] { g.Home, g.Away })
            .Concat(selected.Select(pair => new ScoreTeam(pair.Key, pair.Value ?? pair.Key, "", "")))
            .DistinctBy(t => t.Id)
            .Where(t => t.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase) ||
                        t.Code.Contains(search, StringComparison.CurrentCultureIgnoreCase))
            .OrderByDescending(t => selected.ContainsKey(t.Id)).ThenBy(t => t.Name);
        foreach (var team in teams)
        {
            var box = new CheckBox
            {
                Content = team.Name, ToolTip = team.Name, IsChecked = selected.ContainsKey(team.Id),
                Margin = new Thickness(0, 4, 0, 4)
            };
            box.SetResourceReference(ForegroundProperty, "Ink");
            void PickChanged(object sender, RoutedEventArgs e)
            {
                if (box.IsChecked == true) selected[team.Id] = team.Name;
                else selected.Remove(team.Id);
                FilterCards();
                save?.Invoke();
            }
            box.Checked += PickChanged;
            box.Unchecked += PickChanged;
            panel.Children.Add(box);
        }
        if (panel.Children.Count == 0)
            panel.Children.Add(new TextBlock { Text = search == "" ? "No teams listed" : "No teams found" });
    }
}
