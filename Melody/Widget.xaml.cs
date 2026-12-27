using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Track = Melody.GuestCatalog.Track;

namespace Melody;

public partial class Widget : Window
{
    private delegate void WindowEvent(nint hook, uint kind, nint window, int item, int child, uint thread, uint time);

    private readonly Settings settings;
    private readonly MainWindow home;
    private readonly Action save;
    private readonly WindowEvent foregroundChanged;
    private nint watch;
    private bool raised;
    private string? shownId;

    internal Widget(MainWindow home, Settings settings, Action save)
    {
        this.home = home;
        this.settings = settings;
        this.save = save;
        foregroundChanged = ForegroundChanged;
        InitializeComponent();
        UpdatePin();
        ScoreView.Show(null);
        ShowCommentary(false);
        SizeChanged += (_, _) =>
        {
            if (IsLoaded && double.IsFinite(Left) && double.IsFinite(Top)) FitWindow();
        };
        StateChanged += (_, _) =>
        {
            if (WindowState != WindowState.Normal) WindowState = WindowState.Normal;
        };
        Closed += (_, _) =>
        {
            if (watch != 0) UnhookWinEvent(watch);
        };
    }

    private bool ScoresOnly => settings.WidgetView == "Scores";

    internal void ApplyAppearance()
    {
        GlassBrush.Color = ((SolidColorBrush)Application.Current.Resources["Rail"]).Color;
        GlassBrush.Opacity = settings.WidgetOpacity;
        bool cover = settings.Scene == "Cover";
        CoverHost.Visibility = cover ? Visibility.Visible : Visibility.Collapsed;
        Art.Visibility = cover ? Visibility.Collapsed : Visibility.Visible;
        if (!cover) Art.SetScene(settings.Scene, settings.Clip);

        Header.Visibility = Music.Visibility = TimerRow.Visibility = ScoresOnly ? Visibility.Collapsed : Visibility.Visible;
        ScoreRow.Visibility = settings.WidgetView == "Music" ? Visibility.Collapsed : Visibility.Visible;
        ScoreRow.Margin = new Thickness(0, ScoresOnly ? 0 : 8, 0, 0);
        Body.Margin = ScoresOnly ? new Thickness(8, 7, 10, 7) : new Thickness(16, 10, 16, 14);
        Card.Radius = Edge.Radius = ScoresOnly ? 22 : 30;
        // With a picture behind the widget, the same setting decides how much the panel colour covers it.
        TintBrush.Color = GlassBrush.Color;
        TintBrush.Opacity = Math.Clamp(settings.WidgetOpacity - .4, .05, .6);
        Card.Cursor = ScoresOnly ? Cursors.SizeAll : null;
        ScoreButton.ToolTip = ScoresOnly ? "Drag to move. Click for the next match. Right-click for more." : "Click for the next match";
        Zoom.ScaleX = Zoom.ScaleY = settings.WidgetScale;
        Width = (ScoresOnly ? 318 : 372) * settings.WidgetScale;
        if (IsLoaded) FitWindow();
    }

