using StandbyAndTimer.Core.Models;

namespace StandbyAndTimer.Core.Interfaces;

public interface IMemoryMonitorService : IDisposable
{
    /// <summary>Fired on a thread-pool thread every second with fresh memory data.</summary>
    event EventHandler<MemorySnapshot>? SnapshotUpdated;

    // Configurable thresholds — updated live from the ViewModel without restart.
    int  StandbyLimitMb      { get; set; }
    int  FreeLimitMb         { get; set; }
    bool AutoPurgeUsePercent { get; set; }
    int  StandbyLimitPercent { get; set; }
    int  FreeLimitPercent    { get; set; }
    bool AutoPurgeEnabled    { get; set; }
    bool GameModeEnabled  { get; set; }

    /// <summary>Games that get High priority / all cores (per-game "boost" on).</summary>
    IReadOnlyList<string> GamePaths { get; set; }

    /// <summary>The boosted games (a subset of <see cref="GamePaths"/>) that get Above normal instead of High.</summary>
    IReadOnlyList<string> AboveNormalGamePaths { get; set; }

    /// <summary>Every listed game: checked each tick and reported in <see cref="MemorySnapshot.RunningGamePaths"/>.</summary>
    IReadOnlyList<string> WatchedGamePaths { get; set; }

    /// <summary>Games that pause automatic purges while they run.</summary>
    IReadOnlyList<string> NoAutoPurgeGamePaths { get; set; }

    /// <summary>When true, automatic purges only fire while a listed game runs.</summary>
    bool AutoPurgeOnlyInGames { get; set; }

    /// <summary>When true, threshold-triggered purge fires only after the user has been idle for <see cref="IdleThresholdMs"/>.</summary>
    bool AutoPurgeIdleOnly { get; set; }

    /// <summary>Idle window in milliseconds before an idle-gated purge is allowed to fire.</summary>
    int  IdleThresholdMs   { get; set; }

    /// <summary>Minimum seconds between consecutive automatic purges (0 = no cooldown).</summary>
    int  AutoPurgeCooldownSeconds { get; set; }

    Task StartAsync(CancellationToken cancellationToken);
    Task StopAsync();
}
