using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using StandbyAndTimer.Core.Interfaces;
using StandbyAndTimer.Core.Models;
using StandbyAndTimer.Services;

namespace StandbyAndTimer.ViewModels;

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    // The Game Mode list: which listed games run right now and what that
    // triggers, what the app found out about a game (refused the priority,
    // not on disk), the per-game rules, and adding / removing / starting games.

    // ── What the app finds out about a game while it runs ───────────────────

    // Which listed games refused the priority change at this tick (anti-cheat
    // protected ones do). Said once in the status line when a game starts
    // refusing; the list row's tooltip and the "game started" notification
    // read the mark on the game.
    private bool _anyBoostRefused;

    private void ApplyBoostRefusals(IReadOnlyCollection<string> refused)
    {
        if (refused.Count == 0 && !_anyBoostRefused) return;   // the usual tick
        _anyBoostRefused = refused.Count > 0;
        foreach (var game in Games)
        {
            bool refusedNow = refused.Contains(game.ExecutablePath, StringComparer.OrdinalIgnoreCase);
            if (refusedNow && !game.BoostRefused)
                StatusMessage = string.Format(CultureInfo.CurrentCulture,
                    _localization.GetString("Str_Status_BoostRefused"), game.DisplayName);
            game.BoostRefused = refusedNow;
        }
    }

    // Tests set what exists; the app asks the file system.
    internal Func<string, bool> GameFileExists { get; set; } = File.Exists;

    /// <summary>
    /// Looks again which listed games are there (the window calls it when it
    /// is shown: a drive may have been plugged in since). Off the UI thread:
    /// asking a sleeping disk can take a moment. Nothing checks on a timer.
    /// </summary>
    public async Task RefreshMissingGamesAsync()
    {
        var games  = Games.ToList();
        var exists = GameFileExists;
        try
        {
            bool[] found = await Task.Run(() => games.Select(g => exists(g.ExecutablePath)).ToArray()).ConfigureAwait(true);
            for (int i = 0; i < games.Count; i++) games[i].IsMissing = !found[i];
        }
        catch (Exception ex)
        {
            Logger.Warn($"Looking for the listed games failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    // Launch / open folder found out by trying.
    private bool IsThere(GameEntry game)
    {
        bool there = GameFileExists(game.ExecutablePath);
        game.IsMissing = !there;
        return there;
    }

    // ── Listed games starting and exiting (every monitor tick) ──────────────

    /// <summary>
    /// How long a game has to be gone before it counts as closed. Some games
    /// close and start their own exe again while they launch: in a real log
    /// Rainbow Six did it twice at almost every launch, gone for 7-26 s, and
    /// one launch counted as three, with three notifications and the timer
    /// going on and off each time.
    /// </summary>
    internal const int GameExitGraceMs = 30_000;

    // Tests set the clock.
    internal Func<long> NowMs { get; set; } = () => Environment.TickCount64;

    /// <summary>A listed game runs, or closed less than <see cref="GameExitGraceMs"/> ago.</summary>
    internal bool GameSessionActive => _runningGames.Count > 0;

    private IReadOnlyList<string> _runningGameNames = [];

    /// <summary>Display names of listed games currently running (updated on the monitor tick).</summary>
    public IReadOnlyList<string> RunningGameNames
    {
        get => _runningGameNames;
        private set => SetProperty(ref _runningGameNames, value);
    }

    private void UpdateRunningIndicators()
    {
        var active = new List<string>();
        foreach (var game in Games)
        {
            bool runningNow = _runningGames.TryGetValue(game.ExecutablePath, out long seen) && seen == _lastGameTickMs;
            game.IsRunning = runningNow;
            if (runningNow) active.Add(game.DisplayName);
        }
        if (!_runningGameNames.SequenceEqual(active, StringComparer.Ordinal))
            RunningGameNames = active;
    }

    /// <summary>
    /// Per tick: lets the in-game lock act, then announces each listed game
    /// that was not running before. A game that is gone keeps counting as
    /// running for the grace time, unless it was removed from the list; its
    /// row and the tray show it as closed at once.
    /// </summary>
    internal async Task HandleRunningGamesAsync(IReadOnlyList<string> running)
    {
        // The usual tick: no listed game runs and none did a second ago.
        if (running.Count == 0 && _runningGames.Count == 0)
        {
            if (_runningGameNames.Count > 0 || Games.Any(g => g.IsRunning))
                UpdateRunningIndicators();
            await ApplyGameStateAsync(false).ConfigureAwait(true);
            return;
        }

        long now = _lastGameTickMs = NowMs();
        var started = running.Where(p => !_runningGames.ContainsKey(p)).ToList();
        foreach (string path in running) _runningGames[path] = now;
        var exited = _runningGames
            .Where(g => g.Value != now
                     && (now - g.Value >= GameExitGraceMs || !Games.Any(e => e.ExecutablePath.Equals(g.Key, StringComparison.OrdinalIgnoreCase))))
            .Select(g => g.Key).ToList();
        foreach (string path in exited) _runningGames.Remove(path);
        UpdateRunningIndicators();

        // The IN GAME lock follows only the games that want the timer
        // ("Timer on while it runs"); a game removed from the list meanwhile counts as one.
        bool timerGameRunning = _runningGames.Keys.Any(p =>
            Games.FirstOrDefault(g => g.ExecutablePath.Equals(p, StringComparison.OrdinalIgnoreCase))?.TimerInGame != false);
        await ApplyGameStateAsync(timerGameRunning).ConfigureAwait(true);

        bool purgeNow = false;
        bool launchedAny = false;
        foreach (string path in started)
        {
            var game = Games.FirstOrDefault(g => g.ExecutablePath.Equals(path, StringComparison.OrdinalIgnoreCase));
            if (game is null) continue;   // removed from the list meanwhile
            game.IsMissing = false;       // it runs, so it is there
            game.LaunchCount++;
            launchedAny = true;
            purgeNow |= game.PurgeOnStart;
            GameStartedNotification?.Invoke(this, new GameStartedArgs(game.DisplayName, DescribeGameStart(game)));
            Logger.Info($"Game started: {game.DisplayName}");
        }
        if (launchedAny)
        {
            if (AutoSortGamesByMostPlayed)
                SortGamesByMostPlayed();
            PersistSettings();
        }

        // "Purge once when it starts": one purge for the tick even if two such
        // games start together, in the chosen mode, without AUTO PURGE.
        if (purgeNow)
            await _purgeService.PurgeAsync(PurgeTrigger.GameStart).ConfigureAwait(true);

        // "Purge once: at exit": frees the cache the game left behind; one
        // purge for the tick even if two such games close together.
        bool purgeAtExit = false;
        foreach (string path in exited)
        {
            var game = Games.FirstOrDefault(g => g.ExecutablePath.Equals(path, StringComparison.OrdinalIgnoreCase));
            if (game is null) continue;   // removed from the list meanwhile
            purgeAtExit |= game.PurgeOnExit;
            Logger.Info($"Game exited: {game.DisplayName}");
        }
        if (purgeAtExit)
            await _purgeService.PurgeAsync(PurgeTrigger.GameExit).ConfigureAwait(true);
    }

    // "High priority · Timer on (0.50 ms) · Auto purge paused": only the
    // features that are switched on, as they apply to this game right now.
    private string DescribeGameStart(GameEntry game)
    {
        var parts = new List<string>(3);
        if (GameModeEnabled)
            parts.Add(_localization.GetString(game.BoostPriority && game.BoostRefused
                ? "Str_GameNotify_BoostRefused"
                : game.Priority switch
                {
                    GamePriority.High        => "Str_GameNotify_Boost",
                    GamePriority.AboveNormal => "Str_GameNotify_AboveNormal",
                    _                        => "Str_GameNotify_NoBoost",
                }));
        parts.Add(TimerActive
            ? string.Format(CultureInfo.CurrentCulture, _localization.GetString("Str_GameNotify_TimerOn"), ActualTimerMs)
            : _localization.GetString("Str_GameNotify_TimerOff"));
        if (AutoPurgeEnabled)
            parts.Add(_localization.GetString(game.AllowAutoPurge ? "Str_GameNotify_PurgeOn" : "Str_GameNotify_PurgePaused"));
        if (game.PurgeOnStart)
            parts.Add(_localization.GetString("Str_GameNotify_PurgeAtStart"));
        return string.Join(" · ", parts);
    }

    // ── Fullscreen detection adds a game ────────────────────────────────────

    // Detection already filtered out known non-games and momentary overlays
    // (two consecutive fullscreen polls); what reaches here is added to the
    // list, tagged AUTO, and persisted. Removing it later dismisses it for good.
    private void OnGameDetected(object? sender, string exePath) =>
        Application.Current.Dispatcher.InvokeAsync(() => AutoAddDetectedGame(exePath));

    internal void AutoAddDetectedGame(string exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return;
        // Another exe of the same game folder counts as listed only while it
        // runs. When it does not, it is a launcher or a tool SCAN took for the
        // game, and the exe seen fullscreen is the one to boost.
        if (Games.Any(g => IsSameExecutable(g.ExecutablePath, exePath)
                           || (g.IsRunning && AreSameGameExecutable(g.ExecutablePath, exePath)))) return;
        if (_ignoredGamePaths.Any(ig => AreSameGameExecutable(ig, exePath))) return;

        string name = Path.GetFileNameWithoutExtension(exePath);
        Games.Add(new GameEntry { DisplayName = name, ExecutablePath = exePath, AutoAdded = true });
        SyncMonitorGames();
        PersistSettings();
        StatusMessage = string.Format(CultureInfo.CurrentCulture,
            _localization.GetString("Str_Status_GameAutoAdded"), name);
        Logger.Info($"Game auto-added: {exePath}");

        // App.xaml.cs owns the tray icon and shows the "added" balloon.
        GameAutoDetected?.Invoke(this, exePath);
    }

    public event EventHandler<string>? GameAutoDetected;

    // ── Per-game rules of the selected game ─────────────────────────────────

    // The strip under the Game Mode list. Each change re-syncs the monitor
    // and persists.

    partial void OnSelectedGameChanged(GameEntry? value)
    {
        RemoveGameCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(SelectedGamePriority));
        OnPropertyChanged(nameof(SelectedGameAutoPurge));
        OnPropertyChanged(nameof(SelectedGamePurgeOnce));
        OnPropertyChanged(nameof(SelectedGameTimerInGame));
    }

    /// <summary>The Priority menu's choices, in menu order.</summary>
    public IReadOnlyList<GamePriority> GamePriorities { get; } =
        [GamePriority.High, GamePriority.AboveNormal, GamePriority.Unchanged];

    /// <summary>Applied the next time the game starts (a running, boosted game keeps its class).</summary>
    public GamePriority SelectedGamePriority
    {
        get => SelectedGame?.Priority ?? GamePriority.High;
        set => SetSelectedGameRule(g => g.Priority = value);
    }

    public bool SelectedGameAutoPurge
    {
        get => SelectedGame?.AllowAutoPurge ?? true;
        set => SetSelectedGameRule(g => g.AllowAutoPurge = value);
    }

    /// <summary>The Purge once menu's choices, in menu order.</summary>
    public IReadOnlyList<PurgeOnceOption> PurgeOnceOptions { get; } =
        [PurgeOnceOption.Off, PurgeOnceOption.AtStart, PurgeOnceOption.AtExit, PurgeOnceOption.Both];

    /// <summary>One menu over the game's two switches: purge once at start and / or at exit.</summary>
    public PurgeOnceOption SelectedGamePurgeOnce
    {
        get => SelectedGame is { } g ? PurgeOnceOf(g) : PurgeOnceOption.Off;
        set => SetSelectedGameRule(g => SetPurgeOnce(g, value));
    }

    private static PurgeOnceOption PurgeOnceOf(GameEntry g) => (g.PurgeOnStart, g.PurgeOnExit) switch
    {
        (true, true)  => PurgeOnceOption.Both,
        (true, false) => PurgeOnceOption.AtStart,
        (false, true) => PurgeOnceOption.AtExit,
        _             => PurgeOnceOption.Off,
    };

    private static void SetPurgeOnce(GameEntry g, PurgeOnceOption value)
    {
        g.PurgeOnStart = value is PurgeOnceOption.AtStart or PurgeOnceOption.Both;
        g.PurgeOnExit  = value is PurgeOnceOption.AtExit  or PurgeOnceOption.Both;
    }

    /// <summary>The IN GAME lock turns the timer on while this game runs (applied at the next monitor tick).</summary>
    public bool SelectedGameTimerInGame
    {
        get => SelectedGame?.TimerInGame ?? true;
        set => SetSelectedGameRule(g => g.TimerInGame = value);
    }

    private void SetSelectedGameRule(Action<GameEntry> apply)
    {
        if (SelectedGame is not null) SetGameRule(SelectedGame, apply);
    }

    private void SetGameRule(GameEntry game, Action<GameEntry> apply)
    {
        apply(game);
        OnPropertyChanged(nameof(SelectedGamePriority));
        OnPropertyChanged(nameof(SelectedGameAutoPurge));
        OnPropertyChanged(nameof(SelectedGamePurgeOnce));
        OnPropertyChanged(nameof(SelectedGameTimerInGame));
        SyncMonitorGames();
        PersistSettings();
    }

    // ── Adding, starting and removing games ─────────────────────────────────

    /// <summary>ADD: tick one of the open programs, or go on to the file dialog (AddGame).</summary>
    [RelayCommand]
    private async Task OpenAddGameAsync()
    {
        var dialog = new InstalledGamesViewModel(
            ListOpenPrograms,
            IsExeListed,
            _localization,
            OnOpenProgramsChosen,
            openPrograms: true);
        InstalledGamesDialog = dialog;
        await dialog.LoadAsync();
    }

    // Only the exe itself counts, not another one of its folder: the list may
    // hold a launcher, and this one was picked by hand.
    private bool IsExeListed(InstalledGameCandidate c) =>
        Games.Any(g => IsSameExecutable(g.ExecutablePath, c.ExecutablePath));

    private void OnOpenProgramsChosen(IReadOnlyList<InstalledGameCandidate> candidates)
    {
        CloseInstalledGames();
        int added = 0;
        foreach (var c in candidates)
        {
            if (!File.Exists(c.ExecutablePath) || IsExeListed(c)) continue;
            AddByHand(c.ExecutablePath);
            added++;
        }
        if (added > 1)
            StatusMessage = string.Format(CultureInfo.CurrentCulture, _localization.GetString("Str_Status_GamesAdded"), added);
    }

    [RelayCommand]
    private void AddGame()
    {
        var dlg = new OpenFileDialog
        {
            Title  = _localization.GetString("Str_Game_FileDialogTitle"),
            Filter = _localization.GetString("Str_Game_FileDialogFilter")
        };
        if (dlg.ShowDialog() != true) return;
        CloseInstalledGames();
        AddGameFromPath(dlg.FileName);
    }

    // Tests swap in a fake; the app starts games through the shell.
    internal Func<string, bool> StartGame { get; set; } = GameLauncher.StartUnelevated;
    internal Func<string, bool> RevealGameInExplorer { get; set; } = DownloadsViewModel.OpenExplorerSelect;
    internal Func<CancellationToken, Task<IReadOnlyList<InstalledGameCandidate>>> ScanInstalledGames { get; set; } = InstalledGamesScanner.ScanAsync;
    internal Func<CancellationToken, Task<IReadOnlyList<InstalledGameCandidate>>> ListOpenPrograms { get; set; } = OpenPrograms.ListAsync;

    /// <summary>Double-click on a listed game: start it, not elevated (see GameLauncher).</summary>
    public void LaunchGame(GameEntry game)
    {
        if (!IsThere(game))
        {
            StatusMessage = string.Format(CultureInfo.CurrentCulture,
                _localization.GetString("Str_Status_GameMissing"), game.DisplayName);
            return;
        }
        bool ok = StartGame(game.ExecutablePath);
        StatusMessage = string.Format(CultureInfo.CurrentCulture,
            _localization.GetString(ok ? "Str_Status_GameLaunching" : "Str_Status_GameLaunchFailed"), game.DisplayName);
    }

    [RelayCommand]
    private void LaunchSelectedGame(GameEntry? game)
    {
        if ((game ?? SelectedGame) is { } target)
            LaunchGame(target);
    }

    [RelayCommand]
    private void OpenGameFolder(GameEntry? game)
    {
        if ((game ?? SelectedGame) is not { } target) return;
        if (!IsThere(target))
        {
            StatusMessage = string.Format(CultureInfo.CurrentCulture,
                _localization.GetString("Str_Status_GameMissing"), target.DisplayName);
            return;
        }
        RevealGameInExplorer(target.ExecutablePath);
    }

    [RelayCommand]
    private void RemoveSpecificGame(GameEntry? game)
    {
        if ((game ?? SelectedGame) is not { } target) return;
        SelectedGame = target;
        RemoveGame();
    }

    // ── Rename game dialog ──────────────────────────────────────────────────

    private GameEntry? _renamingGame;

    [ObservableProperty] private bool   _isRenameGameVisible;
    [ObservableProperty] private string _renameGameInput       = string.Empty;
    [ObservableProperty] private string _renameGameDefaultName = string.Empty;

    [RelayCommand]
    private void OpenRenameGame(GameEntry? game)
    {
        if ((game ?? SelectedGame) is not { } target) return;
        _renamingGame         = target;
        RenameGameDefaultName = target.DefaultDisplayName;
        RenameGameInput       = target.DisplayName;
        IsRenameGameVisible   = true;
    }

    [RelayCommand]
    private void SaveRenameGame()
    {
        if (_renamingGame is not { } target)
        {
            IsRenameGameVisible = false;
            return;
        }
        _renamingGame       = null;
        IsRenameGameVisible = false;
        RenameGame(target, RenameGameInput);
    }

    private void RenameGame(GameEntry target, string? name)
    {
        string trimmed = (name ?? string.Empty).Trim();
        string next = trimmed.Length > 0 ? trimmed : target.DefaultDisplayName;
        target.DisplayName = next;
        _gamesView?.Refresh();
        OnPropertyChanged(nameof(HasNoGameSearchMatches));
        UpdateRunningIndicators();
        PersistSettings();
        StatusMessage = string.Format(CultureInfo.CurrentCulture,
            _localization.GetString("Str_Status_GameRenamed"), next);
        Logger.Info($"Game renamed: {target.ExecutablePath} -> {next}");
    }

    [RelayCommand]
    private void ResetRenameGame()
    {
        if (_renamingGame is { } target)
            RenameGameInput = target.DefaultDisplayName;
    }

    [RelayCommand]
    private void CloseRenameGame()
    {
        _renamingGame       = null;
        IsRenameGameVisible = false;
    }

    // ── Ignored games manager ───────────────────────────────────────────────

    public ObservableCollection<IgnoredGameItem> IgnoredGames { get; } = [];

    [ObservableProperty] private bool _isIgnoredGamesVisible;

    public int  IgnoredGamesCount => _ignoredGamePaths.Count;
    public bool HasIgnoredGames   => _ignoredGamePaths.Count > 0;

    public string IgnoredGamesButtonText => IgnoredGamesCount > 0
        ? string.Format(CultureInfo.CurrentCulture, _localization.GetString("Str_Ignored_ButtonCount"), IgnoredGamesCount)
        : _localization.GetString("Str_Ignored_Button");

    private void SyncIgnoredGamesView()
    {
        IgnoredGames.Clear();
        foreach (string path in _ignoredGamePaths.OrderBy(Path.GetFileNameWithoutExtension, StringComparer.CurrentCultureIgnoreCase))
            IgnoredGames.Add(new IgnoredGameItem(Path.GetFileNameWithoutExtension(path), path));
        OnPropertyChanged(nameof(IgnoredGamesCount));
        OnPropertyChanged(nameof(HasIgnoredGames));
        OnPropertyChanged(nameof(IgnoredGamesButtonText));
    }

    [RelayCommand]
    private void OpenIgnoredGames()
    {
        SyncIgnoredGamesView();
        IsIgnoredGamesVisible = true;
    }

    [RelayCommand]
    private void CloseIgnoredGames() => IsIgnoredGamesVisible = false;

    [RelayCommand]
    private void RestoreIgnoredGame(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath) || !_ignoredGamePaths.Remove(exePath)) return;
        SyncIgnoredGamesView();
        SyncMonitorGames();
        PersistSettings();
        string name = Path.GetFileNameWithoutExtension(exePath);
        StatusMessage = string.Format(CultureInfo.CurrentCulture,
            _localization.GetString("Str_Status_IgnoredRestored"), name);
        Logger.Info($"Restored ignored game: {exePath}");
        if (InstalledGamesDialog is { } dlg) _ = dlg.LoadAsync();
    }

    [RelayCommand]
    private void ClearIgnoredGames()
    {
        if (_ignoredGamePaths.Count == 0) return;
        _ignoredGamePaths.Clear();
        SyncIgnoredGamesView();
        SyncMonitorGames();
        PersistSettings();
        StatusMessage = _localization.GetString("Str_Status_IgnoredCleared");
        Logger.Info("Cleared all ignored game paths");
        if (InstalledGamesDialog is { } dlg) _ = dlg.LoadAsync();
    }

    [RelayCommand]
    private async Task OpenInstalledGamesAsync()
    {
        var dialog = new InstalledGamesViewModel(
            ScanInstalledGames,
            c => IsGameAlreadyListed(c.ExecutablePath, c.InstallDirectory, includeIgnored: true),
            _localization,
            OnInstalledGamesChosen);
        InstalledGamesDialog = dialog;
        await dialog.LoadAsync();
    }

    [RelayCommand]
    private void CloseInstalledGames()
    {
        InstalledGamesDialog?.Dispose();
        InstalledGamesDialog = null;
    }

    private void OnInstalledGamesChosen(IReadOnlyList<InstalledGameCandidate> candidates)
    {
        int added = 0;
        foreach (var c in candidates)
        {
            if (string.IsNullOrWhiteSpace(c.ExecutablePath) || !File.Exists(c.ExecutablePath)) continue;
            if (IsGameAlreadyListed(c.ExecutablePath, c.InstallDirectory)) continue;

            Games.Add(new GameEntry
            {
                DisplayName    = !string.IsNullOrWhiteSpace(c.Name)
                               ? c.Name.Trim()
                               : Path.GetFileNameWithoutExtension(c.ExecutablePath),
                ExecutablePath = c.ExecutablePath
            });
            _ignoredGamePaths.Remove(c.ExecutablePath);
            added++;
        }

        CloseInstalledGames();
        if (added > 0)
        {
            SyncIgnoredGamesView();
            SyncMonitorGames();
            PersistSettings();
            StatusMessage = string.Format(CultureInfo.CurrentCulture,
                _localization.GetString("Str_Status_GamesScannedAdded"), added);
            Logger.Info($"Added {added} game(s) from library scan");
        }
    }

    public void AddGameFromPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return;

        if (IsGameAlreadyListed(path))
        {
            StatusMessage = _localization.GetString("Str_Status_GameExists");
            return;
        }
        AddByHand(path);
    }

    private void AddByHand(string path)
    {
        Games.Add(new GameEntry
        {
            DisplayName    = Path.GetFileNameWithoutExtension(path),
            ExecutablePath = path
        });
        // An explicit add overrides an earlier dismissal of the same exe.
        if (_ignoredGamePaths.Remove(path))
            SyncIgnoredGamesView();
        SyncMonitorGames();
        PersistSettings();
        StatusMessage = _localization.GetString("Str_Status_GameAdded");
        Logger.Info($"Game added: {path}");
    }

    // ── Is this game already in the list? ───────────────────────────────────

    /// <summary>
    /// True when <paramref name="exePath"/> matches a game already in <see cref="Games"/>
    /// (including AUTO-added games) by exact path, executable filename, or shared
    /// Steam/Epic install root directory.
    /// </summary>
    internal bool IsGameAlreadyListed(string exePath, string? installDir = null, bool includeIgnored = false)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return false;

        if (includeIgnored && _ignoredGamePaths.Any(ig => AreSameGameExecutable(ig, exePath, installDir)))
            return true;

        return Games.Any(g => AreSameGameExecutable(g.ExecutablePath, exePath, installDir));
    }

    internal static bool AreSameGameExecutable(string existingPath, string candidatePath, string? candidateInstallDir = null)
    {
        if (string.IsNullOrWhiteSpace(existingPath) || string.IsNullOrWhiteSpace(candidatePath))
            return false;

        if (IsSameExecutable(existingPath, candidatePath))
            return true;

        if (!string.IsNullOrWhiteSpace(candidateInstallDir) && IsPathUnderDirectory(existingPath, candidateInstallDir))
            return true;

        string? rootA = TryGetLibraryGameRoot(existingPath);
        string? rootB = TryGetLibraryGameRoot(candidatePath);
        if (rootA is not null && rootB is not null && rootA.Equals(rootB, StringComparison.OrdinalIgnoreCase))
            return true;

        return false;
    }

    // The file name is enough: the monitor matches running games by it.
    private static bool IsSameExecutable(string existingPath, string candidatePath)
    {
        string existingFile = Path.GetFileName(existingPath);
        return existingPath.Equals(candidatePath, StringComparison.OrdinalIgnoreCase)
            || (existingFile.Length > 0 && existingFile.Equals(Path.GetFileName(candidatePath), StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsPathUnderDirectory(string filePath, string dirPath)
    {
        string normDir = dirPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                       + Path.DirectorySeparatorChar;
        string normFile = filePath.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
        return normFile.StartsWith(normDir, StringComparison.OrdinalIgnoreCase);
    }

    private static string? TryGetLibraryGameRoot(string exePath)
    {
        string norm = exePath.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
        foreach (string marker in new[] { @"\steamapps\common\", @"\Epic Games\" })
        {
            int idx = norm.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) continue;
            int folderStart = idx + marker.Length;
            int nextSep = norm.IndexOf(Path.DirectorySeparatorChar, folderStart);
            if (nextSep > folderStart)
                return norm[..nextSep];
        }
        return null;
    }

    [RelayCommand(CanExecute = nameof(CanRemoveGame))]
    private void RemoveGame()
    {
        if (SelectedGame is null) return;
        // Removing an auto-added game means "this is not a game": remember it
        // so detection never adds it again. User-added games just go.
        var  game      = SelectedGame;
        bool dismissed = game.AutoAdded && _ignoredGamePaths.Add(game.ExecutablePath);
        if (dismissed) SyncIgnoredGamesView();
        var removed = new RemovedGame(game, Games.IndexOf(game), dismissed, _runningGames.ContainsKey(game.ExecutablePath));
        Games.Remove(game);
        SelectedGame  = null;
        UpdateRunningIndicators();
        SyncMonitorGames();
        PersistSettings();
        StatusMessage = _localization.GetString("Str_Status_GameRemoved");
        OfferUndo(removed);
    }

    private bool CanRemoveGame() => SelectedGame is not null;

    // ── Undo of the last removal (status line, a few seconds) ───────────────

    private sealed record RemovedGame(GameEntry Game, int Index, bool Dismissed, bool WasRunning);

    private static readonly TimeSpan UndoTime = TimeSpan.FromSeconds(10);
    private RemovedGame?             _removedGame;
    private CancellationTokenSource? _undoCts;

    /// <summary>The wait before the offer goes away (tests replace it).</summary>
    internal Func<TimeSpan, CancellationToken, Task> UndoDelay { get; set; } = Task.Delay;
    internal Task? UndoOfferEnded { get; private set; }

    public bool   CanUndoRemove  => _removedGame is not null;
    public string UndoRemoveText => _removedGame is { } r
        ? string.Format(CultureInfo.CurrentCulture, _localization.GetString("Str_Status_UndoRemove"), r.Game.DisplayName)
        : string.Empty;

    private void OfferUndo(RemovedGame removed)
    {
        EndUndoOffer();
        _undoCts = new CancellationTokenSource();
        SetRemovedGame(removed);
        UndoOfferEnded = EndUndoOfferLaterAsync(removed, _undoCts.Token);
    }

    private async Task EndUndoOfferLaterAsync(RemovedGame removed, CancellationToken token)
    {
        try { await UndoDelay(UndoTime, token).ConfigureAwait(true); }
        catch (OperationCanceledException) { return; }
        if (ReferenceEquals(_removedGame, removed)) EndUndoOffer();
    }

    private void EndUndoOffer()
    {
        _undoCts?.Cancel();
        _undoCts?.Dispose();
        _undoCts = null;
        if (_removedGame is not null) SetRemovedGame(null);
    }

    private void SetRemovedGame(RemovedGame? removed)
    {
        _removedGame = removed;
        OnPropertyChanged(nameof(CanUndoRemove));
        OnPropertyChanged(nameof(UndoRemoveText));
    }

    [RelayCommand]
    private void UndoRemoveGame()
    {
        if (_removedGame is not { } removed) return;
        EndUndoOffer();
        string path = removed.Game.ExecutablePath;
        if (Games.Any(g => g.ExecutablePath.Equals(path, StringComparison.OrdinalIgnoreCase))) return;   // added again meanwhile

        if (removed.Dismissed && _ignoredGamePaths.Remove(path)) SyncIgnoredGamesView();
        // It ran when it was removed: the next tick must not take it for a new
        // launch. If it closed meanwhile, it now counts as closed after the grace time.
        if (removed.WasRunning) _runningGames[path] = NowMs();
        Games.Insert(Math.Min(removed.Index, Games.Count), removed.Game);
        SelectedGame = removed.Game;
        UpdateRunningIndicators();
        SyncMonitorGames();
        PersistSettings();
        StatusMessage = string.Format(CultureInfo.CurrentCulture,
            _localization.GetString("Str_Status_GameRestored"), removed.Game.DisplayName);
        Logger.Info($"Removed game taken back: {path}");
    }

    // ── Game list filter, automatic most-played sort & manual drag-reorder ───

    public bool HasGameSearchText => !string.IsNullOrEmpty(GameSearchText);

    public bool HasNoGameSearchMatches =>
        !string.IsNullOrWhiteSpace(GameSearchText)
        && Games.Count > 0
        && !Games.Any(MatchesGameFilter);

    private ICollectionView CreateGamesView()
    {
        var view = CollectionViewSource.GetDefaultView(Games);
        view.Filter = MatchesGameFilter;
        return view;
    }

    private bool MatchesGameFilter(object item)
    {
        if (item is not GameEntry game) return false;
        string q = (GameSearchText ?? string.Empty).Trim();
        if (q.Length == 0) return true;
        return game.DisplayName.Contains(q, StringComparison.CurrentCultureIgnoreCase)
            || game.DefaultDisplayName.Contains(q, StringComparison.CurrentCultureIgnoreCase);
    }

    partial void OnGameSearchTextChanged(string value)
    {
        _gamesView?.Refresh();
    }

    [RelayCommand]
    private void ClearGameSearch() => GameSearchText = string.Empty;

    partial void OnAutoSortGamesByMostPlayedChanged(bool value)
    {
        if (_isInitializing) return;
        if (value)
            SortGamesByMostPlayed();
        PersistSettings();
        StatusMessage = _localization.GetString(value
            ? "Str_Status_GameSortAuto"
            : "Str_Status_GameSortManual");
    }

    [RelayCommand]
    private void ToggleAutoSortGames() => AutoSortGamesByMostPlayed = !AutoSortGamesByMostPlayed;

    /// <summary>
    /// Stable descending sort by <see cref="GameEntry.LaunchCount"/> using in-place
    /// moves so selection, icons and UI containers stay intact.
    /// </summary>
    internal void SortGamesByMostPlayed()
    {
        if (Games.Count < 2) return;
        var selected = SelectedGame;
        var ordered  = Games.OrderByDescending(g => g.LaunchCount).ToList();
        bool moved   = false;
        for (int targetIndex = 0; targetIndex < ordered.Count; targetIndex++)
        {
            int currentIndex = Games.IndexOf(ordered[targetIndex]);
            if (currentIndex != targetIndex && currentIndex >= 0)
            {
                Games.Move(currentIndex, targetIndex);
                moved = true;
            }
        }
        if (moved && selected is not null && !ReferenceEquals(SelectedGame, selected))
            SelectedGame = selected;
    }

    /// <summary>
    /// Moves <paramref name="source"/> before or after <paramref name="target"/>
    /// (or to the end when <paramref name="target"/> is null). Manually reordering
    /// turns off automatic most-played sorting so the user's order sticks.
    /// </summary>
    public void ReorderGame(GameEntry source, GameEntry? target, bool insertAfter = false)
    {
        if (source is null) return;
        int from = Games.IndexOf(source);
        if (from < 0) return;

        int slot;
        if (target is null)
        {
            slot = Games.Count;
        }
        else
        {
            int targetIdx = Games.IndexOf(target);
            if (targetIdx < 0) return;
            slot = insertAfter ? targetIdx + 1 : targetIdx;
        }

        int dest = from < slot ? slot - 1 : slot;
        if (dest < 0 || dest >= Games.Count || dest == from) return;

        Games.Move(from, dest);
        SelectedGame = source;

        bool turnedOffAutoSort = AutoSortGamesByMostPlayed;
        if (turnedOffAutoSort)
        {
            using (new InitScope(v => _isInitializing = v))
                AutoSortGamesByMostPlayed = false;
        }

        SyncMonitorGames();
        PersistSettings();
        if (turnedOffAutoSort)
            StatusMessage = _localization.GetString("Str_Status_GameSortManualFromDrag");
    }
}
