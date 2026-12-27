using System.Drawing;
using Forms = System.Windows.Forms;

namespace Melody;

// The icon beside the clock. Melody keeps running there after its window is closed.
internal sealed class Tray : IDisposable
{
    private readonly Forms.NotifyIcon icon;
    private readonly Forms.ToolStripItem play, widget;
    private readonly Icon standard;
    private Icon? custom;
    private nint customHandle;

    internal Tray(Action open, Action togglePlay, Action next, Action toggleWidget, Action quit)
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Open Melody", null, (_, _) => open());
        menu.Items.Add(new Forms.ToolStripSeparator());
        play = menu.Items.Add("Play", null, (_, _) => togglePlay());
        menu.Items.Add("Next song", null, (_, _) => next());
        menu.Items.Add(new Forms.ToolStripSeparator());
        widget = menu.Items.Add("Show desktop widget", null, (_, _) => toggleWidget());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Quit Melody", null, (_, _) => quit());

        Icon? picture = null;
        if (Environment.ProcessPath is { } program) picture = Icon.ExtractAssociatedIcon(program);
        standard = picture ?? SystemIcons.Application;
        icon = new Forms.NotifyIcon
        {
            Icon = standard, Text = "Melody", ContextMenuStrip = menu, Visible = true
        };
        icon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left) open();
        };
    }

    internal void Update(string? song, bool playing, bool widgetVisible)
    {
        play.Text = playing ? "Pause" : "Play";
        widget.Text = widgetVisible ? "Hide desktop widget" : "Show desktop widget";
        // Windows limits this text to 63 characters.
        string text = song == null ? "Melody" : $"Melody · {song}";
        icon.Text = text.Length > 63 ? text[..62] + "…" : text;
    }

    internal void Hint(string text) => icon.ShowBalloonTip(5000, "Melody", text, Forms.ToolTipIcon.None);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool DestroyIcon(nint icon);

    // Uses the owner's own logo picture when there is one, otherwise Melody's.
    internal void SetIcon(string? picture)
    {
        Icon? chosen = null;
        nint handle = 0;
        try
        {
            if (picture != null && picture.EndsWith(".ico", StringComparison.OrdinalIgnoreCase)) chosen = new Icon(picture, 32, 32);
            else if (picture != null)
            {
                using var full = new Bitmap(picture);
                using var small = new Bitmap(full, new Size(32, 32));
                handle = small.GetHicon();
                chosen = Icon.FromHandle(handle);
            }
        }
        catch (Exception error) when (error is ArgumentException or System.IO.IOException
            or System.Runtime.InteropServices.ExternalException or OutOfMemoryException)
        {
            // Not a picture this can turn into an icon; keep Melody's.
        }
        icon.Icon = chosen ?? standard;
        custom?.Dispose();
        if (customHandle != 0) DestroyIcon(customHandle);
        custom = chosen;
        customHandle = handle;
    }

    public void Dispose()
    {
        icon.Visible = false;
        icon.ContextMenuStrip?.Dispose();
        icon.Dispose();
        custom?.Dispose();
        if (customHandle != 0) DestroyIcon(customHandle);
    }
}
