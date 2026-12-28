using System.IO;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Melody;

// Why the ElevenLabs voice did not speak. None means it did.
internal enum VoiceProblem { None, NoKey, BadKey, Limit, KeyLimit, NoAccess, Voice, Busy, Offline, Timeout, Failed }

// A voice the picker offers. Detail is its accent, when known.
internal sealed record CloudVoiceChoice(string Id, string Name, string Detail = "");

// What the key's account says about itself: the voices it may use and the characters left this month.
// A key that may only speak does not say, so Left is then unknown and Voices are the premade ones.
internal sealed record CloudVoiceAccount(IReadOnlyList<CloudVoiceChoice> Voices, int? Left, VoiceProblem Problem);

// Speaks commentary with ElevenLabs. Every request goes to api.elevenlabs.io and nowhere else, carries the key
// kept by VoiceKey, and gives up after a few seconds, so the caller can fall back to the Windows voice.
// Nothing here throws.
internal static class CloudVoice
{
    private const string Site = "https://api.elevenlabs.io";
    // Longer sentences are left to the Windows voice, so one odd line cannot eat the month's characters.
    internal const int MostCharacters = 300;
    private const int MostKept = 48;
    private const int MostKeptBytes = 6 * 1024 * 1024;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(6);
    // The fastest and cheapest model first; the others only when ElevenLabs refuses it.
    private static readonly string[] Models = ["eleven_flash_v2_5", "eleven_turbo_v2_5", "eleven_multilingual_v2"];

    // The premade voices a free account may use through the API, as checked against a real account.
    // Daniel, a steady British broadcaster, reads the commentary unless another voice is chosen.
    internal static readonly CloudVoiceChoice[] Premade =
    [
        new("onwK4e9ZLuTAKqWW03F9", "Daniel", "British"),
        new("JBFqnCBsd6RMkjVDRZzb", "George", "British"),
        new("nPczCjzI2devNBz1zQrb", "Brian", "American"),
        new("pqHfZKP75CvOlQylNhV4", "Bill", "American"),
        new("cjVigY5qzO86Huf0OWal", "Eric", "American"),
        new("iP95p4xoKVk53GoZ742B", "Chris", "American"),
        new("TX3LPaxmHKxFdv7VOQHJ", "Liam", "American"),
        new("bIHbv24MWmeRgasZH58o", "Will", "American"),
        new("CwhRBWXzGAHq8TQ4Fs17", "Roger", "American"),
        new("pNInz6obpgDQGcFmaJgB", "Adam", "American"),
        new("IKne3meq5aSn9XLyUdCD", "Charlie", "Australian"),
        new("N2lVS1w4EtoT3dr4eOWO", "Callum"),
        new("Xb7hH8MSUJpSbSDYk0k2", "Alice", "British"),
        new("pFZP5JQG7iQjIQuC4Bku", "Lily", "British"),
        new("EXAVITQu4vr4xnSDxMaL", "Sarah", "American"),
        new("XrExE9yKIg1WjnnlVkGX", "Matilda", "American"),
        new("cgSgspJ2msm6clMCkdW9", "Jessica", "American"),
        new("FGY2WhTYpPnrIDTdsKH5", "Laura", "American"),
        new("SAz9YHcvj6GT2YYXdXww", "River", "American")
    ];

    private static readonly object Gate = new();
    private static readonly Dictionary<(string Voice, string Text), byte[]> Kept = [];
    private static readonly Queue<(string Voice, string Text)> KeptOrder = new();
    private static HttpClient client = Connect(null);
    private static DateTime restUntil;
    private static VoiceProblem? last;
    private static int model, keptBytes;

    static CloudVoice() => VoiceKey.Changed += Resume;

    // How the last sentence sent to ElevenLabs went; null while none has been sent with this key.
    internal static VoiceProblem? Last
    {
        get
        {
            lock (Gate) return last;
        }
    }

    // Raised when Last changes. It can come from any thread.
    internal static event Action? Changed;

    internal static CloudVoiceChoice Default => Premade[0];

    // Voice ids end up inside the request address, so only plain ids are accepted.
    internal static string VoiceId(string? id) =>
        id is { Length: > 0 and <= 64 } && id.All(char.IsAsciiLetterOrDigit) ? id : Default.Id;

