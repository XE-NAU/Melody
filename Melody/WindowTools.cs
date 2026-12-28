using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;

namespace Melody;

internal enum FrontKind { Desktop, Passing, Window }

internal static class WindowTools
{
    // What a window that has come to the front is: the desktop, an ordinary window, or one of Windows' own helpers
    // that only pass through (the window switcher, the taskbar, Start), which say nothing about where the owner is working.
    internal static FrontKind Kind(nint window)
    {
        if (window == 0) return FrontKind.Passing;
        var name = new StringBuilder(64);
        GetClassName(window, name, name.Capacity);
        return name.ToString() switch
        {
            "Progman" or "WorkerW" => FrontKind.Desktop,
            "ForegroundStaging" or "MultitaskingViewFrame" or "XamlExplorerHostIslandWindow" or "Shell_TrayWnd"
                or "Shell_SecondaryTrayWnd" or "TopLevelWindowForOverflowXamlIsland" or "Windows.UI.Core.CoreWindow" => FrontKind.Passing,
            _ => FrontKind.Window
        };
    }

    internal static nint Front() => GetForegroundWindow();

    // Keeps a helper window (the widget, the notch, an alert) out of the Alt+Tab list.
    internal static void HideFromSwitcher(Window window)
    {
        void Apply()
        {
            nint handle = new WindowInteropHelper(window).Handle;
            // Extended style: add "tool window", remove "app window".
            if (handle != 0) SetWindowLongPtr(handle, -20, (GetWindowLongPtr(handle, -20) | 0x80) & ~0x40000);
        }
        if (new WindowInteropHelper(window).Handle != 0) Apply();
        else window.SourceInitialized += (_, _) => Apply();
    }

    // True while a full-screen video, game or presentation is in front on the same screen as the given window.
    // Windows has to agree, and the window in front has to cover the screen exactly; a maximized window does not.
    internal static bool FullScreenInFront(nint own)
    {
        if (SHQueryUserNotificationState(out int state) != 0 || state is not (2 or 3 or 4)) return false;
        nint front = GetForegroundWindow();
        if (front == 0 || front == own || front == GetShellWindow()) return false;
        var name = new StringBuilder(64);
        GetClassName(front, name, name.Capacity);
        if (name.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "XamlExplorerHostIslandWindow"
            or "MultitaskingViewFrame" or "ForegroundStaging") return false;

        nint screen = MonitorFromWindow(front, 2);
        var info = new ScreenInfo { Size = Marshal.SizeOf<ScreenInfo>() };
        if (screen != MonitorFromWindow(own, 2) || !GetWindowRect(front, out var area) || !GetMonitorInfo(screen, ref info)) return false;
        return area.Left == info.Screen.Left && area.Top == info.Screen.Top &&
               area.Right == info.Screen.Right && area.Bottom == info.Screen.Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Edges
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ScreenInfo
    {
        public int Size;
        public Edges Screen, Work;
        public uint Flags;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(nint window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr(nint window, int index, nint value);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern nint GetShellWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint window, StringBuilder name, int size);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint window, out Edges area);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint window, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(nint screen, ref ScreenInfo info);

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int state);
}
