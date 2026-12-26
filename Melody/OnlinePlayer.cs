using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Melody;

internal sealed class OnlinePlayer : WebView2
{
    private const string PlayerPage = "https://com.xenau.melody/player.html";
    private static readonly byte[] Html = ReadPage();
    private int requestId;
    private bool closed;
    private bool initialized;

    internal sealed record Update(int Request, string? Title, string? Artist, bool Playing,
        double Position, double Duration, bool Ended, string? Error);

    internal event Action<Update>? Updated;
    internal event Action<string>? Failed;

    internal OnlinePlayer()
    {
        CreationProperties = new CoreWebView2CreationProperties
        {
            UserDataFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Melody", "EmbeddedPlayer"),
            // Only create the isolated player after a song click. The WPF click isn't an iframe gesture.
            AdditionalBrowserArguments = "--autoplay-policy=no-user-gesture-required",
            IsInPrivateModeEnabled = true
        };
    }

    private static byte[] ReadPage()
    {
        using var page = typeof(OnlinePlayer).Assembly.GetManifestResourceStream("Melody.Player.html")
            ?? throw new FileNotFoundException("Melody's embedded player page is missing.");
        using var buffer = new MemoryStream();
        page.CopyTo(buffer);
        return buffer.ToArray();
    }

    internal async void Open(string link)
    {
        int current = ++requestId;
        try
        {
            await EnsureCoreWebView2Async();
            if (closed || current != requestId) return;
            var web = CoreWebView2;
            if (!initialized)
            {
                web.Settings.AreHostObjectsAllowed = false;
                web.Settings.AreDefaultContextMenusEnabled = false;
                web.AddWebResourceRequestedFilter(PlayerPage + "*", CoreWebView2WebResourceContext.Document);
                web.WebResourceRequested += (_, args) =>
                {
                    if (args.Request.Uri.StartsWith(PlayerPage + "?", StringComparison.Ordinal))
                        args.Response = web.Environment.CreateWebResourceResponse(new MemoryStream(Html), 200, "OK",
                            "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store\r\nReferrer-Policy: strict-origin-when-cross-origin");
                };
                web.NavigationStarting += (_, args) =>
                {
                    if (!args.Uri.StartsWith(PlayerPage + "?", StringComparison.Ordinal))
                        args.Cancel = true;
                };
                web.NewWindowRequested += (_, args) => args.Handled = true;
                web.LaunchingExternalUriScheme += (_, args) => args.Cancel = true;
                web.WebMessageReceived += Receive;
                web.NavigationCompleted += (_, args) =>
                {
                    if (!closed && !args.IsSuccess && args.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                        Failed?.Invoke($"The player failed to load: {args.WebErrorStatus}.");
                };
                initialized = true;
            }
            var query = new Uri(link).Query;
            web.Navigate($"{PlayerPage}{query}&request={current}");
        }
        catch (WebView2RuntimeNotFoundException)
        {
            Failed?.Invoke("Install Microsoft Edge WebView2 Runtime to play online tracks.");
        }
        catch (Exception error) when (error is COMException or InvalidOperationException or ArgumentException or
               IOException or UnauthorizedAccessException or DllNotFoundException or NotSupportedException)
        {
            if (!closed && current == requestId) Failed?.Invoke($"Could not start the embedded player: {error.Message}");
        }
    }

    private void Receive(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (closed || !e.Source.StartsWith(PlayerPage + "?", StringComparison.Ordinal)) return;
        try
        {
            var update = JsonSerializer.Deserialize<Update>(e.WebMessageAsJson);
            if (update == null || update.Request != requestId) return;
            if (update.Error != null) Failed?.Invoke(update.Error);
            else Updated?.Invoke(update);
        }
        catch (JsonException)
        {
            Failed?.Invoke("The player returned unreadable playback information.");
        }
    }

    internal async Task<string?> CommandAsync(string command, double value)
    {
        if (!initialized || closed) return "Wait until the song has loaded.";
        var input = JsonSerializer.Serialize(new { command, value, request = requestId });
        var response = await CoreWebView2.ExecuteScriptAsync($"window.control?.({input})").WaitAsync(TimeSpan.FromSeconds(5));
        if (response == "null") return "The player is still loading. Try again.";
        var message = JsonSerializer.Deserialize<string>(response);
        return string.IsNullOrEmpty(message) ? null : message;
    }

    internal void Close()
    {
        closed = true;
        Dispose();
    }
}