    // The sentence as MP3 audio, or the reason there is none. A sentence said before with the same voice comes
    // from memory and costs nothing. After a refusal the service is left alone for a while (see Rest) unless
    // the caller insists, as the Test button does.
    internal static async Task<(byte[]? Audio, VoiceProblem Problem)> SayAsync(string text, string? voiceId, bool insist,
        CancellationToken cancellation)
    {
        text = text.Trim();
        string voice = VoiceId(voiceId);
        if (VoiceKey.Read() is not { } key) return (null, VoiceProblem.NoKey);
        if (text.Length is 0 or > MostCharacters) return (null, VoiceProblem.Failed);
        int first;
        lock (Gate)
        {
            if (Kept.TryGetValue((voice, text), out var kept)) return (kept, VoiceProblem.None);
            if (!insist && DateTime.UtcNow < restUntil) return (null, last ?? VoiceProblem.Failed);
            first = model;
        }

        string address = $"/v1/text-to-speech/{voice}?output_format=mp3_44100_128";
        var problem = VoiceProblem.Failed;
        for (int choice = first; choice < Models.Length; choice++)
        {
            var reply = await SendAsync(HttpMethod.Post, address, key, Body(text, Models[choice]), cancellation).ConfigureAwait(false);
            if (cancellation.IsCancellationRequested) return (null, VoiceProblem.Timeout);
            problem = reply.Problem;
            if (problem == VoiceProblem.None && reply.Audio && reply.Body.Length > 0)
            {
                Keep(voice, text, reply.Body, choice);
                Remember(VoiceProblem.None);
                return (reply.Body, VoiceProblem.None);
            }
            if (problem == VoiceProblem.None) problem = VoiceProblem.Failed;
            if (!ModelRefused(reply.Status, reply.Body)) break;
        }
        Remember(problem);
        return (null, problem);
    }

    // The request body: the sentence, the model, and a steady, clear and slightly brisk delivery.
    internal static string Body(string text, string model) => JsonSerializer.Serialize(new
    {
        text,
        model_id = model,
        voice_settings = new { stability = .5, similarity_boost = .8, style = 0.0, use_speaker_boost = true, speed = 1.05 }
    });

    // Drops audio that would not play, so it is asked for again next time.
    internal static void Forget(string text, string? voiceId)
    {
        lock (Gate)
            if (Kept.Remove((VoiceId(voiceId), text.Trim()), out var gone)) keptBytes -= gone.Length;
    }

    // Lets the next sentence try ElevenLabs again: the key or the chosen voice has changed.
    internal static void Resume()
    {
        lock (Gate)
        {
            restUntil = default;
            last = null;
        }
        Changed?.Invoke();
    }

    // How long ElevenLabs is left alone after a failure. A refusal that will not go away by itself (a bad key,
    // a used-up limit, a voice the account may not use) rests for half an hour or until the key or voice changes;
    // a passing fault only for a minute, so a slow connection does not hold up every sentence.
    internal static TimeSpan Rest(VoiceProblem problem) => problem switch
    {
        VoiceProblem.None or VoiceProblem.NoKey => TimeSpan.Zero,
        VoiceProblem.BadKey or VoiceProblem.Limit or VoiceProblem.KeyLimit or VoiceProblem.NoAccess or VoiceProblem.Voice
            => TimeSpan.FromMinutes(30),
        _ => TimeSpan.FromMinutes(1)
    };

    internal static string Describe(VoiceProblem problem) => problem switch
    {
        VoiceProblem.None => "Voice ready",
        VoiceProblem.NoKey => "No key saved, using the Windows voice",
        VoiceProblem.BadKey => "Key not accepted",
        VoiceProblem.Limit => "Monthly limit reached, using the Windows voice",
        VoiceProblem.KeyLimit => "This key's character limit is reached, using the Windows voice",
        VoiceProblem.NoAccess => "This key is not allowed to speak, using the Windows voice",
        VoiceProblem.Voice => "This voice is not available on your account, using the Windows voice",
        VoiceProblem.Busy => "ElevenLabs is busy, using the Windows voice",
        VoiceProblem.Offline => "No internet, using the Windows voice",
        VoiceProblem.Timeout => "ElevenLabs took too long, using the Windows voice",
        _ => "ElevenLabs could not speak, using the Windows voice"
    };

