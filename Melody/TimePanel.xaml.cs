using System.Globalization;
using System.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Melody;

public partial class TimePanel : UserControl
{
    private readonly Countdown _timer = new();
    private readonly DispatcherTimer _ticker = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private Window? _alarm;
    private DateTime _lastSecond;
    private string? _lastStatus;

    public TimePanel()
    {
        InitializeComponent();
        _ticker.Tick += (_, _) => Refresh(DateTimeOffset.Now);
    }

    internal event Action<string, string>? Changed;
    internal bool CanToggle => _timer.IsActive;
    internal bool IsPaused => _timer.IsPaused;

    internal void StartClock()
    {
        _lastStatus = null;
        Refresh(DateTimeOffset.Now);
        _ticker.Start();
    }

    internal void Stop()
    {
        _ticker.Stop();
        _timer.Cancel();
        _alarm?.Close();
    }

    internal void ToggleTimer()
    {
        if (!CanToggle) return;
        var now = DateTimeOffset.Now;
        if (_timer.IsPaused) _timer.Resume(now);
        else _timer.Pause(now);
        Refresh(now);
    }

    private void Refresh(DateTimeOffset now)
    {
        var duration = _timer.Duration;
        if (_timer.TryComplete(now)) ShowAlarm(duration);

        var local = now.DateTime;
        var second = local.AddTicks(-(local.Ticks % TimeSpan.TicksPerSecond));
        bool clockChanged = second != _lastSecond;
        if (clockChanged)
        {
            _lastSecond = second;
            LocalTime.Text = local.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            LocalDate.Text = local.ToLongDateString();
            HourHand.Angle = (local.Hour % 12 + local.Minute / 60d) * 30;
            MinuteHand.Angle = (local.Minute + local.Second / 60d) * 6;
            SecondHand.Angle = local.Second * 6;
        }

        var remaining = _timer.Remaining(now);
        var display = Format(remaining);
        var status = !_timer.IsActive ? "Timer" : _timer.IsPaused ? $"Paused {display}" : display;
        if (_timer.IsActive) Progress.ScaleX = remaining / duration;
        if (!clockChanged && status == _lastStatus) return;

        _lastStatus = status;
        Setup.Visibility = _timer.IsActive ? Visibility.Collapsed : Visibility.Visible;
        Active.Visibility = _timer.IsActive ? Visibility.Visible : Visibility.Collapsed;
        TimerState.Text = !_timer.IsActive ? "Ready" : _timer.IsPaused ? "Paused" : "Running";
        if (_timer.IsActive)
        {
            Remaining.Text = display;
            Toggle.Content = _timer.IsPaused ? "Resume" : "Pause";
            TimerDetail.Text = _timer.IsPaused
                ? $"Paused  ·  {Format(duration)} timer"
                : $"Ends at {(now + remaining).ToLocalTime():HH:mm:ss}";
        }
        Changed?.Invoke(LocalTime.Text, status);
    }

    private static string Format(TimeSpan value)
    {
        int seconds = (int)Math.Ceiling(value.TotalSeconds);
        var minutes = $"{seconds / 60 % 60:00}:{seconds % 60:00}";
        return seconds >= 3600 ? $"{seconds / 3600:00}:{minutes}" : minutes;
    }

    private void SelectField(object sender, KeyboardFocusChangedEventArgs e) =>
        ((TextBox)sender).SelectAll();

    private void FocusField(object sender, MouseButtonEventArgs e)
    {
        var field = (TextBox)sender;
        if (!field.IsKeyboardFocused) e.Handled = field.Focus();
    }

    private void PresetClick(object sender, RoutedEventArgs e)
    {
        int minutes = int.Parse((string)((Button)sender).Tag, CultureInfo.InvariantCulture);
        SetFields(TimeSpan.FromMinutes(minutes));
    }

    private void SetFields(TimeSpan duration)
    {
        Hours.Text = ((int)duration.TotalHours).ToString("00");
        Minutes.Text = duration.Minutes.ToString("00");
        Seconds.Text = duration.Seconds.ToString("00");
        Validation.Visibility = Visibility.Collapsed;
    }

    private static bool ReadField(TextBox field, int max, out int value)
    {
        value = 0;
        return field.Text.Length == 0 ||
               (int.TryParse(field.Text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value <= max);
    }

    private void SetupKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.OriginalSource is not TextBox) return;
        e.Handled = true;
        StartTimer();
    }

    private void StartClick(object sender, RoutedEventArgs e) => StartTimer();

    private void StartTimer()
    {
        if (!ReadField(Hours, 99, out int hours) || !ReadField(Minutes, 59, out int minutes) ||
            !ReadField(Seconds, 59, out int seconds) || hours + minutes + seconds == 0)
        {
            Validation.Text = "Set at least 1 second. Use 0–99 hours and 0–59 minutes and seconds.";
            Validation.Visibility = Visibility.Visible;
            return;
        }

        _alarm?.Close();
        var duration = new TimeSpan(hours, minutes, seconds);
        SetFields(duration);
        var now = DateTimeOffset.Now;
        _timer.Start(duration, now);
        Refresh(now);
        Toggle.Focus();
    }

    private void ToggleClick(object sender, RoutedEventArgs e) => ToggleTimer();

    private void ResetClick(object sender, RoutedEventArgs e)
    {
        var now = DateTimeOffset.Now;
        _timer.Reset(now);
        Refresh(now);
    }

    private void CancelClick(object sender, RoutedEventArgs e)
    {
        _timer.Cancel();
        Refresh(DateTimeOffset.Now);
    }

    private void ShowAlarm(TimeSpan duration)
    {
        // No owner: hiding or minimizing the player must not hide the alert.
        _alarm = new Window
        {
            Title = "Melody timer",
            Width = 340,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            Topmost = true,
            ShowActivated = false,
            ContentTemplate = (DataTemplate)FindResource("TimerAlarm"),
            Content = $"Your {Format(duration)} timer has finished."
        };
        _alarm.Closed += (_, _) => _alarm = null;
        _alarm.Show();
        SystemSounds.Exclamation.Play();
    }

    private void DismissClick(object sender, RoutedEventArgs e) => _alarm?.Close();
}
