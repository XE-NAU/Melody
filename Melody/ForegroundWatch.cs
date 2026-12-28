using System.Runtime.InteropServices;

namespace Melody;

// Tells the widget and the notch which window has come to the front, and whether it is the desktop.
// "Show desktop" (Win+D, or a three-finger swipe down) brings the desktop in front of every window.
// Windows' own passing helpers (the window switcher, the taskbar, Start) are not reported.
internal sealed class ForegroundWatch : IDisposable
{
    private delegate void WindowEvent(nint hook, uint kind, nint window, int item, int child, uint thread, uint time);

    // Kept in a field so the delegate stays alive for as long as Windows may call it.
    private readonly WindowEvent handler;
    private nint hook;

    internal event Action<nint, bool>? Changed;

    // Create this on the UI thread; Windows delivers the calls there.
    internal ForegroundWatch()
    {
        handler = Raise;
        hook = SetWinEventHook(3, 3, 0, handler, 0, 0, 0);
    }

    private void Raise(nint source, uint kind, nint window, int item, int child, uint thread, uint time)
    {
        var front = WindowTools.Kind(window);
        if (front != FrontKind.Passing) Changed?.Invoke(window, front == FrontKind.Desktop);
    }

    public void Dispose()
    {
        if (hook != 0) UnhookWinEvent(hook);
        hook = 0;
    }

    [DllImport("user32.dll")]
    private static extern nint SetWinEventHook(uint first, uint last, nint module, WindowEvent handler, uint process, uint thread, uint flags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(nint hook);
}
