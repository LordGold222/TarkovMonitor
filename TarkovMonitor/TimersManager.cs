using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Diagnostics;

namespace TarkovMonitor
{
    internal sealed class TimersManager : IDisposable
    {
        public event EventHandler<TimerChangedEventArgs> RaidTimerChanged;
        public event EventHandler<TimerChangedEventArgs> RunThroughTimerChanged;
        public event EventHandler<TimerChangedEventArgs> ScavCooldownTimerChanged;

        private TimeSpan RunThroughRemainingTime;
        private TimeSpan TimeInRaidTime;
        private TimeSpan ScavCooldownTime;
        private DateTimeOffset? raidStartedAt;
        private DateTimeOffset? runThroughEndsAt;
        private DateTimeOffset? scavCooldownEndsAt;
        private readonly System.Threading.Timer timer;
        private CancellationTokenSource cancellationTokenSource = new();
        private readonly GameWatcher eft;

        public TimersManager(GameWatcher eft)
        {
            this.eft = eft;

            // Get Scav cooldown time from TarkovTracker but ensuring the API has been called and hydrated at least once.
            // without this, the scav cooldown time will be 25.
            // We only need to run this the first time the app starts.
            TarkovTracker.ProgressRetrieved += TarkovTracker_ProgressRetrieved;

            RunThroughRemainingTime = Properties.Settings.Default.runthroughTime;
            
            this.eft.RaidStarted += Eft_RaidStarted;
            this.eft.RaidEnded += Eft_RaidEnded;

            timer = new System.Threading.Timer(TimerElapsed, null, Timeout.Infinite, Timeout.Infinite);
        }

        private void TarkovTracker_ProgressRetrieved(object? sender, EventArgs e)
        {
            ScavCooldownTime = TimeSpan.FromSeconds(TarkovDev.ScavCooldownSeconds());
            Debug.WriteLine($"ScavCooldownTime: {ScavCooldownTime}");
            TarkovTracker.ProgressRetrieved -= TarkovTracker_ProgressRetrieved;
        }

        private void Eft_RaidStarted(object? sender, RaidInfoEventArgs e)
        {
            if (e.RaidInfo.Reconnected)
                return;

            TimeInRaidTime = TimeSpan.Zero;
            RunThroughRemainingTime = Properties.Settings.Default.runthroughTime;
            raidStartedAt = DateTimeOffset.UtcNow;
            runThroughEndsAt = raidStartedAt + RunThroughRemainingTime;
            ScheduleTick(0);

            RaidTimerChanged?.Invoke(this, new TimerChangedEventArgs()
            {
                TimerValue = TimeInRaidTime
            });

            RunThroughTimerChanged?.Invoke(this, new TimerChangedEventArgs()
            {
                TimerValue = RunThroughRemainingTime
            });

        }

        private void Eft_RaidEnded(object? sender, RaidInfoEventArgs e)
        {
            RunThroughRemainingTime = TimeSpan.Zero;
            raidStartedAt = null;
            runThroughEndsAt = null;

            Debug.WriteLine($"Eft_RaidEnded: {e.RaidInfo.RaidType}");

            if (!e.RaidInfo.Reconnected && (e.RaidInfo.RaidType == RaidType.Scav || e.RaidInfo.RaidType == RaidType.PVE))
            {
                ScavCooldownTime = TimeSpan.FromSeconds(TarkovDev.ScavCooldownSeconds());
                scavCooldownEndsAt = DateTimeOffset.UtcNow + ScavCooldownTime;
            }
            ScheduleTick(0);

            RunThroughTimerChanged?.Invoke(this, new TimerChangedEventArgs()
            {
                TimerValue = RunThroughRemainingTime
            });

            ScavCooldownTimerChanged?.Invoke(this, new TimerChangedEventArgs()
            {
                TimerValue = ScavCooldownTime
            });
        }

        private void TimerElapsed(object? state)
        {
            if (cancellationTokenSource.IsCancellationRequested)
                return;

            var now = DateTimeOffset.UtcNow;
            if (raidStartedAt is { } raidStart)
            {
                TimeInRaidTime = now - raidStart;
                RaidTimerChanged?.Invoke(this, new TimerChangedEventArgs { TimerValue = TimeInRaidTime });
            }

            if (runThroughEndsAt is { } runThroughEnd)
            {
                RunThroughRemainingTime = MaxZero(runThroughEnd - now);
                if (RunThroughRemainingTime == TimeSpan.Zero) runThroughEndsAt = null;
                RunThroughTimerChanged?.Invoke(this, new TimerChangedEventArgs { TimerValue = RunThroughRemainingTime });
            }

            if (scavCooldownEndsAt is { } scavEnd)
            {
                ScavCooldownTime = MaxZero(scavEnd - now);
                if (ScavCooldownTime == TimeSpan.Zero) scavCooldownEndsAt = null;
                ScavCooldownTimerChanged?.Invoke(this, new TimerChangedEventArgs { TimerValue = ScavCooldownTime });
            }

            ScheduleTick(1000);
        }

        private static TimeSpan MaxZero(TimeSpan value) => value > TimeSpan.Zero ? value : TimeSpan.Zero;

        private void ScheduleTick(int delay)
        {
            if (raidStartedAt != null || runThroughEndsAt != null || scavCooldownEndsAt != null)
                timer.Change(delay, Timeout.Infinite);
            else
                timer.Change(Timeout.Infinite, Timeout.Infinite);
        }

        public void Dispose()
        {
            cancellationTokenSource.Cancel();
            TarkovTracker.ProgressRetrieved -= TarkovTracker_ProgressRetrieved;
            eft.RaidStarted -= Eft_RaidStarted;
            eft.RaidEnded -= Eft_RaidEnded;
            timer.Dispose();
            cancellationTokenSource.Dispose();
        }
    }

    public class TimerChangedEventArgs : EventArgs
    {
        public TimeSpan TimerValue { get; set; }
    }
}
