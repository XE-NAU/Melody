using System.Globalization;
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
    private TimeSpan _finished;
    private DateTime _lastSecond;
    private string? _lastStatus;
    private bool _matchingPresets;

    public TimePanel()
    {
        InitializeComponent();
        SetFields(TimeSpan.FromMinutes(25));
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

    // Started from the notch, where there are no fields to fill in.
    internal void StartFor(TimeSpan duration)
    {
        if (duration > TimeSpan.Zero && duration < TimeSpan.FromHours(100)) StartTimer(duration);
    }

    internal void CancelTimer() => CancelClick(this, new RoutedEventArgs());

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
        Setup.Visibility = _timer.IsActive ? Visibility.Hidden : Visibility.Visible;
        Active.Visibility = _timer.IsActive ? Visibility.Visible : Visibility.Hidden;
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

    private void ArrangeCards(object sender, SizeChangedEventArgs e)
    {
        // Side by side when both cards fit, otherwise the clock sits above the timer.
        bool wide = e.NewSize.Width >= 660;
        DockPanel.SetDock(ClockCard, wide ? Dock.Left : Dock.Top);
        ClockCard.Width = wide ? (e.NewSize.Width - 16) / 2 : double.NaN;
        ClockCard.Margin = wide ? new Thickness(0, 0, 16, 0) : new Thickness(0, 0, 0, 16);
    }

    private void SelectField(object sender, KeyboardFocusChangedEventArgs e) =>
        ((TextBox)sender).SelectAll();

    private void FocusField(object sender, MouseButtonEventArgs e)
    {
        var field = (TextBox)sender;
        if (!field.IsKeyboardFocused) e.Handled = field.Focus();
    }

    private void FieldChanged(object sender, TextChangedEventArgs e)
    {
        // A preset stays selected only while the fields still hold its duration.
        bool valid = ReadFields(out var duration);
        _matchingPresets = true;
        foreach (RadioButton preset in Presets.Children)
            preset.IsChecked = valid && duration == PresetDuration(preset);
        _matchingPresets = false;
    }

    private void PresetChecked(object sender, RoutedEventArgs e)
    {
        if (!_matchingPresets) SetFields(PresetDuration((RadioButton)sender));
    }

    private static TimeSpan PresetDuration(RadioButton preset) =>
        TimeSpan.FromMinutes(int.Parse((string)preset.Tag, CultureInfo.InvariantCulture));

    private void SetFields(TimeSpan duration)
    {
        Hours.Text = ((int)duration.TotalHours).ToString("00");
        Minutes.Text = duration.Minutes.ToString("00");
        Seconds.Text = duration.Seconds.ToString("00");
        Validation.Visibility = Visibility.Collapsed;
    }

    private bool ReadFields(out TimeSpan duration)
    {
        duration = default;
        if (!ReadField(Hours, 99, out int hours) || !ReadField(Minutes, 59, out int minutes) ||
            !ReadField(Seconds, 59, out int seconds)) return false;
        duration = new TimeSpan(hours, minutes, seconds);
        return duration > TimeSpan.Zero;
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
        StartFromFields();
    }

    private void StartClick(object sender, RoutedEventArgs e) => StartFromFields();

    private void StartFromFields()
    {
        if (ReadFields(out var duration))
        {
            StartTimer(duration);
            return;
        }
        Validation.Text = "Set at least 1 second. Use 0–99 hours and 0–59 minutes and seconds.";
        Validation.Visibility = Visibility.Visible;
    }

    private void StartTimer(TimeSpan duration)
    {
        _alarm?.Close();
        SetFields(duration);
        var now = DateTimeOffset.Now;
        _timer.Start(duration, now);
        Refresh(now);
        if (IsVisible) Toggle.Focus();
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
        _alarm?.Close();
        _finished = duration;
        // No owner: hiding or minimizing the player must not hide the alert.
        _alarm = new Window
        {
            Title = "Melody timer",
            Width = 408,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            UseLayoutRounding = true,
            Topmost = true,
            ContentTemplate = (DataTemplate)FindResource("TimerAlarm"),
            Content = $"Your {Format(duration)} timer has finished."
        };
        // Every way of closing the alert, including Alt+F4, also silences the alarm.
        _alarm.Closed += (_, _) =>
        {
            AlarmSound.Stop();
            _alarm = null;
        };
        _alarm.Show();
        _alarm.Activate();
        AlarmSound.Start();
    }

    private void FocusDismiss(object sender, RoutedEventArgs e) => ((Button)sender).Focus();

    private void DismissClick(object sender, RoutedEventArgs e) => _alarm?.Close();

    private void RestartClick(object sender, RoutedEventArgs e) => StartTimer(_finished);
}
