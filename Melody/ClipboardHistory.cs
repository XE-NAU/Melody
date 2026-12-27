using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Melody;

// What Melody keeps about the clipboard in its settings file.
internal sealed class ClipboardPreferences
{
    public bool Enabled { get; set; } = true;
    public bool Remember { get; set; }
    public List<ClipboardEntry> Items { get; set; } = [];
}

// One piece of copied text.
public sealed class ClipboardEntry
{
    public string Text { get; set; } = "";
    public DateTimeOffset Copied { get; set; }
    public bool Pinned { get; set; }
}

// The rules of the history. They use no windows and no clipboard, so they can be checked on their own.
internal static class ClipboardRules
{
    internal const int HistoryLimit = 30;
    internal const int PinnedLimit = 20;
    internal const int TextLimit = 100_000;

    internal static bool Accepts(string? text) => !string.IsNullOrWhiteSpace(text) && text.Length <= TextLimit;

    // Puts newly copied text at the top of a newest-first list. Text that is already in the list moves up
    // instead of appearing twice. False when the text is empty or too long to keep.
    internal static bool Add(List<ClipboardEntry> entries, string? text, DateTimeOffset now)
    {
        if (!Accepts(text)) return false;
        var entry = entries.Find(item => item.Text == text) ?? new ClipboardEntry { Text = text! };
        entries.Remove(entry);
        entry.Copied = now;
        entries.Insert(0, entry);
        Trim(entries);
        return true;
    }

    // Drops the oldest entries beyond the limits. Pinned and unpinned entries are counted separately.
    private static void Trim(List<ClipboardEntry> entries)
    {
        int pinned = 0, unpinned = 0;
        entries.RemoveAll(entry => entry.Pinned ? ++pinned > PinnedLimit : ++unpinned > HistoryLimit);
    }

    internal static bool CanPin(IEnumerable<ClipboardEntry> entries) => entries.Count(entry => entry.Pinned) < PinnedLimit;

    // Pinned entries first, then the rest. Each group keeps its newest-first order.
    internal static List<ClipboardEntry> Ordered(IEnumerable<ClipboardEntry> entries) =>
        entries.OrderByDescending(entry => entry.Pinned).ToList();

    // The short list for the flyout: pinned entries first, but never so many that the latest copies are pushed out.
    internal static List<ClipboardEntry> Brief(IEnumerable<ClipboardEntry> entries, int count)
    {
        var pinned = entries.Where(entry => entry.Pinned).ToList();
        var recent = entries.Where(entry => !entry.Pinned).ToList();
        int recentShown = Math.Min(recent.Count, Math.Max(count - pinned.Count, count / 2));
        return pinned.Take(count - recentShown).Concat(recent.Take(recentShown)).ToList();
    }

    // What goes into the settings file: pinned entries always, the rest only when the history is remembered.
    internal static List<ClipboardEntry> Saved(IEnumerable<ClipboardEntry> entries, bool remember) =>
        entries.Where(entry => remember || entry.Pinned).ToList();

    // Turns the list from a settings file, which may be old or edited by hand, into a valid newest-first history.
    internal static List<ClipboardEntry> Clean(IEnumerable<ClipboardEntry?>? items, bool remember)
    {
        var entries = Saved((items ?? []).Where(entry => entry != null && Accepts(entry.Text)).Select(entry => entry!), remember)
            .OrderByDescending(entry => entry.Copied)
            .DistinctBy(entry => entry.Text)
            .ToList();
        Trim(entries);
        return entries;
    }

    internal static bool Matches(ClipboardEntry entry, string? filter) =>
        string.IsNullOrWhiteSpace(filter) || entry.Text.Contains(filter.Trim(), StringComparison.OrdinalIgnoreCase);

    // The text as a row shows it: line breaks, tabs and runs of spaces become single spaces, and long text is cut short.
    internal static string Display(string? text, int limit)
    {
        var line = new StringBuilder();
        bool gap = false;
        foreach (char letter in text ?? "")
        {
            if (char.IsWhiteSpace(letter) || char.IsControl(letter))
            {
                gap = line.Length > 0;
                continue;
            }
            if (line.Length + (gap ? 1 : 0) >= limit)
            {
                // Half of a two-part character, such as an emoji, must not be left at the end.
                if (line.Length > 0 && char.IsHighSurrogate(line[^1])) line.Length--;
                return line.Append('…').ToString();
            }
            if (gap) line.Append(' ');
            gap = false;
            line.Append(letter);
        }
        return line.ToString();
    }

    // When the text was copied, in a few words. Days are judged in the time zone of "now".
    internal static string When(DateTimeOffset copied, DateTimeOffset now)
    {
        if (copied == default) return "";
        var age = now - copied;
        if (age < TimeSpan.FromMinutes(1)) return "Just now";
        if (age < TimeSpan.FromHours(1)) return $"{(int)age.TotalMinutes} min ago";
        var local = copied.ToOffset(now.Offset);
        string time = local.ToString("HH:mm", CultureInfo.InvariantCulture);
        int days = (now.Date - local.Date).Days;
        return days == 0 ? time
            : days == 1 ? $"Yesterday {time}"
            : local.ToString(local.Year == now.Year ? "d MMM" : "d MMM yyyy", CultureInfo.InvariantCulture);
    }
}

