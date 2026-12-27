using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Track = Melody.GuestCatalog.Track;

namespace Melody;

internal enum NotchKind { Clock, Music, Timer, Score }

// The notch: a small see-through pill at the top of the screen. It shows whatever is going on (a song, a running
// timer, a live match) and opens into a panel with every feature when the pointer rests on it.
public partial class Notch : Window
{
    private static readonly TimeSpan Hold = TimeSpan.FromSeconds(60);
    // Without moving, resizing or activating the window.
    private const uint KeepAsIs = 0x13;
    private readonly Settings settings;
    private readonly MainWindow home;
    private readonly Action save;
    private readonly DispatcherTimer hover = new() { Interval = TimeSpan.FromMilliseconds(160) };
    private readonly DispatcherTimer leave = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private readonly DispatcherTimer watchdog = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly List<NotchKind> started = [];
    private ForegroundWatch? watch;
    private ScoreCard? card, liveCard;
    private NotchKind current;
    private DateTime liveSeen, reminderUntil;
    private bool wanted, desktopFront, raised, expanded, playing, hasTrack, timing, scoring;
    private int away;
    private string? shownId;

    internal event Action<int>? TimerRequested;
    internal event Action? TimerToggleRequested;
    internal event Action? TimerCancelRequested;
    internal event Action<string>? ArtFailed;

    internal Notch(MainWindow home, Settings settings, Action save)
    {
        this.home = home;
        this.settings = settings;
        this.save = save;
        InitializeComponent();
        ScoreView.Show(null);
        ShowCommentary(false);
        ShowClock("", null, false);
        Art.Failed += message => ArtFailed?.Invoke(message);
        PillArt.Failed += message => ArtFailed?.Invoke(message);
        hover.Tick += (_, _) =>
        {
            hover.Stop();
            if (IsMouseOver) Expand();
        };
        leave.Tick += (_, _) =>
        {
            leave.Stop();
            if (IsMouseOver) return;
            if (Busy()) leave.Start();
            else Collapse();
        };
        watchdog.Tick += (_, _) => Watch();
        SizeChanged += (_, _) => Place();
        Closed += (_, _) =>
        {
            watchdog.Stop();
            watch?.Dispose();
        };
    }

    // Picks what the pill shows. The newest thing that started wins while it is still going on; otherwise the pill
    // falls back to a paused song, then to a match that is not live, then to the clock.
    internal static NotchKind Choose(IReadOnlyList<NotchKind> newestFirst, bool music, bool timer, bool score, bool track, bool match)
    {
        foreach (var kind in newestFirst)
            if (kind == NotchKind.Music ? music : kind == NotchKind.Timer ? timer : kind == NotchKind.Score && score) return kind;
        return track ? NotchKind.Music : match ? NotchKind.Score : NotchKind.Clock;
    }

    internal void SetShown(bool shown)
    {
        wanted = shown;
        if (shown)
        {
            Render();
            Reveal();
            watchdog.Start();
        }
        else
        {
            watchdog.Stop();
            Collapse();
            Hide();
        }
    }

    private void Reveal()
    {
        Show();
        if (!settings.NotchOnTop && !raised) Lower();
    }

    internal void ApplyAppearance()
    {
        Zoom.ScaleX = Zoom.ScaleY = settings.WidgetScale;
        bool cover = settings.Scene == "Cover";
        CoverHost.Visibility = PillCover.Visibility = Visible(cover);
        Art.Visibility = PillArt.Visibility = Visible(!cover);
        if (!cover)
        {
            Art.SetScene(settings.Scene, settings.Clip);
            PillArt.SetScene(settings.Scene, settings.Clip);
        }
        ApplyPin();
        ApplyGlass();
        Render();
    }

    // The pill is see-through; the open panel is kept nearly solid so its controls stay easy to read.
    private void ApplyGlass() =>
        GlassBrush.Opacity = expanded ? Math.Max(settings.NotchOpacity, .9) : settings.NotchOpacity;

    private void ApplyPin()
    {
        bool top = settings.NotchOnTop;
        Topmost = top;
        PinButton.Content = top ? "\uE77A" : "\uE718";
        PinButton.ToolTip = top ? "Pinned above other windows. Click to send it behind them."
            : "Behind other windows. Click to pin it above them.";
        AutomationProperties.SetName(PinButton, top ? "Unpin: send behind other windows" : "Pin above other windows");
        PinButton.SetResourceReference(ForegroundProperty, top ? "Accent" : "Ink");
        if (!top && IsVisible && !raised) Lower();
    }

    internal void ShowLogo(ImageSource? logo)
    {
        LogoImage.Source = logo;
        LogoBox.Visibility = Visible(logo != null);
        LogoMark.Visibility = Visible(logo == null);
    }

