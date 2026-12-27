using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace Melody;

internal static class GuestCatalog
{
    internal sealed record Track(string Id, string Title, string Artist, string Duration, Uri? Thumbnail);
    internal sealed record Page(IReadOnlyList<Track> Items, string? Next);

    private const string Api = "https://music.youtube.com/youtubei/v1/";
    private const string Endpoint = Api + "search";
    private const string Songs = "EgWKAQIIAWoKEAkQBRAKEAMQBA%3D%3D";
    private const string Videos = "EgWKAQIQAWoSEA4QCRADEAQQBRAKEBUQEBAR";
    private static readonly object Context = new
    {
        client = new { clientName = "WEB_REMIX", clientVersion = "1.20230724.00.00", hl = "en" }
    };
    // A radio mix is about 0.5 MB of compact JSON (1.8 MB pretty-printed), so the cap is generous.
    private static readonly HttpClient Client = new(new HttpClientHandler
    {
        UseCookies = false, AllowAutoRedirect = false, MaxConnectionsPerServer = 6
    })
    {
        Timeout = TimeSpan.FromSeconds(18),
        MaxResponseContentBufferSize = 8 * 1024 * 1024
    };

    internal static bool IsVideoId(string? id) =>
        id is { Length: 11 } && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    internal static async Task<IReadOnlyList<Track>> SearchAsync(string query, CancellationToken token) =>
        (await SearchPageAsync(query, false, null, token).ConfigureAwait(false)).Items;

