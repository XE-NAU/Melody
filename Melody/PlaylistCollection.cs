using System.Text.Json.Serialization;
using Entry = Melody.TrackShelfState.Entry;

namespace Melody;

internal sealed class PlaylistCollection : IJsonOnDeserialized
{
    public sealed class Playlist
    {
        public string Name { get; set; } = "";
        public List<Entry> Tracks { get; set; } = [];
    }

    public List<Playlist> Items { get; set; } = [];

    internal Playlist? Create(string? name)
    {
        var playlist = new Playlist();
        if (!Rename(playlist, name)) return null;
        Items.Add(playlist);
        return playlist;
    }

    internal bool Rename(Playlist playlist, string? name)
    {
        name = name?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > 80 || name.Any(char.IsControl) ||
            Items.Any(p => p != playlist && string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
            return false;
        playlist.Name = name;
        return true;
    }

    internal static Entry? Song(Entry? item) =>
        item != null && TrackShelfState.Create(item.Title, item.Link) is { } track &&
        track.Link.Contains("/watch?v=", StringComparison.Ordinal) ? track : null;

    // YouTube and YouTube Music share the same video IDs.
    private static string VideoId(Entry song) => song.Link[(song.Link.IndexOf('=') + 1)..];

    internal bool Add(Playlist playlist, Entry item)
    {
        if (!Items.Contains(playlist) || Song(item) is not { } song) return false;
        var id = VideoId(song);
        if (playlist.Tracks.Any(track => VideoId(track) == id)) return false;
        playlist.Tracks.Add(song);
        return true;
    }

    void IJsonOnDeserialized.OnDeserialized()
    {
        var loaded = Items;
        Items = [];
        foreach (var item in loaded ?? [])
        {
            if (item == null || Create(item.Name) is not { } playlist) continue;
            var seen = new HashSet<string>();
            foreach (var entry in item.Tracks ?? [])
                if (Song(entry) is { } song && seen.Add(VideoId(song)))
                    playlist.Tracks.Add(song);
        }
    }
}