    internal void ShowTrack(Track? track, bool isPlaying, string? status)
    {
        TitleLine.Text = PillTitle.Text = track?.Title ?? "Nothing playing";
        ArtistLine.Text = status ?? track?.Artist ?? "Open Melody to pick a song";
        Play.Content = isPlaying ? "\uE769" : "\uE768";
        hasTrack = track != null;
        bool sounding = isPlaying && hasTrack;
        PillBars.SetPlaying(sounding);
        Art.SetPlaying(sounding);
        PillArt.SetPlaying(sounding);
        Mark(NotchKind.Music, ref playing, sounding);
        if (track?.Id != shownId)
        {
            shownId = track?.Id;
            Pictures.SetUrl(Cover, track?.Thumbnail);
            Pictures.SetUrl(PillCover, track?.Thumbnail);
        }
        Render();
    }

    internal void ShowClock(string time, string? countdown, bool paused)
    {
        PillTime.Text = PanelTime.Text = time.Length > 5 ? time[..5] : time;
        PillDate.Text = DateTime.Now.ToString("ddd d MMM");
        Mark(NotchKind.Timer, ref timing, countdown != null);
        string left = countdown?.Replace("Paused ", "") ?? "";
        PillCountdown.Text = left;
        PillCountdown.SetResourceReference(ForegroundProperty, paused ? "Muted" : "Ink");
        PillTimerNote.Text = paused ? "Paused" : "Timer";
        TimerBig.Text = timing ? left : "No timer";
        TimerNote.Text = !timing ? "Start one" : paused ? "Paused" : "Running";
        TimerToggle.Content = paused ? "Resume" : "Pause";
        TimerPresets.Visibility = Visible(!timing);
        TimerActions.Visibility = Visible(timing);
        Render();
    }

    internal void ShowScore(ScoreCard? match)
    {
        card = match;
        ScoreView.Show(match);
        if (match is { Live: true })
        {
            liveCard = match;
            liveSeen = DateTime.UtcNow;
        }
        Render();
    }

    internal void ShowCommentary(bool on)
    {
        Voice.Content = on ? "\uE767" : "\uE74F";
        Voice.ToolTip = on ? "Spoken score updates are on. Click to mute." : "Spoken score updates are muted. Click to hear them.";
        AutomationProperties.SetName(Voice, on ? "Mute spoken score updates" : "Speak score updates");
        Voice.SetResourceReference(ForegroundProperty, on ? "Accent" : "Muted");
    }

    // A reminder that has just gone off takes over the pill for a short while.
    internal void ShowReminder(string message)
    {
        PillMessage.Text = message;
        reminderUntil = DateTime.UtcNow.AddSeconds(20);
        Render();
    }

    private void Mark(NotchKind kind, ref bool state, bool on)
    {
        if (on && !state)
        {
            started.Remove(kind);
            started.Insert(0, kind);
        }
        state = on;
    }

