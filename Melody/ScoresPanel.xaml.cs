using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Melody;

// The Scores page: search and follow teams or leagues, see their matches, and feed the widget card.
public partial class ScoresPanel : UserControl
{
    private const int PageSize = 8;
    private readonly DispatcherTimer refresh = new();
    private readonly DispatcherTimer rotation = new() { Interval = TimeSpan.FromSeconds(12) };
    private readonly DispatcherTimer typing = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private readonly DispatcherTimer talk = new() { Interval = TimeSpan.FromSeconds(17) };
    private readonly ScoreCatalog catalog = new();
    private readonly ScoreLoader loader = new();
    private readonly ScoreCommentary commentary = new();
    private readonly ScoreSpeaker speaker = new();
    private readonly HashSet<string> alerted = [];
    private Dictionary<string, string> states = [];
    private ScorePreferences prefs = new();
    private Action? save;
    private CancellationTokenSource? loading;
    private CancellationTokenSource? lookup;
    private CancellationTokenSource? download;
    private CancellationTokenSource? listening;
    private List<ScoreMatch> matches = [];
    private List<ScoreMatch> cards = [];
    private ScoreCard? shownCard;
    private int index;
    private int shown = PageSize;
    private bool catalogBusy, catalogFailed, talkBusy, speechFailed;
    private string feedNote = "";

    internal event Action<ScoreCard?>? CardChanged;
    internal event Action<bool>? CommentaryChanged;

    public ScoresPanel()
    {
        InitializeComponent();
        refresh.Tick += (_, _) => _ = RefreshAsync();
        rotation.Tick += (_, _) => NextCard();
        typing.Tick += SearchOnline;
        talk.Tick += (_, _) => _ = TalkAsync();
        catalog.Changed += DrawResults;
        speaker.Failed += () =>
        {
            speechFailed = true;
            DrawSwitches();
        };
        Suggestions.ItemsSource = ScoreCatalog.Popular.Select(follow => new ScoreRow(follow, false)).ToList();
        DrawSwitches();
        DrawResults();
        DrawFollowing();
        DrawMatches();
    }

    internal bool Commentary => prefs.Commentary;

    internal void Initialize(ScorePreferences preferences, Action save)
    {
        prefs = preferences;
        this.save = save;
        prefs.Following = (prefs.Following ?? []).Where(ScoreBoard.Valid).DistinctBy(ScoreBoard.Key).ToList();
        DrawSwitches();
        DrawFollowing();
        Restart();
    }

    internal void Stop()
    {
        refresh.Stop();
        rotation.Stop();
        typing.Stop();
        talk.Stop();
        loading?.Cancel();
        lookup?.Cancel();
        download?.Cancel();
        listening?.Cancel();
        loading = lookup = download = listening = null;
        speaker.Dispose();
        commentary.Clear();
        ScoreAlert.CloseAll();
    }

    internal void NextCard()
    {
        if (cards.Count < 2) return;
        index = (index + 1) % cards.Count;
        ShowCard();
    }

    // Turns spoken commentary on or off. Turning it off stops any speech at once.
    internal void SetCommentary(bool on)
    {
        bool changed = prefs.Commentary != on;
        prefs.Commentary = on;
        if (changed) save?.Invoke();
        DrawSwitches();
        ApplyCommentary();
        if (changed) CommentaryChanged?.Invoke(on);
    }

    // Following and the switches

    private void EnabledClick(object sender, RoutedEventArgs e)
    {
        prefs.Enabled = EnabledBox.IsChecked == true;
        save?.Invoke();
        DrawSwitches();
        Restart();
        ApplyCommentary();
    }

    private void CommentaryClick(object sender, RoutedEventArgs e) => SetCommentary(CommentaryBox.IsChecked == true);

    private void DrawSwitches()
    {
        EnabledBox.IsChecked = prefs.Enabled;
        CommentaryBox.IsChecked = prefs.Commentary;
        CommentaryBox.IsEnabled = prefs.Enabled;
        CommentaryHint.Text = !prefs.Enabled ? "Turn on Live scores to hear commentary."
            : speechFailed ? "Windows could not speak on this PC. Check that a voice and a sound device are available."
            : "Hear each ball and each goal of your live matches while you work, your own teams first.";
    }

