using System.Text.Json.Serialization;

namespace Melody;

internal sealed class TrackShelfState : IJsonOnDeserialized
{
    public sealed record Entry(string Title, string Link);

    public List<Entry> Queue { get; set; } = [];
    public List<Entry> Favorites { get; set; } = [];

    void IJsonOnDeserialized.OnDeserialized() => Normalize();

    internal void Normalize()
    {
        Queue = Clean(Queue);
        Favorites = Clean(Favorites);
    }

    private static List<Entry> Clean(List<Entry>? entries)
    {
        var seen = new HashSet<string>();
        var clean = new List<Entry>();
        foreach (var entry in entries ?? [])
            if (entry != null && Create(entry.Title, entry.Link) is { } item && seen.Add(item.Link))
                clean.Add(item);
        return clean;
    }

    internal static Entry? Create(string? title, string? link)
    {
        if (!TryNormalize(link, out var normalized)) return null;
        title = title?.Trim();
        if (string.IsNullOrEmpty(title) || title.Contains("://", StringComparison.Ordinal))
        {
            var kind = normalized.Contains("/playlist?", StringComparison.Ordinal) ? "Playlist" : "Track";
            title = $"{kind} · {normalized[(normalized.IndexOf('=') + 1)..]}";
        }
        return new Entry(title, normalized);
    }

    internal static bool MatchesPlayback(string canonicalLink, string? videoId, string? playlistId)
    {
        var playlist = canonicalLink.Contains("/playlist?", StringComparison.Ordinal);
        return canonicalLink[(canonicalLink.IndexOf('=') + 1)..] == (playlist ? playlistId : videoId);
    }

    internal static bool TryNormalize(string? url, out string normalized)
    {
        normalized = "";
        url = url?.Trim();
        if (string.IsNullOrEmpty(url) || url.Contains('\\') || url.Any(char.IsControl) ||
            !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !uri.IsDefaultPort || uri.UserInfo.Length != 0 ||
            uri.Host is not ("youtube.com" or "www.youtube.com" or "m.youtube.com" or "music.youtube.com" or "youtu.be"))
            return false;

        var origin = uri.Host == "music.youtube.com" ? "https://music.youtube.com" : "https://www.youtube.com";
        var path = uri.AbsolutePath.TrimEnd('/');
        string? video = null, playlist = null;
        if (uri.Host == "youtu.be")
            video = path.TrimStart('/');
        else if (path.StartsWith("/shorts/", StringComparison.Ordinal))
            video = path["/shorts/".Length..];
        else if (path is "/watch" or "/playlist")
        {
            foreach (var field in uri.Query.TrimStart('?').Split('&'))
            {
                if (field.StartsWith("v=", StringComparison.Ordinal) && path == "/watch")
                {
                    if (video != null) return false;
                    video = field[2..];
                }
                else if (field.StartsWith("list=", StringComparison.Ordinal))
                {
                    if (playlist != null) return false;
                    playlist = field[5..];
                }
            }
        }

        // A track shared from a playlist stays a single queue item. Never carry share tokens or playback context.
        if (video != null)
        {
            if (video.Length != 11 || !video.All(IsIdCharacter)) return false;
            normalized = $"{origin}/watch?v={video}";
        }
        else
        {
            if (playlist is not { Length: >= 2 and <= 128 } || !playlist.All(IsIdCharacter)) return false;
            normalized = $"{origin}/playlist?list={playlist}";
        }
        return true;
    }

    private static bool IsIdCharacter(char c) => char.IsAsciiLetterOrDigit(c) || c is '-' or '_';
}
