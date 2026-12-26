namespace Melody;

internal sealed class Countdown
{
    private DateTimeOffset _deadline;
    private TimeSpan? _pausedRemaining;

    internal TimeSpan Duration { get; private set; }
    internal bool IsActive => Duration > TimeSpan.Zero;
    internal bool IsPaused => _pausedRemaining.HasValue;

    internal void Start(TimeSpan duration, DateTimeOffset now)
    {
        if (duration <= TimeSpan.Zero || duration >= TimeSpan.FromHours(100))
            throw new ArgumentOutOfRangeException(nameof(duration));

        _deadline = now + duration;
        Duration = duration;
        _pausedRemaining = null;
    }

    internal TimeSpan Remaining(DateTimeOffset now)
    {
        if (!IsActive) return TimeSpan.Zero;
        if (_pausedRemaining is { } paused) return paused;

        // A deadline includes time spent asleep or waiting for a busy UI thread.
        var remaining = _deadline - now;
        if (remaining <= TimeSpan.Zero) return TimeSpan.Zero;
        return remaining < Duration ? remaining : Duration;
    }

    internal void Pause(DateTimeOffset now)
    {
        var remaining = Remaining(now);
        if (remaining > TimeSpan.Zero) _pausedRemaining = remaining;
    }

    internal void Resume(DateTimeOffset now)
    {
        if (_pausedRemaining is not { } paused) return;
        _deadline = now + paused;
        _pausedRemaining = null;
    }

    internal void Reset(DateTimeOffset now)
    {
        if (IsPaused) _pausedRemaining = Duration;
        else if (IsActive) _deadline = now + Duration;
    }

    internal void Cancel()
    {
        Duration = TimeSpan.Zero;
        _pausedRemaining = null;
    }

    internal bool TryComplete(DateTimeOffset now)
    {
        if (!IsActive || IsPaused || now < _deadline) return false;
        Cancel();
        return true;
    }
}
