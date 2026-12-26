using Windows.Media;
using Windows.Media.Control;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;

namespace Melody;

internal sealed class BrowserMedia
{
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private Dictionary<Session, string> _ids = [];

    public async Task<IReadOnlyList<MediaSource>> RefreshAsync()
    {
        var manager = _manager ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        var current = manager.GetCurrentSession();
        var ids = new Dictionary<Session, string>();
        var sources = new List<MediaSource>();

        foreach (var session in manager.GetSessions())
        {
            if (PlayerName(session.SourceAppUserModelId) is not { } app)
                continue;

            // GSMTC exposes no session ID. Retain live session identities, never match by track or app.
            if (!_ids.TryGetValue(session, out var id))
                id = Guid.NewGuid().ToString("N");
            ids.Add(session, id);

            var media = await session.TryGetMediaPropertiesAsync();
            var info = session.GetPlaybackInfo();
            var playing = info?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            var source = new MediaSource(session, id, app, media?.Title ?? "", media?.Artist ?? "", playing,
                info?.Controls.IsRepeatEnabled == true ? info.AutoRepeatMode : null,
                info?.Controls.IsPlaybackPositionEnabled == true);
            if (session.Equals(current))
                sources.Insert(0, source);
            else
                sources.Add(source);
        }

        _ids = ids;
        return sources.OrderByDescending(source => source.Playing)
            .ThenByDescending(source => source.App == "Metrolist" && source.Title.Length > 0).ToArray();
    }

    internal static string? PlayerName(string appId)
    {
        var name = appId[(appId.LastIndexOf('\\') + 1)..].Split('_', '!')[0].ToLowerInvariant();
        if (name is "metrolist" or "metrolist.exe" or "metrolist desktop" or "metrolist-desktop" or "com.metrolist"
            || name.StartsWith("com.metrolist.", StringComparison.Ordinal)) return "Metrolist";
        return name switch
        {
            "msedge" or "msedge.exe" or "microsoft edge" or "microsoft.microsoftedge" => "Edge",
            "chrome" or "chrome.exe" or "google chrome" or "google.chrome" => "Chrome",
            "firefox" or "firefox.exe" or "mozilla firefox" or "mozilla.firefox" => "Firefox",
            "brave" or "brave.exe" or "bravebrowser" => "Brave",
            "opera" or "opera.exe" or "operastable" or "operagxstable" or "opera gx" => "Opera",
            "vivaldi" or "vivaldi.exe" => "Vivaldi",
            _ => null
        };
    }
}

internal sealed class MediaSource(Session session, string id, string app, string title, string artist, bool playing,
    MediaPlaybackAutoRepeatMode? repeat, bool canSeek)
{
    public string Id { get; } = id;
    public string App { get; } = app;
    public string Title { get; } = title;
    public string Artist { get; } = artist;
    public bool Playing { get; } = playing;
    public MediaPlaybackAutoRepeatMode? Repeat { get; } = repeat;
    public bool CanSeek { get; } = canSeek;
    public GlobalSystemMediaTransportControlsSessionTimelineProperties Timeline { get; } = session.GetTimelineProperties();

    public async Task<bool> ToggleAsync() => await session.TryTogglePlayPauseAsync();
    public async Task<bool> PauseAsync() => await session.TryPauseAsync();
    public async Task<bool> NextAsync() => await session.TrySkipNextAsync();
    public async Task<bool> PreviousAsync() => await session.TrySkipPreviousAsync();
    public async Task<bool> SeekAsync(TimeSpan position) => await session.TryChangePlaybackPositionAsync(position.Ticks);
    public async Task<bool> RepeatAsync(MediaPlaybackAutoRepeatMode mode) => await session.TryChangeAutoRepeatModeAsync(mode);
}