// The one clipboard history shared by the whole app. Everything here runs on the UI thread.
internal static class ClipboardHistory
{
    private const int ClipboardUpdate = 0x031D;
    private static ClipboardPreferences preferences = new();
    private static List<ClipboardEntry> entries = [];
    private static Action? save;
    private static HwndSource? window;
    private static DispatcherTimer? saveLater;
    private static bool listening;
    private static int changes;

    // Raised when the list or a preference changes.
    internal static event Action? Changed;

    internal static bool Enabled => preferences.Enabled;
    internal static bool Remember => preferences.Remember;
    internal static bool CanPin => ClipboardRules.CanPin(entries);

    // Pinned entries first, then the rest, newest first.
    internal static IReadOnlyList<ClipboardEntry> Entries => ClipboardRules.Ordered(entries);

    internal static void Initialize(ClipboardPreferences preferences, Action save)
    {
        Stop();
        ClipboardHistory.preferences = preferences;
        ClipboardHistory.save = save;
        entries = ClipboardRules.Clean(preferences.Items, preferences.Remember);
        preferences.Items = ClipboardRules.Saved(entries, preferences.Remember);

        // A message-only window is never shown. It exists to hear about clipboard changes and to own Melody's copies.
        window = new HwndSource(new HwndSourceParameters("Melody clipboard") { ParentWindow = -3, WindowStyle = 0 });
        window.AddHook(WindowMessage);
        // Clipboard text that arrives while Remember is on is saved a moment later, so a burst of copies is one save.
        saveLater = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        saveLater.Tick += (_, _) => Save();
        Listen();
        Changed?.Invoke();
    }

    // Stops listening and leaves in the preferences exactly what should be saved.
    internal static void Stop()
    {
        if (window != null)
        {
            if (listening) RemoveClipboardFormatListener(window.Handle);
            window.Dispose();
        }
        window = null;
        listening = false;
        saveLater?.Stop();
        saveLater = null;
        save = null;
        preferences.Items = ClipboardRules.Saved(entries, preferences.Remember);
    }

    // Puts the entry's text back on the clipboard. False when another app kept the clipboard busy.
    internal static async Task<bool> Copy(ClipboardEntry entry)
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            if (attempt > 0) await Task.Delay(30 * attempt);
            if (window == null) return false;
            if (ClipboardText.TryWrite(window.Handle, entry.Text)) return true;
        }
        return false;
    }

    // Adds text as if it had just been copied. The listener ends up here, and so can a check that must not
    // touch the real clipboard.
    internal static void Capture(string text)
    {
        if (!ClipboardRules.Add(entries, text, DateTimeOffset.Now)) return;
        Update(saveNow: false);
        if (preferences.Remember) saveLater?.Start();
    }

    // False when the entry could not be pinned because the limit is reached.
    internal static bool Pin(ClipboardEntry entry)
    {
        if (entry.Pinned || !entries.Contains(entry)) return entry.Pinned;
        if (!CanPin) return false;
        entry.Pinned = true;
        Update();
        return true;
    }

    internal static void Unpin(ClipboardEntry entry)
    {
        if (!entry.Pinned || !entries.Contains(entry)) return;
        entry.Pinned = false;
        Update();
    }

    internal static void Remove(ClipboardEntry entry)
    {
        if (entries.Remove(entry)) Update();
    }

    // Forgets everything that is not pinned.
    internal static void Clear()
    {
        if (entries.RemoveAll(entry => !entry.Pinned) > 0) Update();
    }

    internal static void SetEnabled(bool enabled)
    {
        if (preferences.Enabled == enabled) return;
        preferences.Enabled = enabled;
        Listen();
        Update();
    }

    // Turning this off takes the unpinned history out of the settings file at once; the list on screen stays.
    internal static void SetRemember(bool remember)
    {
        if (preferences.Remember == remember) return;
        preferences.Remember = remember;
        Update();
    }

    private static void Update(bool saveNow = true)
    {
        preferences.Items = ClipboardRules.Saved(entries, preferences.Remember);
        if (saveNow) Save();
        Changed?.Invoke();
    }

    private static void Save()
    {
        saveLater?.Stop();
        save?.Invoke();
    }

    // Windows sends WM_CLIPBOARDUPDATE to the window only while it is registered as a listener.
    private static void Listen()
    {
        if (window == null || listening == preferences.Enabled) return;
        listening = preferences.Enabled
            ? AddClipboardFormatListener(window.Handle)
            : !RemoveClipboardFormatListener(window.Handle);
    }

    private static nint WindowMessage(nint handle, int message, nint wParam, nint lParam, ref bool handled)
    {
        // The clipboard is read after this message has been dealt with, not inside the window procedure.
        if (message == ClipboardUpdate) window?.Dispatcher.InvokeAsync(Read);
        return 0;
    }

    // One copy often changes the clipboard twice, and the app that made it may keep the clipboard open for a
    // moment. So reading waits briefly for the last change and tries a busy clipboard again a few times.
    // The waits are not spent on the UI thread.
    private static async void Read()
    {
        int change = ++changes;
        for (int attempt = 1; attempt <= 6; attempt++)
        {
            await Task.Delay(25 * attempt);
            // A newer change replaces this one, and so does turning the history off.
            if (change != changes || window == null || !listening) return;
            if (!ClipboardText.TryRead(window.Handle, out string? text)) continue;
            if (text != null) Capture(text);
            return;
        }
    }

    [DllImport("user32.dll")]
    private static extern bool AddClipboardFormatListener(nint window);

    [DllImport("user32.dll")]
    private static extern bool RemoveClipboardFormatListener(nint window);
}

