using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Melody;

// The sound mixer: the output volume, then one line per app that is playing sound. While it is on screen it
// reads the real volumes from Windows once a second, so changes made anywhere else show up here too.
public partial class MixerPanel : UserControl
{
    public static readonly DependencyProperty CompactProperty = DependencyProperty.Register(nameof(Compact),
        typeof(bool), typeof(MixerPanel), new PropertyMetadata(false, (panel, _) => ((MixerPanel)panel).Redraw()));

    // App pictures, shared by every mixer on screen. A null entry means the app has no picture of its own.
    private static readonly ConcurrentDictionary<string, ImageSource?> Icons = new(StringComparer.OrdinalIgnoreCase);

    private readonly DispatcherTimer poll = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly MixerLine master = new(null);
    private readonly ObservableCollection<MixerLine> apps = [];
    private MixerState? shown;
    private bool reading;

    public MixerPanel()
    {
        InitializeComponent();
        Master.Content = master;
        Apps.ItemsSource = apps;
        poll.Tick += (_, _) => Refresh();
        IsVisibleChanged += (_, _) =>
        {
            poll.IsEnabled = IsVisible;
            if (IsVisible) Refresh();
        };
    }

    // The small version for the flyout: tight lines and no explanations.
    public bool Compact
    {
        get => (bool)GetValue(CompactProperty);
        set => SetValue(CompactProperty, value);
    }

    private async void Refresh()
    {
        // While the user holds a slider or a button nothing may move under the pointer; the next tick catches up.
        if (reading || IsMouseCaptureWithin) return;
        reading = true;
        int edits = MixerLine.Edits;
        // Off the window's thread, because Windows can take a moment over it; so can finding a new app's picture.
        var state = await Task.Run(() =>
        {
            var found = AudioMixer.Snapshot();
            foreach (var app in found.Apps)
            {
                if (app.Icon != null) Icons.GetOrAdd(app.Icon, LoadIcon);
            }
            return found;
        });
        reading = false;
        // A reading taken before the user's latest change is already out of date.
        if (IsVisible && !IsMouseCaptureWithin && edits == MixerLine.Edits) Show(state);
    }

    private void Redraw()
    {
        if (shown != null) Show(shown);
    }

    private void Show(MixerState state)
    {
        shown = state;
        bool full = !Compact;
        Master.Visibility = Visible(state.Available);
        NoDevice.Visibility = Visible(!state.Available);
        NoDeviceHint.Visibility = Visible(full);
        AppsTitle.Visibility = Visible(full && state.Available);
        Divider.Visibility = Visible(Compact && state.Apps.Count > 0);
        NoApps.Visibility = Visible(state.Available && state.Apps.Count == 0);
        Help.Visibility = Visible(full && state.Available);

        master.Show(state.Device.Length > 0 ? state.Device : "Speakers", null, true, state.Volume, state.Muted);

        // Lines are kept and moved rather than rebuilt, so a slider keeps the keyboard focus through a refresh.
        for (int index = 0; index < state.Apps.Count; index++)
        {
            var app = state.Apps[index];
            var line = apps.FirstOrDefault(known => known.Key == app.Key);
            if (line == null) apps.Insert(index, line = new MixerLine(app.Key));
            else if (apps.IndexOf(line) != index) apps.Move(apps.IndexOf(line), index);
            ImageSource? picture = null;
            if (app.Icon != null) Icons.TryGetValue(app.Icon, out picture);
            line.Show(app.Name, picture, app.Active, app.Volume, app.Muted);
        }
        while (apps.Count > state.Apps.Count) apps.RemoveAt(apps.Count - 1);
    }

    private static Visibility Visible(bool show) => show ? Visibility.Visible : Visibility.Collapsed;