    internal static async Task<Page> SearchPageAsync(string query, bool videos, string? continuation, CancellationToken token)
    {
        var context = new { client = new { clientName = "WEB_REMIX", clientVersion = "1.20230724.00.00", hl = "en" } };
        string url = continuation == null ? Endpoint : Endpoint + "?continuation=" + Uri.EscapeDataString(continuation);
        string json = continuation == null
            ? JsonSerializer.Serialize(new { context, query, @params = videos ? Videos : Songs })
            : JsonSerializer.Serialize(new { context });
        using var body = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await Client.PostAsync(url, body, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var bytes = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return Parse(bytes);
    }

    internal static Page Parse(ReadOnlyMemory<byte> data)
    {
        using var document = JsonDocument.Parse(data);
        var root = document.RootElement;
        var shelf = root.Field("continuationContents").Field("musicShelfContinuation");
        if (shelf.ValueKind != JsonValueKind.Object)
        {
            var sections = root.Field("contents").Field("tabbedSearchResultsRenderer").Array("tabs")
                .FirstOrDefault().Field("tabRenderer").Field("content").Field("sectionListRenderer");
            if (sections.Field("contents").ValueKind != JsonValueKind.Array) throw new JsonException();
            shelf = sections.Array("contents").Select(section => section.Field("musicShelfRenderer"))
                .FirstOrDefault(item => item.ValueKind == JsonValueKind.Object);
            if (shelf.ValueKind == JsonValueKind.Undefined) return new Page([], null);
        }

        var items = new List<Track>();
        foreach (var row in shelf.Array("contents"))
        {
            var item = row.Field("musicResponsiveListItemRenderer");
            var id = item.Field("playlistItemData").Text("videoId");
            if (id.Length != 11 || !id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) continue;
            var columns = item.Array("flexColumns");
            if (columns.Length < 2) continue;
            string title = ColumnText(columns[0]);
            if (title.Length == 0) continue;
            var details = ColumnText(columns[1]).Split('•', StringSplitOptions.TrimEntries);
            string artist = details[0].Length > 0 ? details[0] : "Unknown artist";
            string duration = details[^1];
            if (!duration.Contains(':') || !duration.All(c => char.IsAsciiDigit(c) || c == ':')) duration = "";
            string image = item.Field("thumbnail").Field("musicThumbnailRenderer").Field("thumbnail")
                .Array("thumbnails").LastOrDefault().Text("url");
            items.Add(new Track(id, title, artist, duration, SafeThumbnail(image)));
        }

        string next = shelf.Array("continuations").FirstOrDefault().Field("nextContinuationData").Text("continuation");
        return new Page(items.DistinctBy(track => track.Id).ToArray(), next.Length > 0 ? next : null);
    }

    internal static Task<byte[]> ReadThumbnailAsync(Uri thumbnail, CancellationToken token) =>
        Client.GetByteArrayAsync(thumbnail, token);

    // Search-box suggestions. They are a nicety, so a network or server problem just means "no suggestions".
    internal static async Task<IReadOnlyList<string>> SuggestAsync(string input, CancellationToken token)
    {
        input = input?.Trim() ?? "";
        if (input.Length == 0) return [];
        try
        {
            return ParseSuggestions(await PostAsync("music/get_search_suggestions", new { context = Context, input }, token)
                .ConfigureAwait(false));
        }
        catch (Exception error) when (IsServiceFailure(error, token))
        {
            return [];
        }
    }

    internal static IReadOnlyList<string> ParseSuggestions(ReadOnlyMemory<byte> json)
    {
        using var document = JsonDocument.Parse(json);
        var found = new List<string>();
        foreach (var section in document.RootElement.Array("contents"))
            foreach (var row in section.Field("searchSuggestionsSectionRenderer").Array("contents"))
            {
                // Other row kinds here are artist and song cards, not text suggestions.
                string text = RunsText(row.Field("searchSuggestionRenderer").Field("suggestion"));
                if (text.Length > 0 && !found.Contains(text, StringComparer.OrdinalIgnoreCase)) found.Add(text);
            }
        return found.Take(8).ToArray();
    }

    // The automatic mix YouTube Music builds around one song (about 50 tracks).
    internal static async Task<IReadOnlyList<Track>> RadioAsync(string videoId, CancellationToken token)
    {
        if (!IsVideoId(videoId)) throw new AudioException("That song link isn't valid.");
        try
        {
            var payload = new { context = Context, videoId, playlistId = "RDAMVM" + videoId, isAudioOnly = true };
            var tracks = ParseRadio(await PostAsync("next", payload, token).ConfigureAwait(false)).ToList();
            int seed = tracks.FindIndex(track => track.Id == videoId);
            if (seed > 0)
            {
                var first = tracks[seed];
                tracks.RemoveAt(seed);
                tracks.Insert(0, first);
            }
            return tracks;
        }
        catch (Exception error) when (IsServiceFailure(error, token))
        {
            throw new AudioException("Couldn't load the mix. Check your connection.", error);
        }
    }

    internal static IReadOnlyList<Track> ParseRadio(ReadOnlyMemory<byte> json)
    {
        using var document = JsonDocument.Parse(json);
        var panel = document.RootElement.Field("contents").Field("singleColumnMusicWatchNextResultsRenderer")
            .Field("tabbedRenderer").Field("watchNextTabbedResultsRenderer").Array("tabs").FirstOrDefault()
            .Field("tabRenderer").Field("content").Field("musicQueueRenderer").Field("content")
            .Field("playlistPanelRenderer");

        var items = new List<Track>();
        foreach (var row in panel.Array("contents"))
        {
            var item = row.Field("playlistPanelVideoRenderer");
            // Songs that also have a music video arrive wrapped.
            if (item.ValueKind != JsonValueKind.Object)
                item = row.Field("playlistPanelVideoWrapperRenderer").Field("primaryRenderer").Field("playlistPanelVideoRenderer");
            string id = item.Text("videoId");
            if (!IsVideoId(id)) continue;
            string title = RunsText(item.Field("title"));
            if (title.Length == 0) continue;

            // The byline reads "Artist • Album • Year" for songs and "Artist • views • likes" for videos.
            string byline = RunsText(item.Field("longBylineText"));
            if (byline.Length == 0) byline = RunsText(item.Field("shortBylineText"));
            string artist = byline.Split('•', StringSplitOptions.TrimEntries)[0];
            if (artist.Length == 0) artist = "Unknown artist";
            string duration = RunsText(item.Field("lengthText"));
            if (!duration.Contains(':') || !duration.All(c => char.IsAsciiDigit(c) || c == ':')) duration = "";

            // Sizes are listed smallest first. Take the first that is big enough to look sharp, not the 850 px one.
            var images = item.Field("thumbnail").Array("thumbnails");
            var image = images.FirstOrDefault(entry =>
                entry.Field("width") is { ValueKind: JsonValueKind.Number } width && width.TryGetInt32(out int pixels) && pixels >= 400);
            if (image.ValueKind != JsonValueKind.Object) image = images.LastOrDefault();
            items.Add(new Track(id, title, artist, duration, SafeThumbnail(image.Text("url"))));
        }
        return items.DistinctBy(track => track.Id).ToArray();
    }

    // Saved queue and favorite entries only keep "Song — Artist" and a link; this turns one back into a track.
    internal static Track? FromEntry(TrackShelfState.Entry entry)
    {
        if (entry == null || TrackShelfState.Create(entry.Title, entry.Link) is not { } clean) return null;
        int at = clean.Link.IndexOf("/watch?v=", StringComparison.Ordinal);
        if (at < 0) return null;
        string id = clean.Link[(at + "/watch?v=".Length)..];
        if (!IsVideoId(id)) return null;

        string title = clean.Title, artist = "";
        int dash = title.LastIndexOf(" — ", StringComparison.Ordinal);
        if (dash > 0 && dash + 3 < title.Length)
        {
            artist = title[(dash + 3)..].Trim();
            title = title[..dash].Trim();
        }
        return new Track(id, title, artist, "", new Uri($"https://i.ytimg.com/vi/{id}/hqdefault.jpg"));
    }

    internal static TrackShelfState.Entry ToEntry(Track track) =>
        new(string.IsNullOrWhiteSpace(track.Artist) ? track.Title : $"{track.Title} — {track.Artist}",
            $"https://www.youtube.com/watch?v={track.Id}");

    private static async Task<byte[]> PostAsync(string endpoint, object payload, CancellationToken token)
    {
        using var body = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        using var response = await Client.PostAsync(Api + endpoint + "?prettyPrint=false", body, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var bytes = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return bytes;
    }

    // True for network, server and bad-reply problems. HttpClient reports its own timeout as a cancellation,
    // so a cancellation only counts as the caller's when the caller's token was really cancelled.
    private static bool IsServiceFailure(Exception error, CancellationToken token) =>
        error is HttpRequestException or JsonException ||
        (error is OperationCanceledException && !token.IsCancellationRequested);

    private static Uri? SafeThumbnail(string image) =>
        Uri.TryCreate(image, UriKind.Absolute, out var thumbnail) &&
        thumbnail.Scheme == Uri.UriSchemeHttps && thumbnail.IsDefaultPort && thumbnail.UserInfo.Length == 0 &&
        thumbnail.Host is "yt3.googleusercontent.com" or "lh3.googleusercontent.com" or "i.ytimg.com" or "i9.ytimg.com"
            ? thumbnail
            : null;

    private static string RunsText(JsonElement text) =>
        string.Concat(text.Array("runs").Select(run => run.Text("text"))).ReplaceLineEndings(" ").Trim();

    private static string ColumnText(JsonElement column) =>
        string.Concat(column.Field("musicResponsiveListItemFlexColumnRenderer").Field("text")
            .Array("runs").Select(run => run.Text("text"))).ReplaceLineEndings(" ").Trim();

    private static JsonElement Field(this JsonElement element, string key) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(key, out var value) ? value : default;

    private static JsonElement[] Array(this JsonElement element, string key) =>
        element.Field(key) is { ValueKind: JsonValueKind.Array } array ? array.EnumerateArray().ToArray() : [];

    private static string Text(this JsonElement element, string key) =>
        element.Field(key) is { ValueKind: JsonValueKind.String } text ? text.GetString()! : "";
}
