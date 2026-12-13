using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace StandbyAndTimer.Core.Models;

// INotifyPropertyChanged so the Game Mode list row refreshes its "custom"
// marker when the per-game switches change. Plain BCL, no toolkit, to keep
// Core free of UI dependencies.
public sealed class GameEntry : INotifyPropertyChanged
{
    private string _displayName = string.Empty;
    private GamePriority _priority = GamePriority.High;
    private bool _allowAutoPurge = true;
    private bool _purgeOnStart;
    private bool _purgeOnExit;
    private bool _timerInGame    = true;
    private int  _launchCount;

    public string DisplayName
    {
        get => _displayName;
        set
        {
            string next = value ?? string.Empty;
            if (string.Equals(_displayName, next, StringComparison.Ordinal)) return;
            _displayName = next;
            Raise();
            Raise(nameof(HasCustomDisplayName));
        }
    }

    public string ExecutablePath { get; init; } = string.Empty;

    /// <summary>Default name derived from the executable filename without extension.</summary>
    public string DefaultDisplayName => Path.GetFileNameWithoutExtension(ExecutablePath);

    /// <summary>True when DisplayName differs from the executable filename (e.g. from library scan or user rename).</summary>
    public bool HasCustomDisplayName =>
        !string.IsNullOrWhiteSpace(_displayName)
        && !string.Equals(_displayName, DefaultDisplayName, StringComparison.OrdinalIgnoreCase);

    /// <summary>True when fullscreen detection added it (shown with an "AUTO" tag); false for user-added.</summary>
    public bool   AutoAdded      { get; init; }

    /// <summary>
    /// High or AboveNormal: that priority class, all cores and the EcoQoS
    /// opt-out while it runs. Unchanged: the app never touches this process
    /// (e.g. Process Lasso owns it).
    /// </summary>
    public GamePriority Priority
    {
        get => _priority;
        set
        {
            if (_priority == value) return;
            _priority = value;
            Raise();
            Raise(nameof(BoostPriority));
            Raise(nameof(HasCustomRules));
        }
    }

    /// <summary>
    /// Whether the app boosts this game at all (Priority is not Unchanged).
    /// The switch from before the priority menu; true picks High.
    /// </summary>
    public bool BoostPriority
    {
        get => _priority != GamePriority.Unchanged;
        set
        {
            if (value != BoostPriority) Priority = value ? GamePriority.High : GamePriority.Unchanged;
        }
    }

    /// <summary>False: automatic standby purges are paused while this game runs (manual purges still work).</summary>
    public bool AllowAutoPurge
    {
        get => _allowAutoPurge;
        set => Set(ref _allowAutoPurge, value);
    }

    /// <summary>
    /// True: one purge (in the chosen mode) as soon as this game starts, before
    /// it fills RAM. Works without AUTO PURGE. Off by default.
    /// </summary>
    public bool PurgeOnStart
    {
        get => _purgeOnStart;
        set => Set(ref _purgeOnStart, value);
    }

    /// <summary>
    /// True: one purge (in the chosen mode) when this game closes, so the cache
    /// it left behind is freed. Works without AUTO PURGE. Off by default.
    /// </summary>
    public bool PurgeOnExit
    {
        get => _purgeOnExit;
        set => Set(ref _purgeOnExit, value);
    }

    /// <summary>
    /// True: the IN GAME timer lock turns the timer on while this game runs.
    /// False: it leaves the timer alone for this game (another running game
    /// that wants it still turns it on). On by default.
    /// </summary>
    public bool TimerInGame
    {
        get => _timerInGame;
        set => Set(ref _timerInGame, value);
    }

    /// <summary>
    /// How many times this listed game was observed starting while the app ran.
    /// Drives automatic "most played" sorting; stored in GameLaunchCounts when > 0.
    /// </summary>
    public int LaunchCount
    {
        get => _launchCount;
        set
        {
            int clamped = Math.Max(0, value);
            if (_launchCount == clamped) return;
            _launchCount = clamped;
            Raise();
            Raise(nameof(HasLaunchCount));
        }
    }

    /// <summary>True once the game has been observed launching at least once.</summary>
    public bool HasLaunchCount => _launchCount > 0;

    // ── What the app found out about the game in this session (never saved) ──

    private bool _isMissing;
    private bool _boostRefused;
    private bool _isRunning;

    /// <summary>
    /// True while this game's executable is seen running in the current monitor tick (never saved).
    /// </summary>
    public bool IsRunning
    {
        get => _isRunning;
        set { if (_isRunning != value) { _isRunning = value; Raise(); } }
    }

    /// <summary>
    /// The exe is not there right now: the drive is not connected, or the
    /// file was moved or deleted. The entry and its rules are kept; the list
    /// shows it dimmed.
    /// </summary>
    public bool IsMissing
    {
        get => _isMissing;
        set { if (_isMissing != value) { _isMissing = value; Raise(); } }
    }

    /// <summary>
    /// The running game did not let its priority be changed (anti-cheat
    /// protected games do not). The timer and purge rules still apply.
    /// </summary>
    public bool BoostRefused
    {
        get => _boostRefused;
        set { if (_boostRefused != value) { _boostRefused = value; Raise(); } }
    }

    /// <summary>True when a per-game switch is not at its default; drives the list row marker.</summary>
    public bool HasCustomRules =>
        _priority != GamePriority.High || !_allowAutoPurge || _purgeOnStart || _purgeOnExit || !_timerInGame;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set(ref bool field, bool value, [CallerMemberName] string? name = null)
    {
        if (field == value) return;
        field = value;
        Raise(name);
        Raise(nameof(HasCustomRules));
    }

    private void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public override string ToString() => DisplayName;
}
