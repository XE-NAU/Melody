using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Track = Melody.GuestCatalog.Track;

namespace Melody;

public partial class Widget : Window
{
    private readonly Settings settings;
    private readonly MainWindow home;
    private readonly Action save;
    private string? shownId;

    internal Widget(MainWindow home, Settings settings, Action save)
    {
        this.home = home;
        this.settings = settings;
        this.save = save;
        InitializeComponent();
        UpdatePin();
        ScoreView.Show(null);
        SizeChanged += (_, _) =>
        {
            if (IsLoaded && double.IsFinite(Left) && double.IsFinite(Top)) FitWindow();
        };
    }

    internal void ApplyAppearance()
    {
        GlassBrush.Color = ((SolidColorBrush)Application.Current.Resources["Rail"]).Color;
        GlassBrush.Opacity = settings.WidgetOpacity;
        bool cover = settings.Scene == "Cover";
        CoverHost.Visibility = cover ? Visibility.Visible : Visibility.Collapsed;
        Art.Visibility = cover ? Visibility.Collapsed : Visibility.Visible;
        if (!cover) Art.SetScene(settings.Scene, settings.Clip);
    }

    internal void ShowTrack(Track? track, bool playing, string? status)
    {
        TitleLine.Text = track?.Title ?? "Nothing playing";
        ArtistLine.Text = status ?? track?.Artist ?? "Open Melody to pick a song";
        Play.Content = playing ? "\uE769" : "\uE768";
        Art.SetPlaying(playing);
        if (track?.Id == shownId) return;
        shownId = track?.Id;
        Pictures.SetUrl(CoverArt, track?.Thumbnail);
    }

    internal void ShowClock(string time, string? countdown, bool paused)
    {
        Time.Content = time;
        CountdownText.Text = countdown ?? "Set a timer";
        CountdownToggle.Content = paused ? "Resume" : "Pause";
        CountdownToggle.Visibility = countdown == null ? Visibility.Collapsed : Visibility.Visible;
    }

    internal void SetMessage(string text)
    {
        Message.Text = text;
        Message.ToolTip = text;
        Message.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void PositionWidget(object sender, RoutedEventArgs e)
    {
        var work = SystemParameters.WorkArea;
        Left = settings.Left ?? work.Right - Width - 24;
        Top = settings.Top ?? work.Top + 32;
        FitWindow();
        if (!Topmost) LowerWindow();
    }

    private void FitWindow()
    {
        var work = SystemParameters.WorkArea;
        Left = Math.Clamp(Left, work.Left, Math.Max(work.Left, work.Right - Width));
        Top = Math.Clamp(Top, work.Top, Math.Max(work.Top, work.Bottom - ActualHeight));
    }

    private void DragHeader(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;
        DragMove();
        FitWindow();
        settings.Left = Left;
        settings.Top = Top;
        save();
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int cx, int cy, uint flags);

    private void LowerWindow()
    {
        // HWND_BOTTOM without moving, resizing or activating the window.
        if (!SetWindowPos(new WindowInteropHelper(this).Handle, 1, 0, 0, 0, 0, 0x13))
            SetMessage(new Win32Exception(Marshal.GetLastWin32Error()).Message);
    }

    private void WidgetDeactivated(object? sender, EventArgs e)
    {
        if (!Topmost && IsVisible && IsLoaded) LowerWindow();
    }

    private void UpdatePin()
    {
        Topmost = settings.Pinned;
        PinButton.Content = Topmost ? "\uE77A" : "\uE718";
        PinButton.ToolTip = Topmost ? "Send behind other apps" : "Keep on top";
        PinButton.SetResourceReference(ForegroundProperty, Topmost ? "Accent" : "Ink");
    }

    private void PinClick(object sender, RoutedEventArgs e)
    {
        settings.Pinned = !settings.Pinned;
        UpdatePin();
        save();
        if (!Topmost) LowerWindow();
    }

    private void WidgetClosing(object? sender, CancelEventArgs e)
    {
        if (home.Quitting) return;
        e.Cancel = true;
        home.OpenApp();
        home.SetWidgetVisible(false);
    }

    private void OpenClick(object sender, RoutedEventArgs e) => home.OpenApp((string?)((Button)sender).Tag);

    private void ScoreClick(object sender, RoutedEventArgs e)
    {
        if (settings.Scores.Enabled && settings.Scores.Following.Count > 0) home.Sports.NextCard();
        else home.OpenApp("SportsPanel");
    }
}
