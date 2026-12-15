using StandbyAndTimer.Core.Interfaces;
using StandbyAndTimer.Core.Models;
using StandbyAndTimer.Services;

namespace StandbyAndTimer.Tests;

// A light purge often frees too little to get back under the limits. With
// the cooldown off, the monitor then purged again every second.
public class AutoPurgeRepeatTests
{
    private static readonly DateTime T0 = new(2026, 12, 15, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void A_purge_that_did_not_help_is_not_repeated_every_second()
    {
        Assert.False(MemoryMonitorService.IsCooldownComplete(T0, T0.AddSeconds(1),  cooldownSeconds: 0, limitsStillCrossed: true));
        Assert.False(MemoryMonitorService.IsCooldownComplete(T0, T0.AddSeconds(59), cooldownSeconds: 0, limitsStillCrossed: true));
        Assert.True(MemoryMonitorService.IsCooldownComplete(T0,  T0.AddSeconds(60), cooldownSeconds: 0, limitsStillCrossed: true));
    }

    [Fact]
    public void A_purge_that_helped_leaves_the_next_one_free_to_run_at_once() =>
        Assert.True(MemoryMonitorService.IsCooldownComplete(T0, T0.AddSeconds(2), cooldownSeconds: 0, limitsStillCrossed: false));

    [Fact]
    public void The_users_own_cooldown_wins_over_the_built_in_wait() =>
        Assert.True(MemoryMonitorService.IsCooldownComplete(T0, T0.AddSeconds(10), cooldownSeconds: 10, limitsStillCrossed: true));

    private sealed class CountingPurge : IStandbyPurgeService
    {
        public int Count;
        public event EventHandler<PurgeResult>? PurgeSucceeded { add { } remove { } }
        public bool LightMode { get; set; }
        public bool DeepMode  { get; set; }
        public Task<bool> PurgeAsync(PurgeTrigger trigger = PurgeTrigger.Manual)
        {
            Count++;
            return Task.FromResult(true);
        }
    }

    // Limits set so that this PC is always past them (the purge is a fake).
    private static MemoryMonitorService AlwaysPastTheLimits(CountingPurge purge, Func<DateTime> clock) =>
        new(purge, NullProxy.Of<IProcessOptimizationService>(), NullProxy.Of<IIdleMonitor>())
        {
            AutoPurgeEnabled = true, StandbyLimitMb = 1, FreeLimitMb = int.MaxValue, UtcNow = clock,
        };

    [Fact]
    public async Task The_monitor_waits_a_minute_while_the_limits_stay_crossed()
    {
        var purge = new CountingPurge();
        DateTime now = T0;
        using var monitor = AlwaysPastTheLimits(purge, () => now);

        for (int second = 0; second < 60; second++, now = now.AddSeconds(1)) await monitor.TickAsync();
        Assert.Equal(1, purge.Count);

        await monitor.TickAsync();
        Assert.Equal(2, purge.Count);
    }

    [Fact]
    public async Task Limits_crossed_anew_are_purged_at_once()
    {
        var purge = new CountingPurge();
        DateTime now = T0;
        using var monitor = AlwaysPastTheLimits(purge, () => now);

        await monitor.TickAsync();
        monitor.StandbyLimitMb = int.MaxValue;   // back under the limits for one tick
        now = now.AddSeconds(1);
        await monitor.TickAsync();
        monitor.StandbyLimitMb = 1;              // crossed again
        now = now.AddSeconds(1);
        await monitor.TickAsync();

        Assert.Equal(2, purge.Count);
    }
}
