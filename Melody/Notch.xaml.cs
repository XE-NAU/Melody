using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Track = Melody.GuestCatalog.Track;

namespace Melody;

internal enum NotchKind { Clock, Music, Timer, Score }

// The notch: a small pill at the top of the screen, shaped like the notch of a laptop. It shows whatever is going
// on (a song, a running timer, a live match) and grows into a panel with every feature when it is clicked.
// Unpinned, it sits on the desktop behind other windows; pinned, it stays above them.
public partial class Notch : Window
{
    // Without moving, resizing or activating the window.
    private const uint KeepAsIs = 0x13;
    private readonly Settings settings;
    private readonly MainWindow home;
    private readonly DispatcherTimer settle = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private readonly DispatcherTimer watchdog = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer volumeShown = new() { Interval = TimeSpan.FromMilliseconds(1600) };
    private readonly List<NotchKind> started = [];
    private ForegroundWatch? watch;
    private ScoreCard? card;
    private NotchKind current;
    private DateTime reminderUntil;
    private bool wanted, desktopFront, raised, expanded, choosing, playing, hasTrack, timing, scoring, seeking, updating, showingVolume;
    private nint front;
    private int covered, idle, morph;
    private double volume;
    private string look = "Clock";
    private string? shownId;

    internal event Action<int>? TimerRequested;
    internal event Action? TimerToggleRequested;
    internal event Action? TimerCancelRequested;
    internal event Action<string>? ArtFailed;
    internal event Action<double>? VolumeRequested;
    internal event Action? MuteRequested;
    internal event Action<TimeSpan>? SeekRequested;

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
        settle.Tick += (_, _) =>
        {
            settle.Stop();
            if (!desktopFront || !IsVisible) return;
            raised = true;
            SetWindowPos(Handle, -1, 0, 0, 0, 0, KeepAsIs);
        };
        volumeShown.Tick += (_, _) =>
        {
            volumeShown.Stop();
            showingVolume = false;
            Render();
        };
        watchdog.Tick += (_, _) => Watch();
        SizeChanged += (_, _) => Place();
        Closed += (_, _) =>
        {
            watchdog.Stop();
            settle.Stop();
            volumeShown.Stop();
            watch?.Dispose();
        };
    }

    // Picks what the pill shows. A kind the owner chose wins whenever it has something to show. Otherwise the newest
    // thing that started wins while it is still going on, then a paused song, then a match, then the clock.
    internal static NotchKind Choose(IReadOnlyList<NotchKind> newestFirst, NotchKind? focus,
        bool music, bool timer, bool score, bool track, bool match)
    {
        if (focus == NotchKind.Music && track || focus == NotchKind.Timer && timer || focus == NotchKind.Score && match) return focus.Value;
        foreach (var kind in newestFirst)
            if (kind == NotchKind.Music ? music : kind == NotchKind.Timer ? timer : kind == NotchKind.Score && score) return kind;
        return track ? NotchKind.Music : match ? NotchKind.Score : NotchKind.Clock;
    }

    // The main figure of a score and the small print in brackets after it: "161/3 (18.3/20 ov)".
    internal static (string Figure, string Note) Split(string score)
    {
        int at = score.IndexOf(" (", StringComparison.Ordinal);
        return at < 0 ? (score.Trim(), "") : (score[..at].Trim(), score[(at + 2)..].TrimEnd(')').Trim());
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
        if (!settings.NotchPinned && !raised) Lower();
        HoldScores();
    }

    internal void ApplyAppearance()
    {
        Zoom.ScaleX = Zoom.ScaleY = settings.WidgetScale;
        bool cover = settings.Scene == "Cover";
        CoverHost.Visibility = PillCover.Visibility = Glow.Visibility = Visible(cover);
        Art.Visibility = PillArt.Visibility = Visible(!cover);
        if (!cover)
        {
            Art.SetScene(settings.Scene, settings.Clip);
            PillArt.SetScene(settings.Scene, settings.Clip);
        }
        Topmost = settings.NotchPinned;
        if (!settings.NotchPinned && IsVisible && !raised && !IsActive) Lower();
        ApplyPin();
        ApplyGlass();
        Render();
    }

    // The pill can be see-through; the open panel is kept nearly solid so its controls stay easy to read.
    private void ApplyGlass()
    {
        double strength = expanded ? Math.Max(settings.NotchOpacity, .94) : settings.NotchOpacity;
        GlassBrush.BeginAnimation(Brush.OpacityProperty, new DoubleAnimation(strength, TimeSpan.FromMilliseconds(220)));
        Face.Effect = settings.NotchOpacity < .8 ? (Effect)FindResource("Shade") : null;
    }

    private void ApplyPin()
    {
        bool pinned = settings.NotchPinned;
        PinButton.Content = pinned ? "\uE77A" : "\uE718";
        PinButton.ToolTip = pinned ? "Pinned above other windows. Click to show it on the desktop only." : "Pin above other windows";
        AutomationProperties.SetName(PinButton, pinned ? "Unpin: show the notch on the desktop only" : "Pin: keep the notch above other windows");
        PinButton.SetResourceReference(ForegroundProperty, pinned ? "Accent" : "Ink");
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
        WideBars.SetPlaying(sounding);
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

    // How far the song has played: the line under the music pill and the slider in the open panel.
    internal void ShowProgress(TimeSpan position, TimeSpan total, bool known, string length)
    {
        Seek.IsEnabled = known;
        if (!seeking)
        {
            updating = true;
            Seek.Maximum = known ? total.TotalSeconds : 1;
            Seek.Value = known ? position.TotalSeconds : 0;
            updating = false;
            Elapsed.Text = MainWindow.Clock(known ? position : TimeSpan.Zero);
        }
        Total.Text = length;
        double played = known ? Math.Clamp(position.TotalSeconds / total.TotalSeconds, 0, 1) : 0;
        PillProgressFill.Width = played * PillProgress.ActualWidth;
    }

    internal void ShowVolume(double value)
    {
        volume = value;
        updating = true;
        Volume.Value = value;
        updating = false;
        string icon = value == 0 ? "\uE74F" : value < .34 ? "\uE993" : value < .67 ? "\uE994" : "\uE995";
        Mute.Content = PillVolumeIcon.Text = icon;
        AutomationProperties.SetName(Mute, value == 0 ? "Unmute" : "Mute");
        PillVolumeText.Text = $"{Math.Round(value * 100)}%";
        PillVolumeFill.Width = PillVolumeTrack.Width * value;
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
        // Starting or ending a timer swaps the buttons under it, which changes the height of the open panel.
        bool swapped = (TimerActions.Visibility == Visibility.Visible) != timing;
        Render();
        void Swap()
        {
            TimerPresets.Visibility = Visible(!timing);
            TimerActions.Visibility = Visible(timing);
        }
        if (swapped && expanded) Morph(Swap, false);
        else Swap();
    }

    // Only matches being played right now reach the notch; with none, the pill goes back to the song or the clock.
    internal void ShowScore(ScoreCard? match)
    {
        card = match;
        Board.Show(match);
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
        Mark(NotchKind.Score, ref scoring, card is { Live: true });
        NotchKind? focus = settings.NotchFocus switch
        {
            "Music" => NotchKind.Music, "Timer" => NotchKind.Timer, "Score" => NotchKind.Score, _ => null
        };
        current = Choose(started, focus, playing, timing, scoring, hasTrack, card != null);
        ScoreBars.Visibility = Visible(playing);
        ShowMatch();

        string next = DateTime.UtcNow < reminderUntil ? "Reminder" : showingVolume ? "Volume" : current.ToString();
        if (next == look) return;
        look = next;
        // The pill changes width with what it shows, and springs from one width to the next.
        if (expanded || !IsVisible) ShowLook();
        else Morph(ShowLook, true);
    }

    private void ShowLook()
    {
        PillReminder.Visibility = Visible(look == "Reminder");
        PillVolume.Visibility = Visible(look == "Volume");
        PillClock.Visibility = Visible(look == "Clock");
        PillMusic.Visibility = PillProgress.Visibility = Visible(look == "Music");
        PillTimer.Visibility = Visible(look == "Timer");
        PillScore.Visibility = Visible(look == "Score");
        // The dot of a live match breathes.
        PillDot.BeginAnimation(OpacityProperty, look != "Score" ? null : new DoubleAnimation(1, .3, TimeSpan.FromMilliseconds(900))
        {
            AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever
        });
    }

    private void ShowMatch()
    {
        if (card is not { } match) return;
        var (homeFigure, homeNote) = Split(match.HomeScore);
        var (awayFigure, awayNote) = Split(match.AwayScore);
        // Long scores (a Test match with two innings each) keep only their main figures.
        bool roomy = match.HomeScore.Length + match.AwayScore.Length <= 30;
        PillHomeLogo.Logo = match.HomeLogo;
        PillHomeLogo.Label = match.HomeName;
        PillAwayLogo.Logo = match.AwayLogo;
        PillAwayLogo.Label = match.AwayName;
        Put(PillHome, match.HomeName);
        Put(PillHomeScore, homeFigure);
        Put(PillHomeNote, roomy ? homeNote : "");
        Put(PillAway, match.AwayName);
        Put(PillAwayScore, awayFigure);
        Put(PillAwayNote, roomy ? awayNote : "");
        string state = match.Facts is { } facts ? facts.Clock != "" ? facts.Clock : facts.Break : "";
        PillState.Text = state;
        PillStateBox.Visibility = Visible(state != "");
        PillDot.Visibility = Visible(state == "");
    }

    private static void Put(TextBlock block, string text)
    {
        block.Text = text;
        block.Visibility = Visible(text != "");
    }

    private static Visibility Visible(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    // Changes what is inside the notch, then lets its black body grow or shrink to the new size instead of jumping.
    // Opening uses a spring that swells a little past the size and settles back.
    private void Morph(Action change, bool spring)
    {
        double fromWidth = Shell.ActualWidth, fromHeight = Shell.ActualHeight;
        Shell.BeginAnimation(WidthProperty, null);
        Shell.BeginAnimation(HeightProperty, null);
        change();
        if (!IsVisible || fromWidth <= 0) return;
        UpdateLayout();
        double toWidth = Shell.ActualWidth, toHeight = Shell.ActualHeight;
        int mine = ++morph;
        if (Math.Abs(toWidth - fromWidth) < 1 && Math.Abs(toHeight - fromHeight) < 1)
        {
            Stage.MinHeight = 0;
            return;
        }
        // The window stays tall enough for the whole movement; it shrinks back once the notch has settled.
        Stage.MinHeight = Math.Max(fromHeight, toHeight) + Math.Abs(toHeight - fromHeight) * .12 + Shell.Margin.Bottom;
        var time = TimeSpan.FromMilliseconds(spring ? 420 : 260);
        IEasingFunction ease = spring ? new BackEase { Amplitude = .32, EasingMode = EasingMode.EaseOut }
            : new CubicEase { EasingMode = EasingMode.EaseOut };
        var width = new DoubleAnimation(fromWidth, toWidth, time) { EasingFunction = ease, FillBehavior = FillBehavior.Stop };
        var height = new DoubleAnimation(fromHeight, toHeight, time) { EasingFunction = ease, FillBehavior = FillBehavior.Stop };
        height.Completed += (_, _) =>
        {
            if (mine == morph) Stage.MinHeight = 0;
        };
        Shell.BeginAnimation(WidthProperty, width);
        Shell.BeginAnimation(HeightProperty, height);
    }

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

    // Unpinned, the notch belongs to the desktop: it stays behind every window and steps in front only once the
    // desktop itself has come up (Win+D, or a three-finger swipe down). Switching windows flashes the desktop for a
    // moment, and the notch must not flicker in and out for that, so it waits a moment first.
    // Pinned, it simply stays above everything.
    private void ForegroundChanged(nint window, bool desktop)
    {
        if (window != Handle) front = window;
        desktopFront = desktop;
        if (!IsVisible || window == Handle) return;
        if (settings.NotchPinned) SetWindowPos(Handle, -1, 0, 0, 0, 0, KeepAsIs);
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

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint window);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(nint window);

    private nint Handle => new WindowInteropHelper(this).Handle;

    private void Lower() => SetWindowPos(Handle, 1, 0, 0, 0, 0, KeepAsIs);

    // Once a second: step aside for full-screen videos, games and presentations, and close an open panel that
    // has been left alone.
    private void Watch()
    {
        // Two looks in a row, so a passing moment (switching windows, a screen flash) never hides the notch.
        covered = !desktopFront && WindowTools.FullScreenInFront(Handle) ? covered + 1 : 0;
        if (covered >= 2 && IsVisible)
        {
            Collapse();
            Hide();
            home.Sports.Hold(false);
            home.UpdateScoreWatch();
        }
        else if (covered == 0 && wanted && !IsVisible)
        {
            Reveal();
            home.UpdateScoreWatch();
        }

        // Windows does not always say when the desktop has come to the front or gone again, so once a second the
        // notch looks for itself: it remembers the window being used, and when unpinned puts itself where it belongs.
        if (IsVisible && !IsActive)
        {
            nint window = WindowTools.Front();
            var kind = WindowTools.Kind(window);
            if (kind != FrontKind.Passing && window != Handle)
            {
                front = window;
                bool desktop = kind == FrontKind.Desktop;
                if (settings.NotchPinned) desktopFront = desktop;
                else if (desktop != (raised || settle.IsEnabled)) ForegroundChanged(window, desktop);
            }
        }

        // Clicking anywhere else closes the panel at once. This covers the rest: the panel is open, another window
        // is being used and the pointer has been away from it for a few seconds.
        if (!expanded || IsActive || IsMouseOver || Mouse.Captured != null) idle = 0;
        else if (++idle >= 3) Collapse();
        Render();
    }

    private void Expand()
    {
        if (expanded) return;
        Render();
        expanded = true;
        idle = 0;
        string tab = DateTime.UtcNow < reminderUntil ? "ReminderTab"
            : current == NotchKind.Timer ? "TimerTab" : current == NotchKind.Score ? "ScoreTab" : "MusicTab";
        // Opening the panel on a tab is not the same as the owner choosing that tab.
        choosing = true;
        foreach (RadioButton button in Tabs.Children) button.IsChecked = (string)button.Tag == tab;
        choosing = false;
        reminderUntil = default;
        Grow(1);
        Morph(() =>
        {
            Pill.Visibility = Visibility.Collapsed;
            Panel.Visibility = Visibility.Visible;
        }, true);
        ApplyGlass();
        HoldScores();
        Panel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        });
        Activate();
    }

    // Closing the panel with its own button or Esc hands the keyboard back to the window that was being used,
    // so an unpinned notch goes straight back behind it instead of staying in front until something else is clicked.
    private void Collapse(bool handBack = true)
    {
        if (!expanded) return;
        Render();
        expanded = false;
        Morph(() =>
        {
            Panel.Visibility = Visibility.Collapsed;
            Pill.Visibility = Visibility.Visible;
        }, false);
        if (IsKeyboardFocusWithin) Keyboard.ClearFocus();
        ApplyGlass();
        HoldScores();
        Pill.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
        if (!handBack || !IsActive) return;
        if (front != 0 && IsWindow(front)) SetForegroundWindow(front);
        if (IsActive && !settings.NotchPinned && !raised) Lower();
    }

    // While the score board is being read, it stays on the same match instead of moving on by itself.
    private void HoldScores() =>
        home.Sports.Hold(expanded && Tabs.Children.OfType<RadioButton>().Any(tab => tab.IsChecked == true && (string)tab.Tag == "ScoreTab"));

    // The pill swells a little under the pointer to show that it can be clicked. It opens only when clicked.
    private void Grow(double size)
    {
        var grow = new DoubleAnimation(size, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new BackEase { Amplitude = .6, EasingMode = EasingMode.EaseOut }
        };
        Lift.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        Lift.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
    }

    private void PillEntered(object sender, MouseEventArgs e) => Grow(1.04);
    private void PillLeft(object sender, MouseEventArgs e) => Grow(1);
    private void PillClick(object sender, RoutedEventArgs e) => Expand();
    private void CloseClick(object sender, RoutedEventArgs e) => Collapse();

    // Scrolling over the pill changes the volume of the music; the pill shows the new volume for a moment.
    private void PillWheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        showingVolume = true;
        volumeShown.Stop();
        volumeShown.Start();
        VolumeRequested?.Invoke(Math.Clamp(Math.Round(volume + e.Delta / 120.0 * .05, 3), 0, 1));
        Render();
    }

    private void VolumeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!updating) VolumeRequested?.Invoke(e.NewValue);
    }

    private void MuteClick(object sender, RoutedEventArgs e) => MuteRequested?.Invoke();

    private void SeekPressed(object sender, MouseButtonEventArgs e) => seeking = true;

    private void SeekReleased(object sender, MouseEventArgs e)
    {
        if (!seeking) return;
        seeking = false;
        SeekRequested?.Invoke(TimeSpan.FromSeconds(Seek.Value));
    }

    private void SeekChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (updating) return;
        Elapsed.Text = MainWindow.Clock(TimeSpan.FromSeconds(e.NewValue));
        if (!seeking) SeekRequested?.Invoke(TimeSpan.FromSeconds(e.NewValue));
    }

    private void NotchDeactivated(object? sender, EventArgs e)
    {
        Collapse();
        if (!settings.NotchPinned && !raised && IsVisible) Lower();
    }

    private void NotchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        Collapse();
    }

    // The tab the owner picks is also what the pill shows after the panel closes: leave on Scores and the score
    // stays up while music plays.
    private void TabChecked(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not RadioButton { Tag: string tab }) return;
        void Switch()
        {
            foreach (FrameworkElement view in Views.Children) view.Visibility = Visible(view.Name == tab);
        }
        if (choosing) Switch();
        else
        {
            Morph(Switch, false);
            Views.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)));
            Choose(tab);
        }
        HoldScores();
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
        Collapse(handBack: false);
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
        PinItem.IsChecked = settings.NotchPinned;
    }

    private void FocusClick(object sender, RoutedEventArgs e) => home.SetNotchFocus((string)((MenuItem)sender).Tag);
    private void PinClick(object sender, RoutedEventArgs e) => home.SetNotchPinned(!settings.NotchPinned);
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