    private void FollowClick(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is ScoreRow row) SetFollowing(row.Follow, !row.Following);
    }

    private void UnfollowClick(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is ScoreRow row) SetFollowing(row.Follow, false);
    }

    private void SuggestionClick(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is ScoreRow row) SetFollowing(row.Follow, true);
    }

    private bool IsFollowing(ScoreFollow follow) =>
        prefs.Following.Any(other => ScoreBoard.Key(other) == ScoreBoard.Key(follow));

    private void SetFollowing(ScoreFollow follow, bool on)
    {
        prefs.Following.RemoveAll(other => ScoreBoard.Key(other) == ScoreBoard.Key(follow));
        if (on) prefs.Following.Add(follow);
        save?.Invoke();
        foreach (ScoreRow row in Results.Items) row.Following = IsFollowing(row.Follow);
        DrawFollowing();
        matches = matches.Where(match => prefs.Following.Any(match.Involves)).ToList();
        UpdateCards();
        Restart();
    }

    private void DrawFollowing()
    {
        FollowList.ItemsSource = prefs.Following.Select(follow => new ScoreRow(follow, true)).ToList();
        FollowCount.Text = prefs.Following.Count == 0 ? "" : prefs.Following.Count.ToString();
        Welcome.Visibility = prefs.Following.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // Search

    private void SearchChanged(object sender, TextChangedEventArgs e)
    {
        shown = PageSize;
        typing.Stop();
        lookup?.Cancel();
        string text = SearchBox.Text.Trim();
        if (text.Length > 0) _ = LoadCatalogAsync();
        if (text.Length > 2) typing.Start();
        DrawResults();
    }

    private void ClearClick(object sender, RoutedEventArgs e)
    {
        SearchBox.Clear();
        SearchBox.Focus();
    }

    private void FilterClick(object sender, RoutedEventArgs e) => DrawResults();

    private void MoreClick(object sender, RoutedEventArgs e)
    {
        shown += PageSize;
        DrawResults();
    }

    private void RetryClick(object sender, RoutedEventArgs e) => _ = LoadCatalogAsync();

    private async Task LoadCatalogAsync()
    {
        if (catalog.Loaded || catalogBusy) return;
        catalogBusy = true;
        catalogFailed = false;
        DrawResults();
        var request = download = new CancellationTokenSource();
        bool loaded = await catalog.LoadAsync(request.Token);
        catalogBusy = false;
        catalogFailed = !loaded && !request.IsCancellationRequested;
        DrawResults();
    }

    // Runs when typing pauses: asks ESPN's own search for anything the downloaded lists do not have.
    private async void SearchOnline(object? sender, EventArgs e)
    {
        typing.Stop();
        var request = lookup = new CancellationTokenSource();
        var found = await ScoreFeed.SearchAsync(SearchBox.Text, request.Token);
        if (lookup != request || found.Count == 0) return;
        catalog.Add(found);
        DrawResults();
    }

    private void DrawResults()
    {
        string text = SearchBox.Text.Trim();
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearButton.Visibility = SearchBox.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        Finder.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (text.Length == 0)
        {
            Results.ItemsSource = null;
            return;
        }

        string? sport = FootballChip.IsChecked == true ? "Soccer" : CricketChip.IsChecked == true ? "Cricket" : null;
        var found = catalog.Search(text, sport, shown + 1);
        Results.ItemsSource = found.Take(shown).Select(entry => new ScoreRow(entry.Follow, IsFollowing(entry.Follow))).ToList();
        MoreButton.Visibility = found.Count > shown ? Visibility.Visible : Visibility.Collapsed;
        RetryButton.Visibility = catalogFailed ? Visibility.Visible : Visibility.Collapsed;
        FinderNote.Text = catalogBusy ? "Loading every team and league…"
            : catalogFailed ? "The full team list could not be loaded. Check your connection and try again."
            : found.Count == 0 ? "No team or league matches that search." : "";
        FinderNote.Visibility = FinderNote.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    // Matches

    private void RefreshClick(object sender, RoutedEventArgs e) => Restart();

    private void Restart()
    {
        refresh.Stop();
        loading?.Cancel();
        loading = null;
        if (prefs.Enabled && prefs.Following.Count > 0)
        {
            _ = RefreshAsync();
            return;
        }
        matches = [];
        feedNote = "";
        DrawMatches();
        UpdateCards();
    }

    private async Task RefreshAsync()
    {
        refresh.Stop();
        loading?.Cancel();
        var request = loading = new CancellationTokenSource();
        var following = prefs.Following.ToList();
        if (feedNote == "") feedNote = "Loading…";
        DrawMatches();

        var update = await loader.LoadAsync(following, request.Token);
        if (loading != request) return;
        loading = null;
        var now = DateTimeOffset.Now;
        if (update.Failed) feedNote = "Can't reach ESPN. Trying again soon.";
        else
        {
            matches = ScoreBoard.Followed(update.Matches, following, now);
            feedNote = $"Updated {now:t}";
            AnnounceStarts(now);
        }
        DrawMatches();
        UpdateCards();
        refresh.Interval = ScoreBoard.RefreshDelay(matches, now);
        refresh.Start();
        _ = TalkAsync();
    }

    // Shows the match-start popup the first time a followed match is seen live.
    private void AnnounceStarts(DateTimeOffset now)
    {
        var started = new List<ScoreMatch>();
        foreach (var match in matches)
        {
            states.TryGetValue(match.Id, out string? before);
            if (match.Live && alerted.Add(match.Id) && ScoreBoard.StartedNow(match, before, now)) started.Add(match);
        }
        states = matches.ToDictionary(match => match.Id, match => match.State);
        ScoreAlert.Announce(started.Select(match => match.ToCard()));
    }

    private void DrawMatches()
    {
        Fill(LiveGroup, LiveList, matches.Where(match => match.Live).ToList());
        Fill(NextGroup, NextList, matches.Where(match => match.State == "pre").Take(10).ToList());
        Fill(DoneGroup, DoneList, matches.Where(match => match.State == "post").Take(8).ToList());
        FeedNote.Text = feedNote;
        RefreshButton.IsEnabled = prefs.Enabled && prefs.Following.Count > 0 && loading is null;
        MatchNote.Text = !prefs.Enabled ? "Live scores are off. Turn them on to see your matches here."
            : prefs.Following.Count == 0 ? "Matches for the teams and leagues you follow will appear here."
            : matches.Count > 0 ? ""
            : loading is null ? "No matches found right now for what you follow." : "Loading matches…";
        MatchNote.Visibility = MatchNote.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private static void Fill(StackPanel group, ItemsControl list, List<ScoreMatch> rows)
    {
        list.ItemsSource = rows;
        group.Visibility = rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    // The widget card

    private void UpdateCards()
    {
        var before = cards.Select(match => match.Id).ToList();
        cards = ScoreBoard.WidgetCards(matches, DateTimeOffset.Now);
        // Stay on the same match while the line-up is unchanged; a new line-up starts from the top, live matches first.
        if (!cards.Select(match => match.Id).SequenceEqual(before)) index = 0;
        ShowCard();
    }

    private void ShowCard()
    {
        rotation.Stop();
        if (cards.Count > 1) rotation.Start();
        shownCard = CurrentCard();
        CardChanged?.Invoke(shownCard);
    }

    private ScoreCard? CurrentCard() =>
        cards.Count == 0 ? null : cards[index].ToCard(commentary.Detail(cards[index].Id));

    // Spoken commentary

    private bool Talking => prefs.Enabled && prefs.Commentary;

    // Starts listening when commentary is wanted; otherwise stops the polling and any speech at once.
    private void ApplyCommentary()
    {
        if (Talking)
        {
            talk.Start();
            _ = TalkAsync();
            return;
        }
        talk.Stop();
        listening?.Cancel();
        listening = null;
        speaker.Stop();
        commentary.Clear();
        if (!Equals(shownCard, CurrentCard())) ShowCard();
    }

    // Asks what is new in the live matches and says it. Runs after every score refresh and, while a match is live,
    // every few seconds in between. With nothing live it makes no requests.
    private async Task TalkAsync()
    {
        if (!Talking || talkBusy) return;
        talkBusy = true;
        var request = listening ??= new CancellationTokenSource();
        var lines = await commentary.PollAsync(matches, prefs.Following, request.Token);
        talkBusy = false;
        if (request.IsCancellationRequested || !Talking) return;
        foreach (string line in lines) speaker.Say(line);
        if (matches.Any(match => match.Live)) talk.Start();
        else talk.Stop();
        var card = CurrentCard();
        if (Equals(card, shownCard)) return;
        shownCard = card;
        CardChanged?.Invoke(card);
    }
}

// A team or league as shown in the search results, the Following list and the suggestions.
internal sealed class ScoreRow(ScoreFollow follow, bool following) : INotifyPropertyChanged
{
    private bool following = following;

    public event PropertyChangedEventHandler? PropertyChanged;

    public ScoreFollow Follow { get; } = follow;
    public string Detail { get; } = ScoreCatalog.Describe(follow);

    public bool Following
    {
        get => following;
        set
        {
            following = value;
            PropertyChanged?.Invoke(this, new(nameof(Following)));
        }
    }
}