    // What an error reply means. ElevenLabs answers 401 for a used-up limit and for a missing permission, and 400
    // for a key it does not know, so the "status" (or "code") inside the reply decides and the number only helps.
    internal static VoiceProblem Classify(int status, string body)
    {
        var (code, message) = Detail(body);
        return code switch
        {
            "invalid_api_key" => VoiceProblem.BadKey,
            // A key can carry a limit of its own, below the account's: "exceeds your API key (Name) quota of 0".
            "quota_exceeded" => message.Contains("API key", StringComparison.OrdinalIgnoreCase) ? VoiceProblem.KeyLimit : VoiceProblem.Limit,
            "missing_permissions" => VoiceProblem.NoAccess,
            "voice_not_found" or "payment_required" or "free_users_not_allowed" or "voice_access_denied" => VoiceProblem.Voice,
            "too_many_concurrent_requests" or "rate_limit_exceeded" or "system_busy" => VoiceProblem.Busy,
            _ => status switch
            {
                401 or 403 => VoiceProblem.BadKey,
                402 or 404 => VoiceProblem.Voice,
                429 or >= 500 => VoiceProblem.Busy,
                _ => VoiceProblem.Failed
            }
        };
    }

    // What a request that got no reply means.
    internal static VoiceProblem Classify(Exception error) => error switch
    {
        OperationCanceledException => VoiceProblem.Timeout,
        HttpRequestException
        {
            HttpRequestError: HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError
                or HttpRequestError.SecureConnectionError or HttpRequestError.ProxyTunnelError
        } => VoiceProblem.Offline,
        HttpRequestException { InnerException: SocketException } => VoiceProblem.Offline,
        _ => VoiceProblem.Failed
    };

    // The voices the key may speak with and the characters it has left, for Settings. A key without leave to
    // read them is not a fault: the premade voices are offered and the characters stay unknown.
    internal static async Task<CloudVoiceAccount> AccountAsync(CancellationToken cancellation)
    {
        if (VoiceKey.Read() is not { } key) return new(Premade, null, VoiceProblem.NoKey);
        var plan = SendAsync(HttpMethod.Get, "/v1/user/subscription", key, null, cancellation);
        var list = SendAsync(HttpMethod.Get, "/v1/voices", key, null, cancellation);
        var (plans, lists) = (await plan.ConfigureAwait(false), await list.ConfigureAwait(false));

        var (tier, left) = plans.Problem == VoiceProblem.None ? ParsePlan(plans.Body) : ("", null);
        var voices = lists.Problem == VoiceProblem.None ? ParseVoices(lists.Body, tier == "free") : [];
        var problem = lists.Problem is VoiceProblem.None or VoiceProblem.NoAccess ? plans.Problem : lists.Problem;
        return new(voices.Count > 0 ? voices : Premade, left, problem == VoiceProblem.NoAccess ? VoiceProblem.None : problem);
    }

