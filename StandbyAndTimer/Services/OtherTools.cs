namespace StandbyAndTimer.Services;

internal enum OtherToolKind
{
    /// <summary>Clears the standby list by itself: two cleaners purge twice.</summary>
    StandbyCleaner,
    /// <summary>Sets the system timer: its own value (e.g. 0.507 ms) loses to the app's 0.5 ms.</summary>
    TimerTool,
}

/// <param name="ExeName">The process name (exe file name without ".exe"), matched without case.</param>
internal sealed record OtherTool(string ExeName, string DisplayName, OtherToolKind Kind);

/// <summary>
/// Well-known programs that do one of the app's jobs. Only names whose exe
/// is known for certain; a program renamed by its user is simply not seen.
/// </summary>
internal static class OtherTools
{
    internal static readonly IReadOnlyList<OtherTool> Known =
    [
        new("Intelligent standby list cleaner ISLC", "ISLC",               OtherToolKind.StandbyCleaner),
        new("memreduct",                             "Mem Reduct",         OtherToolKind.StandbyCleaner),
        new("TimerResolution",                       "TimerResolution",    OtherToolKind.TimerTool),
        new("SetTimerResolution",                    "SetTimerResolution", OtherToolKind.TimerTool),
    ];

    /// <summary>The exe names, for <see cref="RunningGames.Take"/>'s filter.</summary>
    internal static readonly HashSet<string> Names =
        new(Known.Select(t => t.ExeName), StringComparer.OrdinalIgnoreCase);
}
