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
    private readonly DispatcherTimer hover = new() { Interval = TimeSpan.FromMilliseconds(160) };
    private readonly DispatcherTimer leave = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private readonly DispatcherTimer settle = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private readonly DispatcherTimer watchdog = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly List<NotchKind> started = [];
    private ForegroundWatch? watch;
    private ScoreCard? card, liveCard;
    private NotchKind current;
    private DateTime liveSeen, reminderUntil;
    private bool wanted, desktopFront, raised, expanded, pinnedOpen, choosing, playing, hasTrack, timing, scoring;
    private int away, covered;
    private string? shownId;

    internal event Action<int>? TimerRequested;
    internal event Action? TimerToggleRequested;
    internal event Action? TimerCancelRequested;
    internal event Action<string>? ArtFailed;

    internal Notch(MainWindow home, Settings settings)
    {
        this.home = home;
        this.settings = settings;
        InitializeComponent();
        WindowTools.HideFromSwitcher(this);
        Board.Show(null);
        Board.NextRequested += () => home.Sports.NextCard();
        Board.PreviousRequested += () => home.Sports.PreviousCard();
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
        settle.Tick += (_, _) =>
        {
            settle.Stop();
            if (!desktopFront || !IsVisible) return;
            raised = true;
            SetWindowPos(Handle, -1, 0, 0, 0, 0, KeepAsIs);
        };
        watchdog.Tick += (_, _) => Watch();
        SizeChanged += (_, _) => Place();
        Closed += (_, _) =>
        {
            watchdog.Stop();
            settle.Stop();
            watch?.Dispose();
        };
    }

    // Picks what the pill shows. A kind the owner chose wins whenever it has something to show. Otherwise the newest
    // thing that started wins while it is still going on, then a paused song, then a match that is not live, then the clock.
    internal static NotchKind Choose(IReadOnlyList<NotchKind> newestFirst, NotchKind? focus,
        bool music, bool timer, bool score, bool track, bool match)
    {
        if (focus == NotchKind.Music && track || focus == NotchKind.Timer && timer || focus == NotchKind.Score && match) return focus.Value;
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
            Collapse(force: true);
            Hide();
        }
    }

    private void Reveal()
    {
        Show();
        if (!settings.NotchAbove && !raised) Lower();
        HoldScores();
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
        Topmost = settings.NotchAbove;
        if (!settings.NotchAbove && IsVisible && !raised) Lower();
        ApplyPin();
        ApplyGlass();
        Render();
    }

    // The pill is see-through; the open panel is kept nearly solid so its controls stay easy to read.
    private void ApplyGlass() =>
        GlassBrush.Opacity = expanded ? Math.Max(settings.NotchOpacity, .9) : settings.NotchOpacity;

    private void ApplyPin()
    {
        PinButton.Content = pinnedOpen ? "\uE77A" : "\uE718";
        PinButton.ToolTip = pinnedOpen ? "The panel stays open. Click to let it close by itself." : "Keep this panel open";
        AutomationProperties.SetName(PinButton, pinnedOpen ? "Unpin: let the panel close by itself" : "Pin: keep the panel open");
        PinButton.SetResourceReference(ForegroundProperty, pinnedOpen ? "Accent" : "Ink");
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
        ScoreBars.SetPlaying(sounding);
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
        PillTime.Text = time.Length > 5 ? time[..5] : time;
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
        Board.Show(match);
        if (match is { Live: true })
        {
            liveCard = match;
            liveSeen = DateTime.UtcNow;
        }
        Render();
    }

    internal void ShowCommentary(bool on)
    {
        VoiceIcon.Text = on ? "\uE767" : "\uE74F";
        VoiceText.Text = on ? "Spoken score updates are on. Click to mute." : "Spoken score updates are off. Click to hear them.";
        AutomationProperties.SetName(Voice, on ? "Mute spoken score updates" : "Speak score updates");
        VoiceIcon.SetResourceReference(ForegroundProperty, on ? "Accent" : "Muted");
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
        NotchKind? focus = settings.NotchFocus switch
        {
            "Music" => NotchKind.Music, "Timer" => NotchKind.Timer, "Score" => NotchKind.Score, _ => null
        };
        current = Choose(started, focus, playing, timing, scoring, hasTrack, card != null);

        bool reminding = now < reminderUntil;
        PillReminder.Visibility = Visible(reminding);
        PillClock.Visibility = Visible(!reminding && current == NotchKind.Clock);
        PillMusic.Visibility = Visible(!reminding && current == NotchKind.Music);
        PillTimer.Visibility = Visible(!reminding && current == NotchKind.Timer);
        PillScore.Visibility = Visible(!reminding && current == NotchKind.Score);
        ScoreBars.Visibility = Visible(playing);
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

    // Normally the notch stays above everything, including while the desktop is shown (Win+D, or a three-finger
    // swipe down). Set to sit behind other windows, it steps in front only once the desktop has really come up:
    // switching windows flashes the desktop for a moment, and the notch must not flicker in and out for that.
    private void ForegroundChanged(nint window, bool desktop)
    {
        desktopFront = desktop;
        if (!IsVisible || window == Handle) return;
        if (settings.NotchAbove) SetWindowPos(Handle, -1, 0, 0, 0, 0, KeepAsIs);
        else if (desktop) settle.Start();
        else
        {
            settle.Stop();
            if (!raised) return;
            raised = false;
            SetWindowPos(Handle, -2, 0, 0, 0, 0, KeepAsIs);
            Lower();
        }
    }

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int cx, int cy, uint flags);

    private nint Handle => new WindowInteropHelper(this).Handle;

    private void Lower() => SetWindowPos(Handle, 1, 0, 0, 0, 0, KeepAsIs);

    // Once a second: step aside for full-screen videos, games and presentations, and close the panel
    // when it was opened by a click and nobody is using it.
    private void Watch()
    {
        // Two looks in a row, so a passing moment (switching windows, a screen flash) never hides the notch.
        covered = !desktopFront && WindowTools.FullScreenInFront(Handle) ? covered + 1 : 0;
        if (covered >= 2 && IsVisible)
        {
            Hide();
            home.Sports.Hold(false);
            home.UpdateScoreWatch();
        }
        else if (covered == 0 && wanted && !IsVisible)
        {
            Reveal();
            home.UpdateScoreWatch();
        }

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
        // Opening the panel on a tab is not the same as the owner choosing that tab.
        choosing = true;
        foreach (RadioButton button in Tabs.Children) button.IsChecked = (string)button.Tag == tab;
        choosing = false;
        reminderUntil = default;
        ApplyGlass();
        HoldScores();
        Panel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)));
    }

    // A pinned panel only closes when it is unpinned, the notch is hidden, or Escape is pressed.
    private void Collapse(bool force = false)
    {
        if (!expanded || (pinnedOpen && !force)) return;
        expanded = false;
        if (pinnedOpen)
        {
            pinnedOpen = false;
            ApplyPin();
        }
        Panel.Visibility = Visibility.Collapsed;
        Pill.Visibility = Visibility.Visible;
        if (IsKeyboardFocusWithin) Keyboard.ClearFocus();
        ApplyGlass();
        HoldScores();
        Render();
    }

    // While the score board is being read, it stays on the same match instead of moving on by itself.
    private void HoldScores() =>
        home.Sports.Hold(expanded && Tabs.Children.OfType<RadioButton>().Any(tab => tab.IsChecked == true && (string)tab.Tag == "ScoreTab"));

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
        if (!settings.NotchAbove && !raised && IsVisible) Lower();
    }

    private void NotchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        Collapse(force: true);
    }

    // The tab the owner picks is also what the pill shows after the panel closes: leave on Scores and the score
    // stays up while music plays.
    private void TabChecked(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not RadioButton { Tag: string tab }) return;
        foreach (FrameworkElement view in Views.Children) view.Visibility = Visible(view.Name == tab);
        HoldScores();
        if (!choosing) Choose(tab);
    }

    // Clicking a tab counts as choosing it even when the panel had already opened on that tab.
    private void TabClicked(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is RadioButton { Tag: string tab }) Choose(tab);
    }

    private void Choose(string tab)
    {
        string? focus = tab switch { "MusicTab" => "Music", "TimerTab" => "Timer", "ScoreTab" => "Score", _ => null };
        if (focus != null && focus != settings.NotchFocus) home.SetNotchFocus(focus);
    }

    private void PresetClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is Button { Tag: string minutes })
            TimerRequested?.Invoke(int.Parse(minutes, CultureInfo.InvariantCulture));
    }

    private void TimerToggleClick(object sender, RoutedEventArgs e) => TimerToggleRequested?.Invoke();
    private void TimerCancelClick(object sender, RoutedEventArgs e) => TimerCancelRequested?.Invoke();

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

    private void MenuOpened(object sender, RoutedEventArgs e)
    {
        foreach (var item in new[] { FocusAuto, FocusMusic, FocusTimer, FocusScore })
            item.IsChecked = (string)item.Tag == settings.NotchFocus;
        AboveItem.IsChecked = settings.NotchAbove;
    }

    private void FocusClick(object sender, RoutedEventArgs e) => home.SetNotchFocus((string)((MenuItem)sender).Tag);
    private void AboveClick(object sender, RoutedEventArgs e) => home.SetNotchAbove(!settings.NotchAbove);

    private void PinClick(object sender, RoutedEventArgs e)
    {
        pinnedOpen = !pinnedOpen;
        ApplyPin();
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
