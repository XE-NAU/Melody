using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Melody;

// Loads cover art and team logos from the few image hosts Melody uses, and caches the decoded pictures.
internal static class Pictures
{
    private static readonly HttpClient Client = new(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(15),
        MaxResponseContentBufferSize = 3 * 1024 * 1024
    };
    private static readonly ConcurrentDictionary<string, Task<ImageSource?>> Cache = new();

    public static readonly DependencyProperty UrlProperty = DependencyProperty.RegisterAttached(
        "Url", typeof(Uri), typeof(Pictures), new PropertyMetadata(null, UrlChanged));

    public static Uri? GetUrl(DependencyObject target) => (Uri?)target.GetValue(UrlProperty);
    public static void SetUrl(DependencyObject target, Uri? value) => target.SetValue(UrlProperty, value);

    internal static bool Allowed(Uri? url) => url is { IsAbsoluteUri: true } && url.Scheme == Uri.UriSchemeHttps &&
        url.IsDefaultPort && url.UserInfo.Length == 0 &&
        url.Host is "yt3.googleusercontent.com" or "lh3.googleusercontent.com" or "i.ytimg.com" or "i9.ytimg.com"
            or "a.espncdn.com" or "a1.espncdn.com" or "img1.hscicdn.com";

    internal static Uri Cover(string videoId) => new($"https://i.ytimg.com/vi/{videoId}/hqdefault.jpg");

    // The owner's own logo and background pictures live in one folder under fixed names: logo, window and widget.
    internal static string Folder { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Melody", "Pictures");
    private static readonly string[] Kinds = [".png", ".jpg", ".jpeg", ".bmp", ".gif", ".ico", ".webp"];

    internal static string? Chosen(string name)
    {
        try
        {
            return Directory.EnumerateFiles(Folder, name + ".*").FirstOrDefault(path =>
                Path.GetFileNameWithoutExtension(path).Equals(name, StringComparison.OrdinalIgnoreCase) &&
                Kinds.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // Copies a picture into the folder under the given name. False when the file is not a picture Windows can show.
    internal static bool Choose(string name, string source)
    {
        if (LoadFile(source, 64) == null || !Kinds.Contains(Path.GetExtension(source), StringComparer.OrdinalIgnoreCase)) return false;
        try
        {
            string target = Path.Combine(Folder, name + Path.GetExtension(source).ToLowerInvariant());
            if (string.Equals(Path.GetFullPath(source), target, StringComparison.OrdinalIgnoreCase)) return true;
            Directory.CreateDirectory(Folder);
            Clear(name);
            File.Copy(source, target, true);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static void Clear(string name)
    {
        while (Chosen(name) is { } path)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return;
            }
        }
    }

    // Reads the whole file at once, so the picture can be replaced or removed while Melody is showing it.
    internal static ImageSource? LoadFile(string? path, int width)
    {
        if (path == null) return null;
        try
        {
            using var stream = File.OpenRead(path);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            if (width > 0) bitmap.DecodePixelWidth = width;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException
            or ArgumentException or FileFormatException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    // Album covers come with a size at the end of the address; ask for a bigger one for the large view.
    internal static Uri? Large(Uri? url)
    {
        if (url == null || !url.Host.EndsWith("googleusercontent.com", StringComparison.Ordinal)) return url;
        string address = url.AbsoluteUri;
        int size = address.LastIndexOf('=');
        return size < 0 ? url : new Uri(address[..size] + "=w544-h544-l90-rj");
    }

    internal static Task<ImageSource?> LoadAsync(Uri? url, int height = 0)
    {
        if (!Allowed(url)) return Task.FromResult<ImageSource?>(null);
        if (Cache.Count > 600) Cache.Clear();
        return Cache.GetOrAdd($"{height}|{url}", _ => ReadAsync(url!, height));
    }

    private static async Task<ImageSource?> ReadAsync(Uri url, int height)
    {
        try
        {
            var bytes = await Client.GetByteArrayAsync(url).ConfigureAwait(false);
            using var stream = new MemoryStream(bytes);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            if (height > 0) bitmap.DecodePixelHeight = height;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or IOException
            or NotSupportedException or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            Cache.TryRemove($"{height}|{url}", out _);
            return null;
        }
    }

    private static async void UrlChanged(DependencyObject target, DependencyPropertyChangedEventArgs change)
    {
        if (target is not Image image) return;
        image.Source = null;
        if (change.NewValue is not Uri url) return;
        int height = double.IsFinite(image.Height) && image.Height > 0 ? (int)(image.Height * 2) : 0;
        var picture = await LoadAsync(url, height);
        if (Equals(GetUrl(image), url)) image.Source = picture;
    }
}
