using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Track = Melody.GuestCatalog.Track;

namespace Melody;

public partial class SearchPage : UserControl
{
    private readonly DispatcherTimer typing = new() { Interval = TimeSpan.FromMilliseconds(220) };
    private CancellationTokenSource? search;
    private CancellationTokenSource? suggesting;
    private string query = "";
    private string? next;
    private bool videos;
    private bool quiet;

    internal event Action<Track>? PlayRequested;
    internal event Action<Track>? QueueRequested;
    internal event Action<Track, FrameworkElement>? PlaylistRequested;

    public SearchPage()
    {
        InitializeComponent();
        typing.Tick += (_, _) => LoadSuggestions();
        Results.PlayRequested += index => PlayRequested?.Invoke(Results.Tracks[index]);
        Results.QueueRequested += track => QueueRequested?.Invoke(track);
        Results.PlaylistRequested += (track, anchor) => PlaylistRequested?.Invoke(track, anchor);
    }

    internal void FocusSearch()
    {
        Query.Focus();
        Query.SelectAll();
    }

    internal void SetCurrent(string? id) => Results.SetCurrent(id);

    internal void Stop()
    {
        typing.Stop();
        suggesting?.Cancel();
        search?.Cancel();
    }

    private void Reset()
    {
        search?.Cancel();
        search = null;
        next = null;
        Results.Show([]);
        More.Visibility = Retry.Visibility = PageStatus.Visibility = Visibility.Collapsed;
        Explore.Visibility = Visibility.Visible;
        Status.Text = "";
    }

    private void HideSuggestions()
    {
        typing.Stop();
        suggesting?.Cancel();
        Suggestions.ItemsSource = null;
        Suggestions.Visibility = Visibility.Collapsed;
    }

    private void QueryFocusChanged(object sender, KeyboardFocusChangedEventArgs e)
    {
        Field.Stroke = Query.IsKeyboardFocused ? (Brush)FindResource("Accent") : null;
        Field.StrokeThickness = Query.IsKeyboardFocused ? 1.5 : 0;
    }

    private void QueryChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsInitialized) return;
        bool empty = Query.Text.Length == 0;
        Hint.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        Clear.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        if (quiet) return;
        if (string.IsNullOrWhiteSpace(Query.Text))
        {
            HideSuggestions();
            Reset();
            return;
        }
        typing.Stop();
        typing.Start();
    }

    private async void LoadSuggestions()
    {
        typing.Stop();
        suggesting?.Cancel();
        suggesting = new CancellationTokenSource();
        var token = suggesting.Token;
        string text = Query.Text.Trim();
        try
        {
            var found = await GuestCatalog.SuggestAsync(text, token);
            if (token.IsCancellationRequested || text != Query.Text.Trim() || !Query.IsKeyboardFocusWithin) return;
            Suggestions.ItemsSource = found.Take(7).ToArray();
            Suggestions.Visibility = found.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or JsonException or IOException)
        {
            // Suggestions are a convenience; searching still works without them.
        }
    }

    private void QueryKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) StartSearch();
        else if (e.Key == Key.Escape && Suggestions.IsVisible) HideSuggestions();
        else if (e.Key == Key.Down && Suggestions.IsVisible) FirstButton(Suggestions)?.Focus();
        else return;
        e.Handled = true;
    }

    private void SuggestionKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Up or Key.Down or Key.Escape)) return;
        e.Handled = true;
        int index = Suggestions.Items.IndexOf(((Button)sender).DataContext) + (e.Key == Key.Down ? 1 : -1);
        if (e.Key == Key.Escape || index < 0) Query.Focus();
        else if (index < Suggestions.Items.Count &&
                 Suggestions.ItemContainerGenerator.ContainerFromIndex(index) is DependencyObject row)
            FirstButton(row)?.Focus();
    }

    private static Button? FirstButton(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is Button button) return button;
            if (FirstButton(child) is { } inner) return inner;
        }
        return null;
    }

    private void SuggestionClick(object sender, RoutedEventArgs e) => SearchFor((string)((Button)sender).DataContext);

    private void GenreClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is Button button) SearchFor($"{button.Content} music");
    }

    internal void SearchFor(string text)
    {
        quiet = true;
        Query.Text = text;
        Query.CaretIndex = text.Length;
        quiet = false;
        StartSearch();
    }

    private void ClearClick(object sender, RoutedEventArgs e)
    {
        Query.Clear();
        FocusSearch();
    }

    private void SearchClick(object sender, RoutedEventArgs e) => StartSearch();

    private void FilterChanged(object sender, RoutedEventArgs e)
    {
        if (IsInitialized && !string.IsNullOrWhiteSpace(Query.Text)) StartSearch();
    }

    private void StartSearch()
    {
        HideSuggestions();
        Reset();
        query = Query.Text.Trim();
        if (query.Length == 0)
        {
            Status.Text = "Type a song, artist or album.";
            FocusSearch();
            return;
        }
        videos = Videos.IsChecked == true;
        search = new CancellationTokenSource();
        Explore.Visibility = Visibility.Collapsed;
        LoadPage();
    }

    private void MoreClick(object sender, RoutedEventArgs e) => LoadPage();

    private void RetryClick(object sender, RoutedEventArgs e)
    {
        if (query != Query.Text.Trim() || search == null) StartSearch();
        else LoadPage();
    }

    private async void LoadPage()
    {
        if (search == null) return;
        var token = search.Token;
        More.Visibility = Retry.Visibility = Visibility.Collapsed;
        if (next == null) Status.Text = "Searching…";
        else
        {
            PageStatus.Text = "Loading more…";
            PageStatus.Visibility = Visibility.Visible;
        }
        try
        {
            var page = await GuestCatalog.SearchPageAsync(query, videos, next, token);
            if (token.IsCancellationRequested) return;
            PageStatus.Visibility = Visibility.Collapsed;
            int before = Results.Count;
            Results.Add(page.Items);
            next = Results.Count > before && page.Next != next ? page.Next : null;
            More.Visibility = next == null ? Visibility.Collapsed : Visibility.Visible;
            Status.Text = Results.Count == 0
                ? $"Nothing found. Check the spelling or try {(videos ? "Songs" : "Videos")}."
                : $"{Results.Count} {(Results.Count == 1 ? "result" : "results")}";
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or JsonException or IOException)
        {
            if (token.IsCancellationRequested) return;
            if (next == null) Status.Text = "Couldn’t search. Check your connection.";
            else PageStatus.Text = "Couldn’t load more results.";
            Retry.Visibility = Visibility.Visible;
        }
    }
}
