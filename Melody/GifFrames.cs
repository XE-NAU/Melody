using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Melody;

// Reads an animated GIF into finished pictures, one per step, so it can be shown as moving artwork.
internal sealed record GifFrames(IReadOnlyList<BitmapSource> Pictures, IReadOnlyList<TimeSpan> Delays)
{
    private const int MostFrames = 240, LargestSide = 256;
    private static readonly object Gate = new();
    private static string? loadedKey;
    private static Task<GifFrames?>? loaded;

    // The widget and the notch show the same GIF, so the last one read is shared between them.
    internal static Task<GifFrames?> LoadAsync(string path)
    {
        string key;
        try
        {
            key = $"{path}|{File.GetLastWriteTimeUtc(path).Ticks}";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return Task.FromResult<GifFrames?>(null);
        }
        lock (Gate)
        {
            if (loadedKey == key && loaded != null) return loaded;
            loadedKey = key;
            return loaded = Task.Run(() => Read(path));
        }
    }

    private static GifFrames? Read(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var decoder = new GifBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count == 0) return null;
            BitmapMetadata? whole = null;
            try
            {
                whole = decoder.Metadata;
            }
            catch (NotSupportedException)
            {
            }
            int width = Number(whole, "/logscrdesc/Width"), height = Number(whole, "/logscrdesc/Height");
            if (width <= 0 || height <= 0)
            {
                width = decoder.Frames[0].PixelWidth;
                height = decoder.Frames[0].PixelHeight;
            }
            if (width > 4096 || height > 4096) return null;

            // Each step of a GIF only holds the part that changed, so the steps are painted onto one canvas in turn.
            int stride = width * 4;
            var canvas = new byte[stride * height];
            double scale = Math.Min(1, (double)LargestSide / Math.Max(width, height));
            var pictures = new List<BitmapSource>();
            var delays = new List<TimeSpan>();
            foreach (var frame in decoder.Frames.Take(MostFrames))
            {
                var details = frame.Metadata as BitmapMetadata;
                int left = Number(details, "/imgdesc/Left"), top = Number(details, "/imgdesc/Top");
                int after = Number(details, "/grctlext/Disposal"), delay = Number(details, "/grctlext/Delay");
                var source = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
                int frameWidth = source.PixelWidth, frameHeight = source.PixelHeight;
                var pixels = new byte[frameWidth * frameHeight * 4];
                source.CopyPixels(pixels, frameWidth * 4, 0);
                byte[]? before = after == 3 ? (byte[])canvas.Clone() : null;

                for (int y = 0; y < frameHeight; y++)
                {
                    int row = top + y;
                    if (row < 0 || row >= height) continue;
                    for (int x = 0; x < frameWidth; x++)
                    {
                        int column = left + x, from = (y * frameWidth + x) * 4;
                        if (column < 0 || column >= width || pixels[from + 3] == 0) continue;
                        Buffer.BlockCopy(pixels, from, canvas, row * stride + column * 4, 4);
                    }
                }

                BitmapSource picture = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, canvas, stride);
                if (scale < 1)
                    picture = new CachedBitmap(new TransformedBitmap(picture, new ScaleTransform(scale, scale)),
                        BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                picture.Freeze();
                pictures.Add(picture);
                // Browsers treat a missing or tiny delay as a tenth of a second; so does this.
                delays.Add(TimeSpan.FromMilliseconds(delay < 2 ? 100 : delay * 10));

                // What the GIF asks for once this step has been shown: wipe its area, or put back what was there.
                if (after == 3 && before != null) canvas = before;
                else if (after == 2)
                {
                    int first = Math.Max(left, 0), count = Math.Min(left + frameWidth, width) - first;
                    for (int row = Math.Max(top, 0); count > 0 && row < Math.Min(top + frameHeight, height); row++)
                        Array.Clear(canvas, row * stride + first * 4, count * 4);
                }
            }
            return new GifFrames(pictures, delays);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException
            or FileFormatException or ArgumentException or InvalidOperationException or OverflowException or COMException)
        {
            return null;
        }
    }

    private static int Number(BitmapMetadata? details, string query)
    {
        try
        {
            return details?.GetQuery(query) is IConvertible value ? Convert.ToInt32(value) : 0;
        }
        catch (Exception error) when (error is NotSupportedException or ArgumentException or InvalidOperationException
            or InvalidCastException or OverflowException or FormatException or COMException)
        {
            return 0;
        }
    }
}
