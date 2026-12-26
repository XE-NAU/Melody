using System.IO;
using System.Text.Json;

namespace Melody;

internal sealed record Routine(string Name, string Link, string Scene, bool Light, string? Wallpaper,
    string[]? Apps = null, bool Notifications = false)
{
    public static bool IsLocalApp(string? path) => !string.IsNullOrWhiteSpace(path)
        && Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\", StringComparison.Ordinal)
        && Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase)
        && path.IndexOfAny(Path.GetInvalidPathChars()) < 0;

    public bool Valid => !string.IsNullOrWhiteSpace(Name) && Link != null &&
        (Link.Length == 0 || YouTube.ValidLink(Link)) && Scene is "Vinyl" or "Buddy" or "Clip" &&
        (Apps == null || Apps.Length <= 10 && Apps.All(IsLocalApp));
}
internal sealed record WallpaperChange(string Before, string Applied);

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
    public ScorePreferences Scores { get; set; } = new();
    public ReminderPreferences Reminders { get; set; } = new();
    public TrackShelfState Shelf { get; set; } = new();
    public PlaylistCollection Playlists { get; set; } = new();
    public bool Light { get; set; }
    public string Scene { get; set; } = "Vinyl";
    public string? Clip { get; set; }
    public List<Routine> Routines { get; set; } = [];
    public WallpaperChange? PendingRestore { get; set; }

    public static bool IsFileError(Exception error) =>
        error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException;

    public static Settings Load(string path)
    {
        if (!File.Exists(path)) return new Settings();
        var settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path));
        if (settings?.Routines is null || settings.Routines.Any(r => r is null || !r.Valid) ||
            settings.Scores is null || settings.Shelf is null || settings.Playlists is null || settings.Reminders?.Items == null ||
            settings.Reminders.Items.Any(r => r is null || string.IsNullOrWhiteSpace(r.Message) ||
                !Reminder.ValidInterval(r.IntervalMinutes)))
            throw new InvalidDataException("Invalid Melody settings or routine.");
        settings.WidgetOpacity = Math.Clamp(settings.WidgetOpacity, .45, 1);
        return settings;
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath + ".tmp", JsonSerializer.Serialize(this));
        File.Move(FilePath + ".tmp", FilePath, true);
    }
}

internal static class YouTube
{
    public static bool ValidLink(string? text) =>
        Uri.TryCreate(text, UriKind.Absolute, out var url) &&
        url.Scheme == Uri.UriSchemeHttps && url.IsDefaultPort && url.UserInfo.Length == 0 &&
        url.Host is "youtube.com" or "www.youtube.com" or "music.youtube.com" or "m.youtube.com" or "youtu.be" &&
        (url.AbsolutePath.Length > 1 || url.Host == "music.youtube.com");
}

internal sealed class SleepTimer
{
    public DateTimeOffset? Deadline { get; private set; }
    public string? Target { get; private set; }

    public void Start(DateTimeOffset now, int minutes, string target)
    {
        if (minutes is < 1 or > 1440) throw new ArgumentOutOfRangeException(nameof(minutes));
        Target = target;
        Deadline = now.AddMinutes(minutes);
    }

    public void Cancel()
    {
        Deadline = null;
        Target = null;
    }

    public string? TakeExpired(DateTimeOffset now)
    {
        if (Deadline is null || now < Deadline) return null;
        var target = Target;
        Cancel();
        return target;
    }
}