    private void MuteClick(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is MixerLine line) line.Muted = !line.Muted;
    }

    // A program's picture is the icon inside its file. A Store app has none there, so the Windows shell is
    // asked for the one it shows in the Start menu. Null when there is nothing to show.
    private static ImageSource? LoadIcon(string source)
    {
        IntPtr bitmap = IntPtr.Zero;
        object? item = null;
        try
        {
            BitmapSource picture;
            if (source.StartsWith("shell:", StringComparison.Ordinal))
            {
                var wanted = typeof(IShellItemImageFactory).GUID;
                if (SHCreateItemFromParsingName(source, IntPtr.Zero, wanted, out item) != 0) return null;
                if (item is not IShellItemImageFactory factory) return null;
                if (factory.GetImage(new IconSize { Width = 48, Height = 48 }, IconOnly, out bitmap) != 0) return null;
                picture = Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            }
            else
            {
                using var icon = System.Drawing.Icon.ExtractIcon(source, 0, 48);
                if (icon == null) return null;
                picture = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            }
            // Frozen, so it can be made on a background thread and shown by the window.
            picture.Freeze();
            return picture;
        }
        // Icon files and the shell fail in more ways than can be listed, and a missing picture only means the
        // placeholder is shown; this runs on a background thread, where an escaped error would end the app.
        catch (Exception)
        {
            return null;
        }
        finally
        {
            if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
            if (item != null) Marshal.ReleaseComObject(item);
        }
    }

    private const int IconOnly = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct IconSize
    {
        public int Width, Height;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string name, IntPtr context, in Guid type,
        [MarshalAs(UnmanagedType.IUnknown)] out object? item);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr handle);

    [ComImport, Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(IconSize size, int flags, out IntPtr bitmap);
    }
}

// One line of the mixer as it is drawn. The slider and the mute button set Volume and Muted, which changes
// the real volume straight away; Show takes in what Windows reports without sending it back.
internal sealed class MixerLine(string? key) : INotifyPropertyChanged
{
    private double volume;
    private bool muted;

    public event PropertyChangedEventHandler? PropertyChanged;

    // Counts the changes the user has made, in any mixer.
    public static int Edits { get; private set; }

    // Null for the output device.
    public string? Key => key;
    public bool IsMaster => key == null;
    public string Name { get; private set; } = "";
    public ImageSource? Icon { get; private set; }
    public bool Active { get; private set; }

    // Windows names a device "Speakers (Realtek Audio)": what it is, then what it is plugged into.
    // The first part is the title and the second the small print; apps have "Playing" there instead.
    private int Split => IsMaster && Name.EndsWith(')') ? Name.IndexOf(" (", StringComparison.Ordinal) : -1;
    public string Title => Split > 0 ? Name[..Split] : Name;
    public string Detail => !IsMaster ? Active ? "Playing" : "Not playing"
        : Split > 0 ? Name[(Split + 2)..^1] : "Output device";

    // Shown when there is no picture: speakers, a bell for system sounds, or a blank app.
    public string Symbol => IsMaster ? "\uE7F5" : key == AudioMixer.SystemSounds ? "\uEA8F" : "\uECAA";

    public double Volume
    {
        get => volume;
        set
        {
            value = Math.Round(value);
            if (value == volume) return;
            volume = value;
            Edits++;
            if (key == null) AudioMixer.SetMasterVolume(value);
            else AudioMixer.SetAppVolume(key, value);
            // Turning something up is a request to hear it, as in the Windows mixer.
            if (muted && value > 0) Muted = false;
            Changed();
        }
    }

    public bool Muted
    {
        get => muted;
        set
        {
            if (value == muted) return;
            muted = value;
            Edits++;
            if (key == null) AudioMixer.SetMasterMuted(value);
            else AudioMixer.SetAppMuted(key, value);
            Changed();
        }
    }

    public void Show(string name, ImageSource? icon, bool active, double level, bool silent)
    {
        level = Math.Round(level);
        if (name == Name && icon == Icon && active == Active && level == volume && silent == muted) return;
        (Name, Icon, Active, volume, muted) = (name, icon, active, level, silent);
        Changed();
    }

    // An empty name tells the view that every value may have changed.
    private void Changed() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(""));
}
