using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Melody;

internal sealed class Settings
{
    private static readonly string DataRoot = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    public static string FilePath => Path.Combine(DataRoot, "Melody", "settings.json");
    internal static string ExistingPath(string root, string name)
    {
        var current = Path.Combine(root, "Melody", name);
        var previous = Path.Combine(root, "Melo", name);
        return !File.Exists(current) && File.Exists(previous) ? previous : current;
    }

    public double? Left { get; set; }
    public double? Top { get; set; }
    public bool Pinned { get; set; }
    public bool WidgetVisible { get; set; } = true;
    public double WidgetOpacity { get; set; } = 0.84;
    public string WidgetView { get; set; } = "Full";
    public string WidgetStyle { get; set; } = "Card";
    public string NotchFocus { get; set; } = "Auto";
    public bool NotchAbove { get; set; } = true;
    public double NotchOpacity { get; set; } = 0.62;
    public double WidgetScale { get; set; } = 1;
    public double WindowPictureStrength { get; set; } = 0.35;
    public bool TrayHintShown { get; set; }
    public bool Light { get; set; }
    public string Scene { get; set; } = "Cover";
    public string? Clip { get; set; }
    public string? DownloadFolder { get; set; }
    public double Volume { get; set; } = 0.8;
    public RepeatMode Repeat { get; set; }
    public bool Shuffle { get; set; }
    public ScorePreferences Scores { get; set; } = new();
    public ReminderPreferences Reminders { get; set; } = new();
    public ClipboardPreferences Clipboard { get; set; } = new();
    public PlaylistCollection Playlists { get; set; } = new();

    // Only read, to carry songs kept in version 3 into a playlist. It is never written back.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TrackShelfState? Shelf { get; set; }

    public static bool IsFileError(Exception error) =>
        error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException;

    // Settings saved by older versions load as they are; sections that no longer exist are ignored.
    public static Settings Load(string path)
    {
        if (!File.Exists(path)) return new Settings();
        var settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path))
            ?? throw new InvalidDataException("The settings file is empty.");
        settings.Scores ??= new();
        settings.Scores.Following ??= [];
        settings.Playlists ??= new();
        settings.Reminders ??= new();
        settings.Clipboard ??= new();
        if (settings.WidgetStyle is not ("Card" or "Notch")) settings.WidgetStyle = "Card";
        if (settings.NotchFocus is not ("Auto" or "Music" or "Timer" or "Score")) settings.NotchFocus = "Auto";
        settings.NotchOpacity = double.IsFinite(settings.NotchOpacity) ? Math.Clamp(settings.NotchOpacity, .2, 1) : .62;
        settings.KeepEarlierSongs();
        settings.WidgetOpacity = Math.Clamp(settings.WidgetOpacity, .45, 1);
        settings.WidgetScale = double.IsFinite(settings.WidgetScale) ? Math.Clamp(settings.WidgetScale, .6, 1.5) : 1;
        settings.WindowPictureStrength = double.IsFinite(settings.WindowPictureStrength)
            ? Math.Clamp(settings.WindowPictureStrength, .1, 1) : .35;
        if (settings.WidgetView is not ("Full" or "Music" or "Scores")) settings.WidgetView = "Full";
        settings.Volume = double.IsFinite(settings.Volume) ? Math.Clamp(settings.Volume, 0, 1) : .8;
        if (!Enum.IsDefined(settings.Repeat)) settings.Repeat = RepeatMode.Off;
        if (settings.Scene is not ("Cover" or "Vinyl" or "Buddy" or "Clip")) settings.Scene = "Cover";
        if (!ValidFolder(settings.DownloadFolder)) settings.DownloadFolder = null;
        return settings;
    }

    // Version 3 kept saved and queued songs in their own list. They become a playlist so nothing is lost.
    private void KeepEarlierSongs()
    {
        var songs = (Shelf?.Favorites ?? []).Concat(Shelf?.Queue ?? [])
            .Where(entry => PlaylistCollection.Song(entry) != null).ToList();
        Shelf = null;
        if (songs.Count == 0) return;
        var playlist = Playlists.Create("Saved songs");
        for (int copy = 2; playlist == null && copy < 100; copy++) playlist = Playlists.Create($"Saved songs {copy}");
        if (playlist == null) return;
        foreach (var song in songs) Playlists.Add(playlist, song);
    }

    internal static bool ValidFolder(string? folder) => !string.IsNullOrWhiteSpace(folder) &&
        folder.IndexOfAny(Path.GetInvalidPathChars()) < 0 && Path.IsPathFullyQualified(folder);

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath + ".tmp", JsonSerializer.Serialize(this));
        File.Move(FilePath + ".tmp", FilePath, true);
    }
}
