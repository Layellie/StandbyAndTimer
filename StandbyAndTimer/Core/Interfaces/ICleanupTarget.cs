using StandbyAndTimer.Core.Models;

namespace StandbyAndTimer.Core.Interfaces;

/// <summary>One row of the Maintenance tab's cleanup box.</summary>
public interface ICleanupTarget
{
    /// <summary>Stable id (see CleanupTargetIds), persisted.</summary>
    string Id { get; }

    /// <summary>True for targets that must not run while a listed game runs (shader caches).</summary>
    bool BlockedWhileGameRuns { get; }

    /// <summary>Local folder or file paths this target scans/cleans, for Explorer shortcuts.</summary>
    IReadOnlyList<string> Roots => [];

    /// <summary>Optional shell URI (e.g. shell:RecycleBinFolder) when the target has no single folder.</summary>
    string? ShellFolderUri => null;

    /// <summary>What a clean would remove now. Never throws for single files; may throw OperationCanceledException.</summary>
    Task<CleanupScan> ScanAsync(CancellationToken ct);

    /// <summary>Removes what it can; files in use are skipped and counted.</summary>
    Task<CleanupResult> CleanAsync(CancellationToken ct);
}
