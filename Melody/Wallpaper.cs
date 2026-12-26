using System.IO;
using System.Runtime.InteropServices;

namespace Melody;

internal sealed class Wallpaper(Settings settings, Func<string> read, Action<string> write, Action save)
{
    public void Apply(string file)
    {
        Restore();
        var previous = read();
        if (!File.Exists(previous))
            throw new InvalidOperationException("Choose a fixed Windows picture first so Melody can restore it.");
        if (!File.Exists(file)) throw new FileNotFoundException("Choose an existing wallpaper picture.");
        if (Same(previous, file)) return;
        settings.PendingRestore = new(previous, file);
        save();
        write(file);
    }

    public void Restore()
    {
        if (settings.PendingRestore is not { } change) return;
        // Never undo a wallpaper the user selected while the routine was running.
        if (Same(read(), change.Applied))
        {
            if (!File.Exists(change.Before))
                throw new FileNotFoundException($"Original wallpaper is missing: {change.Before}");
            write(change.Before);
        }
        settings.PendingRestore = null;
        save();
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}

internal static class Desktop
{
    [ComImport, Guid("C2CF3110-460E-4FC1-B9D0-8A1C0C9CC4BD")]
    private class DesktopWallpaper { }

    [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper
    {
        void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitor, [MarshalAs(UnmanagedType.LPWStr)] string file);
        [return: MarshalAs(UnmanagedType.LPWStr)]
        string GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitor);
        void GetMonitorDevicePathAt();
        uint GetMonitorDevicePathCount();
        void GetMonitorRect();
        void SetBackgroundColor();
        void GetBackgroundColor();
        void SetPosition();
        void GetPosition();
        void SetSlideshow();
        void GetSlideshow();
        void SetSlideshowOptions();
        void GetSlideshowOptions();
        void AdvanceSlideshow();
        uint GetStatus();
    }

    private static IDesktopWallpaper Manager => (IDesktopWallpaper)new DesktopWallpaper();

    public static string Current()
    {
        var desktop = Manager;
        if ((desktop.GetStatus() & 2) != 0)
            throw new InvalidOperationException("Melody will not replace a Windows slideshow. Choose a fixed picture first.");
        return desktop.GetWallpaper(null);
    }

    public static void Set(string file) => Manager.SetWallpaper(null, file);
}