    // Reads the subscription reply: the plan ("free", "starter", ...) and the characters left in this period.
    internal static (string Tier, int? Left) ParsePlan(ReadOnlyMemory<byte> json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return ("", null);
            string tier = root.TryGetProperty("tier", out var name) && name.ValueKind == JsonValueKind.String ? name.GetString()! : "";
            return root.TryGetProperty("character_limit", out var limit) && limit.TryGetInt64(out long most) &&
                   root.TryGetProperty("character_count", out var count) && count.TryGetInt64(out long used)
                ? (tier, (int)Math.Clamp(most - used, 0, int.MaxValue)) : (tier, null);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            return ("", null);
        }
    }

    // Reads the list of voices, the premade ones first. A free plan may only speak with the premade voices
    // through the API, so the others are left out for it.
    internal static List<CloudVoiceChoice> ParseVoices(ReadOnlyMemory<byte> json, bool freePlan)
    {
        var voices = new List<(CloudVoiceChoice Choice, bool Premade)>();
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("voices", out var list) || list.ValueKind != JsonValueKind.Array) return [];
            foreach (var item in list.EnumerateArray())
            {
                string id = Text(item, "voice_id"), name = Text(item, "name"), category = Text(item, "category");
                if (id != VoiceId(id) || name == "") continue;
                bool premade = category is "premade" or "default";
                if (freePlan && !premade) continue;
                string accent = item.TryGetProperty("labels", out var labels) ? Text(labels, "accent") : "";
                voices.Add((new(id, name, accent == "" ? "" : char.ToUpperInvariant(accent[0]) + accent[1..]), premade));
            }
        }
        catch (JsonException)
        {
        }
        return voices.OrderBy(voice => voice.Premade ? 0 : 1).Select(voice => voice.Choice).DistinctBy(choice => choice.Id).ToList();
    }

    // For the checks: answers come from the given handler instead of the internet, and everything remembered is dropped.
    internal static void Reset(HttpMessageHandler? handler = null)
    {
        lock (Gate)
        {
            client = Connect(handler);
            Kept.Clear();
            KeptOrder.Clear();
            keptBytes = model = 0;
            restUntil = default;
            last = null;
        }
    }

    private static HttpClient Connect(HttpMessageHandler? handler) =>
        new(handler ?? new SocketsHttpHandler
        {
            // The key must never follow a redirect to another host.
            AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(5),
            PooledConnectionLifetime = TimeSpan.FromMinutes(10)
        })
        {
            Timeout = Timeout.InfiniteTimeSpan,
            MaxResponseContentBufferSize = 4 * 1024 * 1024
        };

    private static async Task<(int Status, byte[] Body, bool Audio, VoiceProblem Problem)> SendAsync(HttpMethod method,
        string path, string key, string? json, CancellationToken cancellation)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(Patience);
        try
        {
            using var request = new HttpRequestMessage(method, Site + path);
            request.Headers.TryAddWithoutValidation("xi-api-key", key);
            if (json is not null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            HttpClient sender;
            lock (Gate) sender = client;
            using var reply = await sender.SendAsync(request, limit.Token).ConfigureAwait(false);
            byte[] body = await reply.Content.ReadAsByteArrayAsync(limit.Token).ConfigureAwait(false);
            int status = (int)reply.StatusCode;
            bool audio = reply.Content.Headers.ContentType?.MediaType?.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) == true;
            return (status, body, audio, reply.IsSuccessStatusCode ? VoiceProblem.None : Classify(status, Encoding.UTF8.GetString(body)));
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or IOException)
        {
            return (0, [], false, Classify(error));
        }
    }

    // True when ElevenLabs turned the request down because of the model, so the next model is worth a try.
    private static bool ModelRefused(int status, byte[] body) =>
        status is 400 or 403 or 422 && Detail(Encoding.UTF8.GetString(body)).Code.Contains("model", StringComparison.Ordinal);

    // The "status" (or, without one, the "code") and the message of an error reply: {"detail":{"status":...,"message":...}}.
    private static (string Code, string Message) Detail(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("detail", out var detail)) return ("", "");
            if (detail.ValueKind == JsonValueKind.String) return ("", detail.GetString()!);
            string status = Text(detail, "status");
            return (status != "" ? status : Text(detail, "code"), Text(detail, "message"));
        }
        catch (JsonException)
        {
            return ("", "");
        }
    }

    private static string Text(JsonElement node, string name) =>
        node.ValueKind == JsonValueKind.Object && node.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()!.Trim() : "";

    private static void Keep(string voice, string text, byte[] audio, int usedModel)
    {
        lock (Gate)
        {
            model = usedModel;
            if (audio.Length > MostKeptBytes / 4 || !Kept.TryAdd((voice, text), audio)) return;
            KeptOrder.Enqueue((voice, text));
            keptBytes += audio.Length;
            while ((Kept.Count > MostKept || keptBytes > MostKeptBytes) && KeptOrder.TryDequeue(out var oldest))
                if (Kept.Remove(oldest, out var gone)) keptBytes -= gone.Length;
        }
    }

    private static void Remember(VoiceProblem problem)
    {
        lock (Gate)
        {
            last = problem;
            restUntil = problem == VoiceProblem.None ? default : DateTime.UtcNow + Rest(problem);
        }
        Changed?.Invoke();
    }
}
