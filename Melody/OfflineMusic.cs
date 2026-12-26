using System.IO;
using System.Net.Http;
using System.Windows;

namespace Melody;

internal static class OfflineMusic
{
    private const int Limit = 300 * 1024 * 1024;
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
    internal static string Folder => Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.MyMusic, Environment.SpecialFolderOption.DoNotVerify), "Melody");

    internal static bool Allowed(Uri url)
    {
        if (url.Scheme != Uri.UriSchemeHttps || !url.IsDefaultPort || url.UserInfo.Length != 0 ||
            url.IsLoopback || url.HostNameType != UriHostNameType.Dns) return false;
        var host = url.IdnHost.TrimEnd('.');
        foreach (var service in new[] { "youtube.com", "youtu.be", "googlevideo.com", "youtube-nocookie.com" })
            if (host == service || host.EndsWith("." + service, StringComparison.OrdinalIgnoreCase)) return false;
        return Path.GetExtension(url.AbsolutePath).ToLowerInvariant() is ".mp3" or ".m4a" or ".wav";
    }

    internal static async Task<string> SaveAsync(Uri url, CancellationToken cancellation)
    {
        if (!Allowed(url)) throw new InvalidDataException("Use a direct HTTPS audio file link.");
        var name = Path.GetFileName(Uri.UnescapeDataString(url.AbsolutePath));
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Length > 180 ||
            !Path.IsPathFullyQualified(Folder)) throw new InvalidDataException("Invalid file name or Music folder.");
        Directory.CreateDirectory(Folder);
        var target = Path.Combine(Folder, name);
        if (File.Exists(target)) throw new IOException("This file is already in Music\\Melody.");
        using var response = await Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellation);
        response.EnsureSuccessStatusCode();
        var headers = response.Content.Headers;
        if (headers.ContentLength is > Limit or 0) throw new InvalidDataException("Audio must be between 1 byte and 300 MB.");
        if (headers.ContentType?.MediaType is not ("audio/mpeg" or "audio/mp3" or "audio/x-wav" or "audio/wav" or
            "audio/mp4" or "audio/x-m4a" or "application/octet-stream"))
            throw new InvalidDataException("The link did not return an audio file.");
        var partial = target + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellation);
            await using (var file = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
            {
                var buffer = new byte[81920];
                int count = await stream.ReadAtLeastAsync(buffer, 12, false, cancellation);
                if (count < 12 || !MatchesAudio(buffer, Path.GetExtension(name).ToLowerInvariant()))
                    throw new InvalidDataException("This file does not match its audio extension.");
                while (count > 0)
                {
                    if (file.Length + count > Limit) throw new InvalidDataException("Download exceeds 300 MB.");
                    await file.WriteAsync(buffer.AsMemory(0, count), cancellation);
                    count = await stream.ReadAsync(buffer, cancellation);
                }
            }
            cancellation.ThrowIfCancellationRequested();
            File.Move(partial, target);
            return name;
        }
        finally { File.Delete(partial); }
    }

    internal static bool MatchesAudio(ReadOnlySpan<byte> header, string extension) => header.Length >= 12 && extension switch
    {
        ".mp3" => header.StartsWith("ID3"u8) || (header[0] == 255 && (header[1] & 224) == 224),
        ".m4a" => header[4..].StartsWith("ftyp"u8),
        ".wav" => header.StartsWith("RIFF"u8) && header[8..].StartsWith("WAVE"u8),
        _ => false
    };
}

public partial class MainWindow
{
    private CancellationTokenSource? downloading;

    private async void DownloadClick(object sender, RoutedEventArgs e)
    {
        if (downloading != null)
        {
            downloading.Cancel();
            return;
        }
        if (!Uri.TryCreate(AudioUrl.Text.Trim(), UriKind.Absolute, out var url) || !OfflineMusic.Allowed(url))
        {
            DownloadStatus.Text = "Paste a direct HTTPS link ending in .mp3, .wav or .m4a, not a streaming page.";
            return;
        }
        using var request = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        downloading = request;
        DownloadButton.Content = "Cancel";
        AudioUrl.IsEnabled = false;
        DownloadStatus.Text = "Downloading to Music\\Melody...";
        try
        {
            var file = await OfflineMusic.SaveAsync(url, request.Token);
            DownloadStatus.Text = $"Saved {file} in Music\\Melody.";
            AudioUrl.Clear();
        }
        catch (OperationCanceledException) { DownloadStatus.Text = "Download cancelled or timed out."; }
        catch (Exception error) when (Settings.IsFileError(error) || error is HttpRequestException)
        {
            DownloadStatus.Text = $"Download failed: {error.Message}";
        }
        finally
        {
            downloading = null;
            AudioUrl.IsEnabled = true;
            DownloadButton.Content = "Download";
        }
    }

    private void OfflineClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var files = Directory.Exists(OfflineMusic.Folder)
                ? Directory.GetFiles(OfflineMusic.Folder).Where(p =>
                    Path.GetExtension(p).ToLowerInvariant() is ".mp3" or ".m4a" or ".wav").Order().ToArray()
                : [];
            if (files.Length == 0) DownloadStatus.Text = "No audio files in Music\\Melody yet.";
            else StartLocalQueue(files);
        }
        catch (Exception error) when (Settings.IsFileError(error)) { DownloadStatus.Text = error.Message; }
    }
}
