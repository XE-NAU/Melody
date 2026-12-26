using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace Melody;

internal static class GuestCatalog
{
    internal sealed record Track(string Id, string Title, string Artist, string Duration, Uri? Thumbnail);
    internal sealed record Page(IReadOnlyList<Track> Items, string? Next);

    private const string Endpoint = "https://music.youtube.com/youtubei/v1/search";
    private const string Songs = "EgWKAQIIAWoKEAkQBRAKEAMQBA%3D%3D";
    private const string Videos = "EgWKAQIQAWoSEA4QCRADEAQQBRAKEBUQEBAR";
    private static readonly HttpClient Client = new(new HttpClientHandler
    {
        UseCookies = false, AllowAutoRedirect = false, MaxConnectionsPerServer = 6
    })
    {
        Timeout = TimeSpan.FromSeconds(18),
        MaxResponseContentBufferSize = 4 * 1024 * 1024
    };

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
            if (!Uri.TryCreate(image, UriKind.Absolute, out var thumbnail) ||
                thumbnail.Scheme != Uri.UriSchemeHttps || !thumbnail.IsDefaultPort || thumbnail.UserInfo.Length != 0 ||
                thumbnail.Host is not ("yt3.googleusercontent.com" or "lh3.googleusercontent.com" or "i.ytimg.com" or "i9.ytimg.com"))
                thumbnail = null;
            items.Add(new Track(id, title, artist, duration, thumbnail));
        }

        string next = shelf.Array("continuations").FirstOrDefault().Field("nextContinuationData").Text("continuation");
        return new Page(items.DistinctBy(track => track.Id).ToArray(), next.Length > 0 ? next : null);
    }

    internal static Task<byte[]> ReadThumbnailAsync(Uri thumbnail, CancellationToken token) =>
        Client.GetByteArrayAsync(thumbnail, token);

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