// The few Windows clipboard calls Melody needs. Unlike the WPF Clipboard class, they report a busy clipboard
// with a return value instead of an exception, and they never read pictures or files.
internal static class ClipboardText
{
    private const uint UnicodeText = 13;
    private const uint Moveable = 2;

    // Password managers and Windows itself add these formats to mark content that must not be recorded.
    private static readonly uint Excluded = RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
    private static readonly uint Ignored = RegisterClipboardFormat("Clipboard Viewer Ignore");
    private static readonly uint InHistory = RegisterClipboardFormat("CanIncludeInClipboardHistory");

    // False when the clipboard is busy. Otherwise text holds what was copied, or null when there is nothing to keep:
    // no text, private content, or text that Melody put there itself.
    internal static bool TryRead(nint window, out string? text)
    {
        text = null;
        if (GetClipboardOwner() == window) return true;
        if (!OpenClipboard(window)) return false;
        try
        {
            if (!IsPrivate()) text = ReadText();
        }
        finally
        {
            CloseClipboard();
        }
        return true;
    }

    // Replaces the clipboard with the text. The window becomes the clipboard owner, which is how TryRead
    // recognises Melody's own copies.
    internal static bool TryWrite(nint window, string text)
    {
        if (!OpenClipboard(window)) return false;
        try
        {
            if (!EmptyClipboard()) return false;
            char[] letters = (text + '\0').ToCharArray();
            nint memory = GlobalAlloc(Moveable, (nuint)letters.Length * sizeof(char));
            nint start = memory == 0 ? 0 : GlobalLock(memory);
            if (start != 0)
            {
                Marshal.Copy(letters, 0, start, letters.Length);
                GlobalUnlock(memory);
                // From here on the memory belongs to Windows.
                if (SetClipboardData(UnicodeText, memory) != 0) return true;
            }
            if (memory != 0) GlobalFree(memory);
            return false;
        }
        finally
        {
            CloseClipboard();
        }
    }

    private static bool IsPrivate()
    {
        if (IsClipboardFormatAvailable(Excluded) || IsClipboardFormatAvailable(Ignored)) return true;
        if (!IsClipboardFormatAvailable(InHistory)) return false;
        // The format holds one number, and 0 means "keep this out of clipboard histories".
        // A mark that cannot be read is treated as private as well.
        nint data = GetClipboardData(InHistory);
        nint start = data == 0 ? 0 : GlobalLock(data);
        if (start == 0) return true;
        try
        {
            return GlobalSize(data) < sizeof(int) || Marshal.ReadInt32(start) == 0;
        }
        finally
        {
            GlobalUnlock(data);
        }
    }

    private static string? ReadText()
    {
        if (!IsClipboardFormatAvailable(UnicodeText)) return null;
        nint data = GetClipboardData(UnicodeText);
        nint start = data == 0 ? 0 : GlobalLock(data);
        if (start == 0) return null;
        try
        {
            // One character more than the limit is enough to see that the text is too long to keep.
            int length = (int)Math.Min(GlobalSize(data) / sizeof(char), ClipboardRules.TextLimit + 1);
            string text = Marshal.PtrToStringUni(start, length);
            int end = text.IndexOf('\0');
            return end < 0 ? text : text[..end];
        }
        finally
        {
            GlobalUnlock(data);
        }
    }

    [DllImport("user32.dll")]
    private static extern bool OpenClipboard(nint owner);

    [DllImport("user32.dll")]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll")]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll")]
    private static extern nint GetClipboardOwner();

    [DllImport("user32.dll")]
    private static extern bool IsClipboardFormatAvailable(uint format);

    [DllImport("user32.dll")]
    private static extern nint GetClipboardData(uint format);

    [DllImport("user32.dll")]
    private static extern nint SetClipboardData(uint format, nint memory);

    [DllImport("user32.dll", EntryPoint = "RegisterClipboardFormatW", CharSet = CharSet.Unicode)]
    private static extern uint RegisterClipboardFormat(string name);

    [DllImport("kernel32.dll")]
    private static extern nint GlobalAlloc(uint flags, nuint bytes);

    [DllImport("kernel32.dll")]
    private static extern nint GlobalFree(nint memory);

    [DllImport("kernel32.dll")]
    private static extern nint GlobalLock(nint memory);

    [DllImport("kernel32.dll")]
    private static extern bool GlobalUnlock(nint memory);

    [DllImport("kernel32.dll")]
    private static extern nuint GlobalSize(nint memory);
}
