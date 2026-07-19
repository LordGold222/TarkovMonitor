using System.Diagnostics;

namespace TarkovMonitor;

internal readonly record struct TimerSnapshot(
    TimeSpan TimeInRaid,
    TimeSpan RunThroughRemaining,
    TimeSpan ScavCooldownRemaining);

internal sealed class TimersManager : IDisposable
{
    public event EventHandler<TimerChangedEventArgs>? RaidTimerChanged;
    public event EventHandler<TimerChangedEventArgs>? RunThroughTimerChanged;
    public event EventHandler<TimerChangedEventArgs>? ScavCooldownTimerChanged;
    public event EventHandler? StateChanged;

    private DateTimeOffset? raidStartedAt;
    private DateTimeOffset? runThroughEndsAt;
    private DateTimeOffset? scavCooldownEndsAt;
    private TimeSpan scavCooldownTime;
    private readonly System.Threading.Timer timer;
    private readonly GameWatcher eft;
    private bool disposed;

    public TimersManager(GameWatcher eft)
    {
        this.eft = eft;
        scavCooldownTime = TimeSpan.FromSeconds(TarkovDev.ScavCooldownSeconds());
        TarkovTracker.ProgressRetrieved += TarkovTracker_ProgressRetrieved;
        eft.RaidStarted += Eft_RaidStarted;
        eft.RaidEnded += Eft_RaidEnded;
        timer = new System.Threading.Timer(DeadlineElapsed, null, Timeout.Infinite, Timeout.Infinite);
    }

    public TimerSnapshot Snapshot
    {
        get
        {
            var now = DateTimeOffset.UtcNow;
            return new(
                raidStartedAt is { } raidStart ? MaxZero(now - raidStart) : TimeSpan.Zero,
                runThroughEndsAt is { } runEnd ? MaxZero(runEnd - now) : TimeSpan.Zero,
                scavCooldownEndsAt is { } scavEnd ? MaxZero(scavEnd - now) : scavCooldownTime);
        }
    }

    private void TarkovTracker_ProgressRetrieved(object? sender, EventArgs e)
    {
        scavCooldownTime = TimeSpan.FromSeconds(TarkovDev.ScavCooldownSeconds());
        Debug.WriteLine($"ScavCooldownTime: {scavCooldownTime}");
        TarkovTracker.ProgressRetrieved -= TarkovTracker_ProgressRetrieved;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Eft_RaidStarted(object? sender, RaidInfoEventArgs e)
    {
        if (e.RaidInfo.Reconnected) return;
        raidStartedAt = DateTimeOffset.UtcNow;
        runThroughEndsAt = raidStartedAt + Properties.Settings.Default.runthroughTime;
        ScheduleDeadline();
        var snapshot = Snapshot;
        RaidTimerChanged?.Invoke(this, new() { TimerValue = snapshot.TimeInRaid });
        RunThroughTimerChanged?.Invoke(this, new() { TimerValue = snapshot.RunThroughRemaining });
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Eft_RaidEnded(object? sender, RaidInfoEventArgs e)
    {
        var runThroughWasActive = runThroughEndsAt is not null;
        raidStartedAt = null;
        runThroughEndsAt = null;
        Debug.WriteLine($"Eft_RaidEnded: {e.RaidInfo.RaidType}");

        if (!e.RaidInfo.Reconnected &&
            (e.RaidInfo.RaidType == RaidType.Scav || e.RaidInfo.RaidType == RaidType.PVE))
        {
            scavCooldownTime = TimeSpan.FromSeconds(TarkovDev.ScavCooldownSeconds());
            scavCooldownEndsAt = DateTimeOffset.UtcNow + scavCooldownTime;
        }
        ScheduleDeadline();
        if (runThroughWasActive)
            RunThroughTimerChanged?.Invoke(this, new() { TimerValue = TimeSpan.Zero });
        ScavCooldownTimerChanged?.Invoke(this, new() { TimerValue = Snapshot.ScavCooldownRemaining });
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void DeadlineElapsed(object? state)
    {
        if (disposed) return;
        var now = DateTimeOffset.UtcNow;
        if (runThroughEndsAt is { } runEnd && runEnd <= now)
        {
            runThroughEndsAt = null;
            RunThroughTimerChanged?.Invoke(this, new() { TimerValue = TimeSpan.Zero });
        }
        if (scavCooldownEndsAt is { } scavEnd && scavEnd <= now)
        {
            scavCooldownEndsAt = null;
            scavCooldownTime = TimeSpan.Zero;
            ScavCooldownTimerChanged?.Invoke(this, new() { TimerValue = TimeSpan.Zero });
        }
        ScheduleDeadline();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ScheduleDeadline()
    {
        var deadline = new[] { runThroughEndsAt, scavCooldownEndsAt }
            .Where(value => value.HasValue)
            .Select(value => value!.Value)
            .DefaultIfEmpty(DateTimeOffset.MaxValue)
            .Min();
        if (deadline == DateTimeOffset.MaxValue)
        {
            timer.Change(Timeout.Infinite, Timeout.Infinite);
            return;
        }
        var delay = Math.Clamp((long)Math.Ceiling((deadline - DateTimeOffset.UtcNow).TotalMilliseconds), 1, int.MaxValue);
        timer.Change((int)delay, Timeout.Infinite);
    }

    private static TimeSpan MaxZero(TimeSpan value) => value > TimeSpan.Zero ? value : TimeSpan.Zero;

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        TarkovTracker.ProgressRetrieved -= TarkovTracker_ProgressRetrieved;
        eft.RaidStarted -= Eft_RaidStarted;
        eft.RaidEnded -= Eft_RaidEnded;
        timer.Dispose();
    }
}

public class TimerChangedEventArgs : EventArgs
{
    public TimeSpan TimerValue { get; set; }
}
