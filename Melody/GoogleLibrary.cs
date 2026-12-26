using System.Buffers.Text;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;
using Windows.Security.Cryptography;
using Windows.Security.Cryptography.DataProtection;

namespace Melody;

internal sealed class GoogleLibrary
{
    internal enum Collection { Likes, Playlists, Tracks, Search }
    internal sealed record Entry(string Id, string Title, string Detail, bool IsPlaylist = false, bool IsMusic = false,
        string? Channel = null, string? Playlist = null, Uri? Thumbnail = null)
    {
        public string Link => "https://www.youtube.com/" + (IsPlaylist ? "playlist?list=" : "watch?v=") +
            Uri.EscapeDataString(Id) + (Playlist == null ? "" : "&list=" + Uri.EscapeDataString(Playlist));
    }
    internal sealed record Page(Entry[] Items, string? Previous, string? Next);
    private sealed record Grant(string ClientId, string? Secret, string RefreshToken);

    private const string Scope = "https://www.googleapis.com/auth/youtube.readonly";
    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = false, MaxConnectionsPerServer = 6
    })
    {
        Timeout = TimeSpan.FromSeconds(25)
    };
    private static readonly string Store = Settings.ExistingPath(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "google.dat");
    internal static readonly string ClientPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Melody", "client.json");
    private Grant? _grant;
    private string? _access;
    private DateTimeOffset _expires;

    internal bool Connected => _grant != null;
    internal bool HasSavedLogin => File.Exists(Store);

    internal async Task RestoreAsync()
    {
        if (!HasSavedLogin) return;
        try
        {
            var protectedBytes = CryptographicBuffer.CreateFromByteArray(await File.ReadAllBytesAsync(Store));
            var clear = await new DataProtectionProvider().UnprotectAsync(protectedBytes);
            CryptographicBuffer.CopyToByteArray(clear, out var bytes);
            var grant = JsonSerializer.Deserialize<Grant>(bytes);
            if (grant == null || string.IsNullOrWhiteSpace(grant.ClientId) || string.IsNullOrWhiteSpace(grant.RefreshToken))
                throw new InvalidDataException();
            _grant = grant;
        }
        catch (Exception ex) when (Settings.IsFileError(ex) || ex is CryptographicException or COMException or ArgumentException)
        {
            throw new InvalidDataException("Windows could not read the saved Google login. Disconnect and import your desktop client again.", ex);
        }
    }

    private static async Task SaveAsync(Grant grant)
    {
        try
        {
            var clear = CryptographicBuffer.CreateFromByteArray(JsonSerializer.SerializeToUtf8Bytes(grant));
            var encrypted = await new DataProtectionProvider("LOCAL=user").ProtectAsync(clear);
            CryptographicBuffer.CopyToByteArray(encrypted, out var bytes);
            Directory.CreateDirectory(Path.GetDirectoryName(Store)!);
            await File.WriteAllBytesAsync(Store + ".new", bytes);
            File.Move(Store + ".new", Store, true);
        }
        catch (Exception ex) when (Settings.IsFileError(ex) || ex is CryptographicException or COMException or ArgumentException)
        {
            throw new InvalidDataException("Windows could not protect or save your Google login. Check access to your local Melody folder.", ex);
        }
    }

    internal async Task<bool> DisconnectAsync()
    {
        var grant = _grant;
        File.Delete(Store + ".new");
        File.Delete(Store);
        _grant = null;
        _access = null;
        if (grant == null) return false;
        try
        {
            using var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = grant.RefreshToken });
            using var response = await Http.PostAsync("https://oauth2.googleapis.com/revoke", form);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) { return false; }
    }

    internal async Task ConnectAsync(string path, CancellationToken cancel)
    {
        const string invalid = "Choose the JSON downloaded for a Google OAuth Desktop app, not a web client, API key or service account.";
        if (new FileInfo(path).Length > 65536) throw new InvalidDataException(invalid);
        using var doc = JsonDocument.Parse(await File.ReadAllBytesAsync(path, cancel));
        if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("installed", out var client)
            || Text(client, "client_id") is not { } id || !id.EndsWith(".apps.googleusercontent.com", StringComparison.Ordinal))
            throw new InvalidDataException(invalid);

        // Never take authorization, exchange or redirect endpoints from an imported file.
        var verifier = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var state = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var redirect = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/";
        using var query = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = id, ["redirect_uri"] = redirect, ["response_type"] = "code",
            ["scope"] = Scope, ["access_type"] = "offline", ["prompt"] = "consent",
            ["state"] = state, ["code_challenge"] = challenge, ["code_challenge_method"] = "S256"
        });
        var url = "https://accounts.google.com/o/oauth2/v2/auth?" + await query.ReadAsStringAsync(cancel);
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        deadline.CancelAfter(TimeSpan.FromMinutes(3));
        var code = await ReceiveCodeAsync(listener, state, deadline.Token);
        listener.Stop();
        await ExchangeAsync(new Grant(id, Text(client, "client_secret"), ""), new()
        {
            ["grant_type"] = "authorization_code", ["redirect_uri"] = redirect,
            ["code"] = code, ["code_verifier"] = verifier
        }, cancel);
    }

    private static async Task<string> ReceiveCodeAsync(TcpListener listener, string state, CancellationToken cancel)
    {
        // Keep the same ephemeral port bound throughout authorization, without requiring an HTTP.sys reservation.
        var buffer = new byte[16384];
        while (true)
        {
            using var client = await listener.AcceptTcpClientAsync(cancel);
            using var stream = client.GetStream();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            var count = 0;
            try
            {
                while (count < buffer.Length && buffer.AsSpan(0, count).IndexOf("\r\n\r\n"u8) < 0)
                {
                    int read = await stream.ReadAsync(buffer.AsMemory(count), timeout.Token);
                    if (read == 0) break;
                    count += read;
                }
            }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { continue; }
            catch (IOException) { continue; }
            if (buffer.AsSpan(0, count).IndexOf("\r\n\r\n"u8) < 0) continue;
            var line = Encoding.ASCII.GetString(buffer, 0, count).Split('\r', 2)[0].Split(' ');
            if (line.Length != 3 || line[0] != "GET" || !line[1].StartsWith("/?", StringComparison.Ordinal)) continue;
            var query = HttpUtility.ParseQueryString(line[1][1..]);
            bool matches = query["state"] == state;
            var code = query["code"];
            var error = query["error"];
            var message = matches && error == null && !string.IsNullOrEmpty(code)
                ? "Google sent a response. Return to Melody to finish connecting."
                : "Sign-in was not completed. Return to Melody and try again.";
            var reply = "HTTP/1.1 200 OK\r\nContent-Type: text/plain; charset=utf-8\r\nCache-Control: no-store\r\n" +
                        "Referrer-Policy: no-referrer\r\nConnection: close\r\n\r\n" + message;
            try { await stream.WriteAsync(Encoding.UTF8.GetBytes(reply), cancel); }
            catch (IOException) { /* The browser may close after sending the code. */ }
            if (!matches) throw new InvalidDataException("The sign-in response did not match this request. Start sign-in again.");
            if (error == "access_denied") throw new InvalidDataException("Google access denied. Check consent and the project's test users.");
            if (error != null || string.IsNullOrWhiteSpace(code)) throw new InvalidDataException("Google did not authorize this desktop client. Check its OAuth setup.");
            return code;
        }
    }

    private async Task ExchangeAsync(Grant grant, Dictionary<string, string> fields, CancellationToken cancel)
    {
        fields["client_id"] = grant.ClientId;
        if (!string.IsNullOrEmpty(grant.Secret)) fields["client_secret"] = grant.Secret;
        using var form = new FormUrlEncodedContent(fields);
        using var response = await Http.PostAsync("https://oauth2.googleapis.com/token", form, cancel);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancel));
        var root = doc.RootElement;
        if (!response.IsSuccessStatusCode)
            throw new InvalidDataException(Text(root, "error") switch
            {
                "invalid_grant" => "Google authorization expired or was revoked. Disconnect if connected, then sign in again.",
                "invalid_client" or "unauthorized_client" => "Google rejected this OAuth client. Import a valid Desktop app JSON.",
                _ => $"Google token request failed (HTTP {(int)response.StatusCode}). Check the project and try again."
            });
        if (Text(root, "scope") is { } scopes && !scopes.Split(' ').Contains(Scope))
            throw new InvalidDataException("YouTube read access was not granted. Sign in again and allow read access.");
        var access = Text(root, "access_token") ?? throw new InvalidDataException("Google did not return an access token.");
        var saved = grant with { RefreshToken = Text(root, "refresh_token") ?? grant.RefreshToken };
        if (string.IsNullOrWhiteSpace(saved.RefreshToken))
            throw new InvalidDataException("Google did not return a refresh token. Remove the project from your Google account connections and try again.");
        if (saved != _grant) await SaveAsync(saved);
        _grant = saved;
        _access = access;
        _expires = DateTimeOffset.UtcNow.AddSeconds(root.GetProperty("expires_in").GetInt32() - 60);
    }

    private async Task<JsonDocument> GetAsync(string query, CancellationToken cancel)
    {
        var grant = _grant ?? throw new InvalidOperationException("Sign in first.");
        for (int attempt = 0; ; attempt++)
        {
            if (_access == null || _expires <= DateTimeOffset.UtcNow)
                await ExchangeAsync(grant, new() { ["grant_type"] = "refresh_token", ["refresh_token"] = grant.RefreshToken }, cancel);
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://youtube.googleapis.com/youtube/v3/" + query);
            request.Headers.Authorization = new("Bearer", _access);
            using var response = await Http.SendAsync(request, cancel);
            if (response.StatusCode == HttpStatusCode.Unauthorized && attempt == 0)
            {
                _access = null;
                grant = _grant!;
                continue;
            }
            var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancel));
            if (response.IsSuccessStatusCode) return doc;
            using (doc)
            {
                var reason = doc.RootElement.TryGetProperty("error", out var error) &&
                    error.TryGetProperty("errors", out var errors) && errors.GetArrayLength() > 0
                    ? Text(errors[0], "reason") : null;
                throw new InvalidDataException(reason switch
                {
                    "quotaExceeded" or "dailyLimitExceeded" or "rateLimitExceeded" => "YouTube API quota or rate limit reached. Try again later.",
                    "accessNotConfigured" => "Enable YouTube Data API v3 in the OAuth client's Google Cloud project.",
                    "youtubeSignupRequired" => "This account needs a YouTube channel before it can use the library.",
                    "playlistNotFound" or "playlistItemsNotAccessible" => "YouTube cannot access that playlist with this account.",
                    _ when response.StatusCode == HttpStatusCode.Unauthorized => "Google rejected the login. Disconnect and sign in again.",
                    _ => $"YouTube API error (HTTP {(int)response.StatusCode}, {reason ?? "unknown"}). Check API enablement and account permissions."
                });
            }
        }
    }

    internal async Task<Page> ReadAsync(Collection source, string? playlist, string? token, CancellationToken cancel,
        string? search = null)
    {
        var query = source switch
        {
            Collection.Playlists => "playlists?mine=true&part=snippet,contentDetails",
            Collection.Tracks => "playlistItems?part=contentDetails&playlistId=" + Uri.EscapeDataString(playlist!),
            Collection.Search when !string.IsNullOrWhiteSpace(search) =>
                "search?part=snippet&type=video&videoCategoryId=10&q=" + Uri.EscapeDataString(search),
            Collection.Likes => "videos?myRating=like&part=snippet",
            _ => throw new InvalidOperationException("Enter a song or artist to search.")
        };
        query += "&maxResults=50";
        if (token != null) query += "&pageToken=" + Uri.EscapeDataString(token);
        using var doc = await GetAsync(query, cancel);
        var root = doc.RootElement;
        var items = root.GetProperty("items").EnumerateArray();
        Entry[] entries;
        if (source == Collection.Tracks)
        {
            // videos.list omits inaccessible IDs. Reapply playlist order, including repeats.
            var ids = items.Select(i => Text(i.GetProperty("contentDetails"), "videoId")).OfType<string>().ToArray();
            entries = [];
            if (ids.Length != 0)
            {
                var filter = string.Join(",", ids.Distinct().Select(Uri.EscapeDataString));
                using var videos = await GetAsync("videos?part=snippet&id=" + filter, cancel);
                var byId = videos.RootElement.GetProperty("items").EnumerateArray().Select(Video).ToDictionary(v => v.Id);
                entries = ids.Where(byId.ContainsKey).Select(id => byId[id] with { Playlist = playlist }).ToArray();
            }
        }
        else if (source == Collection.Playlists)
            entries = items.Select(i =>
            {
                var snippet = i.GetProperty("snippet");
                var count = i.GetProperty("contentDetails").GetProperty("itemCount").GetInt32();
                return new Entry(i.GetProperty("id").GetString()!, Text(snippet, "title") ?? "Untitled playlist",
                    count == 1 ? "1 video" : $"{count:N0} videos", IsPlaylist: true, Thumbnail: Thumbnail(snippet));
            }).ToArray();
        else if (source == Collection.Search)
            entries = items.Select(i =>
            {
                var snippet = i.GetProperty("snippet");
                return new Entry(i.GetProperty("id").GetProperty("videoId").GetString()!,
                    WebUtility.HtmlDecode(Text(snippet, "title") ?? "Untitled video"),
                    WebUtility.HtmlDecode(Text(snippet, "channelTitle") ?? "YouTube"), IsMusic: true,
                    Channel: Text(snippet, "channelId"), Thumbnail: Thumbnail(snippet));
            }).ToArray();
        else entries = items.Select(Video).ToArray();
        return new Page(entries, Text(root, "prevPageToken"), Text(root, "nextPageToken"));
    }

    internal async Task<Entry[]> DiscoverAsync(IReadOnlyList<Entry> library, CancellationToken cancel)
    {
        var channels = library.Where(v => v.IsMusic && !string.IsNullOrEmpty(v.Channel))
            .Select(v => v.Channel!).Distinct().Shuffle().Take(3).Select(Uri.EscapeDataString).ToArray();
        if (channels.Length == 0) return [];
        using var result = await GetAsync("channels?part=contentDetails&id=" + string.Join(",", channels), cancel);
        var candidates = new List<Entry>();
        foreach (var channel in result.RootElement.GetProperty("items").EnumerateArray())
        {
            if (!channel.TryGetProperty("contentDetails", out var details) ||
                !details.TryGetProperty("relatedPlaylists", out var lists) || Text(lists, "uploads") is not { } uploads)
                continue;
            var page = await ReadAsync(Collection.Tracks, uploads, null, cancel);
            candidates.AddRange(page.Items);
        }
        return ChooseDiscoveries(library, candidates);
    }

    internal static Entry[] ChooseDiscoveries(IEnumerable<Entry> library, IEnumerable<Entry> uploads)
    {
        var known = library.Select(v => v.Id).ToHashSet();
        return uploads.Where(v => v.IsMusic && !known.Contains(v.Id)).DistinctBy(v => v.Id)
            .Shuffle().Take(12).Select(v => v with { Playlist = null }).ToArray();
    }

    private static Entry Video(JsonElement item)
    {
        var snippet = item.GetProperty("snippet");
        return new Entry(item.GetProperty("id").GetString()!, Text(snippet, "title") ?? "Untitled video",
            Text(snippet, "channelTitle") ?? "YouTube", IsMusic: Text(snippet, "categoryId") == "10",
            Channel: Text(snippet, "channelId"), Thumbnail: Thumbnail(snippet));
    }

    private static Uri? Thumbnail(JsonElement snippet)
    {
        if (!snippet.TryGetProperty("thumbnails", out var sizes) || sizes.ValueKind != JsonValueKind.Object) return null;
        foreach (var size in new[] { "medium", "default", "high" })
            if (sizes.TryGetProperty(size, out var image) && Uri.TryCreate(Text(image, "url"), UriKind.Absolute, out var uri)
                && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0
                && uri.Host.EndsWith(".ytimg.com", StringComparison.OrdinalIgnoreCase))
                return uri;
        return null;
    }

    // Thumbnails are public metadata URLs. Never send the API bearer token or browser cookies to the CDN.
    internal static Task<byte[]> ReadThumbnailAsync(Uri thumbnail, CancellationToken cancel) =>
        Http.GetByteArrayAsync(thumbnail, cancel);

    private static string? Text(JsonElement item, string key) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(key, out var value)
        && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