    private void Render()
    {
        var now = DateTime.UtcNow;
        // The score card rotates through followed matches, so a live match stays on the pill for a while
        // after the card has moved on to another one.
        bool live = card is { Live: true } || (liveCard != null && now - liveSeen < Hold);
        if (!live) liveCard = null;
        Mark(NotchKind.Score, ref scoring, live);
        current = Choose(started, settings.NotchMusic && playing, settings.NotchTimer && timing, settings.NotchScores && scoring,
            settings.NotchMusic && hasTrack, settings.NotchScores && card != null);

        bool reminding = now < reminderUntil;
        PillReminder.Visibility = Visible(reminding);
        PillClock.Visibility = Visible(!reminding && current == NotchKind.Clock);
        PillMusic.Visibility = Visible(!reminding && current == NotchKind.Music);
        PillTimer.Visibility = Visible(!reminding && current == NotchKind.Timer);
        PillScore.Visibility = Visible(!reminding && current == NotchKind.Score);
        if (current != NotchKind.Score || (card is { Live: true } ? card : liveCard ?? card) is not { } shown) return;
        PillHomeLogo.Logo = shown.HomeLogo;
        PillHomeLogo.Label = shown.HomeName;
        PillHome.Text = $"{shown.HomeName} {shown.HomeScore}".Trim();
        PillAwayLogo.Logo = shown.AwayLogo;
        PillAwayLogo.Label = shown.AwayName;
        PillAway.Text = $"{shown.AwayScore} {shown.AwayName}".Trim();
        PillDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, shown.Live ? "Accent" : "Muted");
    }

    private static Visibility Visible(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    private void Place()
    {
        var area = SystemParameters.WorkArea;
        Left = area.Left + (area.Width - ActualWidth) / 2;
        Top = area.Top;
    }

    private void NotchLoaded(object sender, RoutedEventArgs e)
    {
        Place();
        if (watch != null) return;
        watch = new ForegroundWatch();
        watch.Changed += ForegroundChanged;
    }

    // Showing the desktop (Win+D, or a three-finger swipe down) must not put the notch away. A pinned notch stays
    // above everything; an unpinned one steps in front only while the desktop is showing.
    private void ForegroundChanged(nint window, bool desktop)
    {
        desktopFront = desktop;
        if (!IsVisible || window == Handle) return;
        if (desktop || settings.NotchOnTop)
        {
            raised = desktop && !settings.NotchOnTop;
            SetWindowPos(Handle, -1, 0, 0, 0, 0, KeepAsIs);
        }
        else if (raised)
        {
            raised = false;
            SetWindowPos(Handle, -2, 0, 0, 0, 0, KeepAsIs);
            Lower();
        }
    }

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int cx, int cy, uint flags);

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int state);

    private nint Handle => new WindowInteropHelper(this).Handle;

    private void Lower() => SetWindowPos(Handle, 1, 0, 0, 0, 0, KeepAsIs);

    // Once a second: step aside for full-screen videos, games and presentations, and close the panel
    // when it was opened by a click and nobody is using it.
    private void Watch()
    {
        bool fullScreen = !desktopFront && SHQueryUserNotificationState(out int state) == 0 && state is 2 or 3 or 4;
        if (fullScreen && IsVisible)
        {
            Collapse();
            Hide();
        }
        else if (!fullScreen && wanted && !IsVisible) Reveal();

        if (!expanded || Busy()) away = 0;
        else if (++away >= 4) Collapse();
        Render();
    }

    private bool Busy() => IsMouseOver || Mouse.Captured != null || (IsActive && Keyboard.FocusedElement is TextBoxBase);

    private void Expand()
    {
        if (expanded) return;
        expanded = true;
        away = 0;
        Pill.Visibility = Visibility.Collapsed;
        Panel.Visibility = Visibility.Visible;
        string tab = DateTime.UtcNow < reminderUntil ? "ReminderTab"
            : current == NotchKind.Timer ? "TimerTab" : current == NotchKind.Score ? "ScoreTab" : "MusicTab";
        foreach (RadioButton button in Tabs.Children) button.IsChecked = (string)button.Tag == tab;
        reminderUntil = default;
        ApplyGlass();
        Panel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)));
    }

    private void Collapse()
    {
        if (!expanded) return;
        expanded = false;
        Panel.Visibility = Visibility.Collapsed;
        Pill.Visibility = Visibility.Visible;
        if (IsKeyboardFocusWithin) Keyboard.ClearFocus();
        ApplyGlass();
        Render();
    }

    private void PointerEntered(object sender, MouseEventArgs e)
    {
        leave.Stop();
        if (!expanded) hover.Start();
    }

    private void PointerLeft(object sender, MouseEventArgs e)
    {
        hover.Stop();
        if (expanded) leave.Start();
    }

    private void PillClick(object sender, RoutedEventArgs e) => Expand();
    private void Touched(object sender, RoutedEventArgs e) => away = 0;

    private void NotchDeactivated(object? sender, EventArgs e)
    {
        if (!IsMouseOver) Collapse();
        if (!settings.NotchOnTop && !raised && IsVisible) Lower();
    }

    private void NotchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        Collapse();
    }

    private void TabChecked(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not RadioButton { Tag: string tab }) return;
        foreach (FrameworkElement view in Views.Children) view.Visibility = Visible(view.Name == tab);
    }

    private void PresetClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is Button { Tag: string minutes })
            TimerRequested?.Invoke(int.Parse(minutes, CultureInfo.InvariantCulture));
    }

    private void TimerToggleClick(object sender, RoutedEventArgs e) => TimerToggleRequested?.Invoke();
    private void TimerCancelClick(object sender, RoutedEventArgs e) => TimerCancelRequested?.Invoke();

    private void ScoreClick(object sender, RoutedEventArgs e)
    {
        if (settings.Scores.Enabled && settings.Scores.Following.Count > 0) home.Sports.NextCard();
        else home.OpenApp("SportsPanel");
    }

    // Opens the page in Melody that matches the tab being looked at.
    private void OpenClick(object sender, RoutedEventArgs e)
    {
        string? tab = expanded ? Tabs.Children.OfType<RadioButton>().FirstOrDefault(button => button.IsChecked == true)?.Tag as string : null;
        Collapse();
        home.OpenApp(tab switch
        {
            "TimerTab" => "TimerPanel",
            "ScoreTab" => "SportsPanel",
            "ReminderTab" => "ReminderPanel",
            "ClipboardTab" => "ClipboardPanel",
            "MixerTab" => "MixerPanel",
            _ => null
        });
    }

    private void MenuOpened(object sender, RoutedEventArgs e) => PinItem.IsChecked = settings.NotchOnTop;

    private void PinClick(object sender, RoutedEventArgs e)
    {
        settings.NotchOnTop = !settings.NotchOnTop;
        ApplyPin();
        save();
    }

    private void CardClick(object sender, RoutedEventArgs e) => home.SetWidgetStyle("Card");
    private void HideClick(object sender, RoutedEventArgs e) => home.SetWidgetVisible(false);
    private void QuitClick(object sender, RoutedEventArgs e) => home.Quit();

    private void NotchClosing(object? sender, CancelEventArgs e)
    {
        if (home.Quitting) return;
        e.Cancel = true;
        home.SetWidgetVisible(false);
    }
}