    internal void ShowPictures(ImageSource? logo, ImageSource? background)
    {
        LogoImage.Source = logo;
        LogoBox.Visibility = logo == null ? Visibility.Collapsed : Visibility.Visible;
        LogoMark.Visibility = logo == null ? Visibility.Visible : Visibility.Collapsed;
        BackdropBrush.ImageSource = background;
        Backdrop.Visibility = Tint.Visibility = background == null ? Visibility.Collapsed : Visibility.Visible;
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

    internal void ShowCommentary(bool on)
    {
        Voice.Content = on ? "\uE767" : "\uE74F";
        Voice.ToolTip = on ? "Spoken score updates are on. Click to mute." : "Spoken score updates are muted. Click to hear them.";
        AutomationProperties.SetName(Voice, on ? "Mute spoken score updates" : "Speak score updates");
        Voice.SetResourceReference(ForegroundProperty, on ? "Accent" : "Muted");
    }

    internal void SetMessage(string text)
    {
        Message.Text = text;
        Message.ToolTip = text;
        Message.Visibility = text.Length == 0 || ScoresOnly ? Visibility.Collapsed : Visibility.Visible;
    }

    private void PositionWidget(object sender, RoutedEventArgs e)
    {
        var work = SystemParameters.WorkArea;
        Left = settings.Left ?? work.Right - Width - 24;
        Top = settings.Top ?? work.Top + 32;
        FitWindow();
        if (!Topmost) LowerWindow();
        // Tells the widget when the desktop comes to the front, so it can stay in view.
        watch = SetWinEventHook(3, 3, 0, foregroundChanged, 0, 0, 0);
    }

    private void FitWindow()
    {
        var work = SystemParameters.WorkArea;
        Left = Math.Clamp(Left, work.Left, Math.Max(work.Left, work.Right - Width));
        Top = Math.Clamp(Top, work.Top, Math.Max(work.Top, work.Bottom - ActualHeight));
    }

    private void KeepPlace()
    {
        FitWindow();
        settings.Left = Left;
        settings.Top = Top;
        save();
    }

    private void DragHeader(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;
        DragMove();
        KeepPlace();
    }

    // With only the score showing there is no header, so the card itself is dragged and a plain click shows the next match.
    private void CardPressed(object sender, MouseButtonEventArgs e)
    {
        if (!ScoresOnly || Within(e.OriginalSource as DependencyObject, Voice)) return;
        e.Handled = true;
        double left = Left, top = Top;
        DragMove();
        if (Math.Abs(Left - left) < 2 && Math.Abs(Top - top) < 2) ScoreClick(sender, e);
        else KeepPlace();
    }

    private static bool Within(DependencyObject? node, DependencyObject parent)
    {
        for (; node != null; node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
            if (node == parent) return true;
        return false;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern nint SetWinEventHook(uint first, uint last, nint module, WindowEvent handler, uint process, uint thread, uint flags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(nint hook);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint window, StringBuilder name, int size);

    // Without moving, resizing or activating the window.
    private const uint KeepAsIs = 0x13;
    private nint Handle => new WindowInteropHelper(this).Handle;

    private void LowerWindow()
    {
        if (!SetWindowPos(Handle, 1, 0, 0, 0, 0, KeepAsIs))
            SetMessage(new Win32Exception(Marshal.GetLastWin32Error()).Message);
    }

    // "Show desktop" (Win+D, or a three-finger swipe down) raises the desktop over every window. The widget
    // belongs on the desktop, so it steps in front until another window is used again.
    private void ForegroundChanged(nint hook, uint kind, nint window, int item, int child, uint thread, uint time)
    {
        if (!IsVisible || window == Handle) return;
        var name = new StringBuilder(64);
        GetClassName(window, name, name.Capacity);
        if (name.ToString() is "WorkerW" or "Progman")
        {
            raised = true;
            SetWindowPos(Handle, -1, 0, 0, 0, 0, KeepAsIs);
        }
        else if (raised)
        {
            raised = false;
            if (Topmost) return;
            SetWindowPos(Handle, -2, 0, 0, 0, 0, KeepAsIs);
            LowerWindow();
        }
    }

    private void WidgetDeactivated(object? sender, EventArgs e)
    {
        if (!Topmost && !raised && IsVisible && IsLoaded) LowerWindow();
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
        if (!Topmost && !raised) LowerWindow();
    }

    private void WidgetClosing(object? sender, CancelEventArgs e)
    {
        if (home.Quitting) return;
        e.Cancel = true;
        home.SetWidgetVisible(false);
    }

    private void OpenClick(object sender, RoutedEventArgs e) => home.OpenApp((sender as FrameworkElement)?.Tag as string);

    private void ScoreClick(object sender, RoutedEventArgs e)
    {
        if (settings.Scores.Enabled && settings.Scores.Following.Count > 0) home.Sports.NextCard();
        else home.OpenApp("SportsPanel");
    }

    private void MenuOpened(object sender, RoutedEventArgs e)
    {
        foreach (var item in new[] { ViewFull, ViewMusic, ViewScores }) item.IsChecked = (string)item.Tag == settings.WidgetView;
        PinItem.IsChecked = settings.Pinned;
    }

    private void ViewClick(object sender, RoutedEventArgs e) => home.SetWidgetView((string)((MenuItem)sender).Tag);
    private void HideClick(object sender, RoutedEventArgs e) => home.SetWidgetVisible(false);
    private void QuitClick(object sender, RoutedEventArgs e) => home.Quit();
}
