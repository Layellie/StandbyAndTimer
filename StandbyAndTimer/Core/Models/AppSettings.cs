namespace StandbyAndTimer.Core.Models;

public sealed class AppSettings
{
    public int         StandbyLimitMb        { get; set; }
    public int         FreeLimitMb           { get; set; }
    public bool        AutoPurgeUsePercent   { get; set; }
    public int         StandbyLimitPercent   { get; set; }
    public int         FreeLimitPercent      { get; set; }
    public bool        AutoPurgeEnabled      { get; set; }
    public bool        GameModeEnabled       { get; set; }
    public bool        AutoStartEnabled      { get; set; }
    // Last session's timer state. Saved for reference / export only: it no
    // longer decides start-up (that restored the timer silently on every
    // launch after it had been left on once). TimerLocked does.
    public bool        TimerResolutionActive { get; set; }
    // v2.2.0 two-state lock, kept so settings saved / exported by 2.2.x load
    // as Locked. New code reads TimerLock.
    public bool        TimerLocked           { get; set; }
    // v2.3.0 — the lock on the Timer card: Unlocked / Locked (every start) /
    // InGame (follows the listed games).
    public TimerLockMode TimerLock           { get; set; }
    // Desired timer resolution in 100-ns units: 5000 = 0.5 ms (default), 10000 = 1.0 ms.
    public int           TimerTargetUnits    { get; set; } = 5000;
    public Language    Language              { get; set; } = Language.English;
    public Theme       Theme                 { get; set; } = Theme.Dark;
    // Custom theme accent colour (#RRGGBB) and base surface (true = OLED #000000, false = Dark #0E0F11).
    public string      CustomAccentHex       { get; set; } = "#2563EB";
    public bool        CustomThemePureBlack  { get; set; } = true;
    // The main window's size. Compact is the size every version up to 3.0.16 had.
    public WindowSize  WindowSize            { get; set; }
    public bool        UpdateCheckEnabled    { get; set; } = true;
    // Optional pre-release / beta update channel (off by default).
    public bool        IncludeBetaUpdates    { get; set; }
    // True until the user dismisses the first-run wizard. Defaulting to true
    // means *every* fresh install gets the onboarding overlay; the wizard's
    // Finish handler sets this to false + persists so it never reappears.
    public bool        FirstRunCompleted     { get; set; }

    // v2.1.0 — notification preferences. Default to true so the upgrade path
    // for existing users keeps balloons firing; opt-out happens in Settings.
    public bool        NotifyOnPurge         { get; set; } = true;
    public bool        NotifyOnTimerToggle   { get; set; } = true;
    public bool        NotifyOnGameDetected  { get; set; } = true;
    // 3.0.7: the balloon after Auto maintenance cleaned by itself (it always showed before).
    public bool        NotifyOnAutoClean     { get; set; } = true;

    // v2.1.0 — idle gate for auto-purge. When the flag is on, the monitor
    // only fires a threshold-triggered purge once the user has been idle for
    // at least IdleThresholdMinutes, so gaming / typing isn't interrupted.
    public bool        AutoPurgeIdleOnly     { get; set; }
    // v2.3.0 — purge only the low-priority part of the standby list.
    public bool        LightPurge            { get; set; }
    // Deep purge (modified list + system file cache first). Off by default.
    public bool        DeepPurge             { get; set; }
    // v2.3.0 — automatic purges only while a listed game runs.
    public bool        AutoPurgeOnlyInGames  { get; set; }
    public int         IdleThresholdMinutes  { get; set; } = 5;

    // v2.4.0 — switch the timer off after this many minutes without input
    // (an active timer also keeps Windows from sleeping), back on at the
    // next input. Off by default: unchanged behaviour on upgrade.
    public bool        TimerIdleOffEnabled   { get; set; }
    public int         TimerIdleOffMinutes   { get; set; } = 10;
    // 3.0.6: switch the timer off while the laptop runs on battery.
    public bool        TimerOffOnBattery     { get; set; }

    // 3.0.6: Auto maintenance. Off by default; when on, the "safe" cleanups run
    // the first time the app starts after AutoCleanIntervalDays calendar days
    // (nothing runs in the background). The last run is machine-specific:
    // not taken from an import.
    public bool        AutoCleanEnabled      { get; set; }
    public int         AutoCleanIntervalDays { get; set; } = 7;
    public DateTime?   AutoCleanLastRunUtc   { get; set; }

    // System settings (Administrator badge): GlobalTimerResolutionRequests.
    // The registry value itself is the state; these track the one-time
    // start-up question, whether the app set it (uninstall reverts only
    // then), and when it changed / what Windows started with, for the
    // "restart pending" hint. Machine-specific: not taken from an import.
    public bool        GlobalTimerPromptAnswered { get; set; }
    public bool        GlobalTimerSetByApp       { get; set; }
    public DateTime?   GlobalTimerChangedUtc     { get; set; }
    public bool        GlobalTimerBootValue      { get; set; }

    // Smart cooldown for automatic purges (System settings / Administrator badge):
    // minimum seconds between consecutive auto-purges. Off by default.
    public bool        AutoPurgeCooldownEnabled  { get; set; }
    public int         AutoPurgeCooldownSeconds  { get; set; } = 60;

    // System settings (Administrator badge): when enabled, clicking the close
    // (X) button skips the confirmation dialog, minimizes directly to the tray,
    // and shows a background tray notification.
    public bool        CloseToTrayDirectly       { get; set; }

    // v2.1.0 — global hotkeys for manual purge / timer toggle. Stored as
    // "Ctrl+Alt+P"-style strings so the registry value is human-readable and
    // a future capture-textbox can round-trip via HotkeyBinding.Parse.
    public string      PurgeHotkey           { get; set; } = "Ctrl+Alt+P";
    public string      TimerHotkey           { get; set; } = "Ctrl+Alt+T";
    // v2.2.0 — toggles the AUTO PURGE master switch.
    public string      AutoPurgeHotkey       { get; set; } = "Ctrl+Alt+O";

    public List<GameEntry> Games             { get; set; } = [];

    // Automatic Game Mode list sorting by most-launched games (LaunchCount desc).
    // Off by default so existing manual order stays untouched; dragging a game
    // to reorder manually switches this back off.
    public bool AutoSortGamesByMostPlayed    { get; set; }

    // v2.2.0 — exes the user removed after fullscreen detection auto-added
    // them. Detection never re-adds these; adding one by hand clears it.
    public List<string> IgnoredGamePaths     { get; set; } = [];

    // v3.0.0 — ticked Maintenance cleanup rows (comma-separated target ids,
    // CleanupTargetIds). null = never saved: the default ticks apply; "" = the
    // user unticked everything. A user preference, so an import takes it.
    public string? CleanupSelection          { get; set; }
}
