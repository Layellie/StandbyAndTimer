using System.IO;
using Microsoft.Win32;
using StandbyAndTimer.Core.Models;
using StandbyAndTimer.Services;

namespace StandbyAndTimer.Tests;

// The Game Mode list: launch counts, automatic most-played sort, manual
// drag-reorder, the quick filter, and "Reset defaults" in Settings.
public sealed class GameOrderingAndResetTests
{
    private const string A = @"C:\Games\Alpha\alpha.exe";
    private const string B = @"C:\Games\Beta\beta.exe";
    private const string C = @"C:\Games\Gamma\gamma.exe";

    private static GameEntry Game(string path, int launches = 0) => new()
    {
        DisplayName    = Path.GetFileNameWithoutExtension(path),
        ExecutablePath = path,
        LaunchCount    = launches,
    };

    private static async Task<Harness> LoadAsync(AppSettings s)
    {
        s.FirstRunCompleted = true;
        var h = new Harness(s);
        await h.Main.InitializeAsync();
        return h;
    }

    private static string[] Order(Harness h) => [.. h.Main.Games.Select(g => g.ExecutablePath)];

    // ── Launch counting ──────────────────────────────────────────────────

    [Fact]
    public async Task A_game_start_counts_once_per_launch_and_is_saved()
    {
        var h = await LoadAsync(new AppSettings { Games = [Game(A)] });

        await h.Main.HandleRunningGamesAsync([A]);
        await h.Main.HandleRunningGamesAsync([A]);   // still running: no second count
        Assert.Equal(1, h.Main.Games[0].LaunchCount);

        await h.Main.HandleRunningGamesAsync([]);
        await h.Main.HandleRunningGamesAsync([A]);   // started again
        Assert.Equal(2, h.Main.Games[0].LaunchCount);
        Assert.Equal(2, h.LastSaved.Games[0].LaunchCount);
    }

    [Fact]
    public async Task Auto_sort_moves_the_most_launched_game_to_the_top()
    {
        var h = await LoadAsync(new AppSettings
        {
            AutoSortGamesByMostPlayed = true,
            Games = [Game(A, 1), Game(B, 3), Game(C, 2)],
        });

        Assert.Equal([B, C, A], Order(h));           // sorted when loaded

        await h.Main.HandleRunningGamesAsync([C]);   // gamma 2 -> 3: ties keep the list order
        await h.Main.HandleRunningGamesAsync([]);
        await h.Main.HandleRunningGamesAsync([C]);   // gamma 4: now first
        Assert.Equal([C, B, A], Order(h));
        Assert.True(h.LastSaved.AutoSortGamesByMostPlayed);
    }

    [Fact]
    public async Task Without_auto_sort_the_order_never_changes_on_launch()
    {
        var h = await LoadAsync(new AppSettings { Games = [Game(A), Game(B), Game(C)] });

        await h.Main.HandleRunningGamesAsync([C]);

        Assert.Equal([A, B, C], Order(h));
        Assert.Equal(1, h.Main.Games[2].LaunchCount);
    }

    [Fact]
    public async Task Turning_auto_sort_on_sorts_now_and_off_keeps_that_order()
    {
        var h = await LoadAsync(new AppSettings { Games = [Game(A, 1), Game(B, 5), Game(C, 3)] });

        h.Main.ToggleAutoSortGamesCommand.Execute(null);
        Assert.Equal([B, C, A], Order(h));
        Assert.Equal([B, C, A], h.LastSaved.Games.Select(g => g.ExecutablePath));

        h.Main.ToggleAutoSortGamesCommand.Execute(null);
        Assert.Equal([B, C, A], Order(h));
        Assert.False(h.LastSaved.AutoSortGamesByMostPlayed);
    }

    // ── Manual reorder ───────────────────────────────────────────────────

    [Theory]
    [InlineData(2, 0, false, new[] { C, A, B })]   // last before first
    [InlineData(0, 2, true,  new[] { B, C, A })]   // first after last
    [InlineData(0, 1, true,  new[] { B, A, C })]   // down by one
    [InlineData(2, 1, true,  new[] { A, B, C })]   // lands where it already is
    public async Task ReorderGame_puts_the_game_before_or_after_the_target(int from, int to, bool after, string[] expected)
    {
        var h = await LoadAsync(new AppSettings { Games = [Game(A), Game(B), Game(C)] });

        h.Main.ReorderGame(h.Main.Games[from], h.Main.Games[to], after);

        Assert.Equal(expected, Order(h));
    }

    [Fact]
    public async Task ReorderGame_without_a_target_moves_to_the_end()
    {
        var h = await LoadAsync(new AppSettings { Games = [Game(A), Game(B), Game(C)] });

        h.Main.ReorderGame(h.Main.Games[0], null);

        Assert.Equal([B, C, A], Order(h));
    }

    [Fact]
    public async Task A_manual_reorder_is_saved_and_switches_auto_sort_off()
    {
        var h = await LoadAsync(new AppSettings
        {
            AutoSortGamesByMostPlayed = true,
            Games = [Game(A, 1), Game(B, 5), Game(C, 3)],
        });
        Assert.Equal([B, C, A], Order(h));

        h.Main.ReorderGame(h.Main.Games[2], h.Main.Games[0], insertAfter: false);   // A to the top

        Assert.Equal([A, B, C], Order(h));
        Assert.False(h.Main.AutoSortGamesByMostPlayed);
        Assert.False(h.LastSaved.AutoSortGamesByMostPlayed);
        Assert.Equal([A, B, C], h.LastSaved.Games.Select(g => g.ExecutablePath));
        Assert.Same(h.Main.Games[0], h.Main.SelectedGame);

        await h.Main.HandleRunningGamesAsync([C]);   // a launch no longer reshuffles
        Assert.Equal([A, B, C], Order(h));
    }

    // ── Quick filter ─────────────────────────────────────────────────────

    [Fact]
    public async Task The_filter_hides_rows_without_touching_the_list()
    {
        var h = await LoadAsync(new AppSettings { Games = [Game(A), Game(B), Game(C)] });

        h.Main.GameSearchText = "ET";   // case-insensitive: beta

        Assert.Equal(3, h.Main.Games.Count);
        Assert.Equal([B], h.Main.GamesView.Cast<GameEntry>().Select(g => g.ExecutablePath));
        Assert.False(h.Main.HasNoGameSearchMatches);

        h.Main.GameSearchText = "zzz";
        Assert.Empty(h.Main.GamesView.Cast<GameEntry>());
        Assert.True(h.Main.HasNoGameSearchMatches);

        h.Main.ClearGameSearchCommand.Execute(null);
        Assert.Equal(3, h.Main.GamesView.Cast<GameEntry>().Count());
        Assert.False(h.Main.HasGameSearchText);
        Assert.False(h.Main.HasNoGameSearchMatches);
    }

    // ── Reset defaults ───────────────────────────────────────────────────

    [Fact]
    public async Task Reset_defaults_needs_two_presses()
    {
        var h = await LoadAsync(new AppSettings { StandbyLimitMb = 4096, Games = [Game(A)] });

        h.Settings.ResetDefaultsCommand.Execute(null);
        Assert.True(h.Settings.IsResetDefaultsArmed);
        Assert.Equal(4096, h.Main.StandbyLimitMb);   // nothing changed yet

        h.Settings.IsOpen = true;
        h.Settings.IsOpen = false;                   // leaving the tab disarms it
        Assert.False(h.Settings.IsResetDefaultsArmed);

        h.Settings.ResetDefaultsCommand.Execute(null);
        h.Settings.ResetDefaultsCommand.Execute(null);
        Assert.False(h.Settings.IsResetDefaultsArmed);
        Assert.Equal(0, h.Main.StandbyLimitMb);
    }

    [Fact]
    public async Task Reset_defaults_keeps_the_library_language_and_this_pcs_state()
    {
        var stamp = new DateTime(2026, 11, 2, 17, 0, 0, DateTimeKind.Utc);
        var h = await LoadAsync(new AppSettings
        {
            StandbyLimitMb = 4096, FreeLimitMb = 1024, AutoPurgeEnabled = true, GameModeEnabled = true,
            TimerLock = TimerLockMode.Locked, TimerTargetUnits = 10_000, NotifyOnPurge = false,
            PurgeHotkey = "Ctrl+Shift+F9", Theme = Theme.Nord, Language = Language.Turkish,
            AutoSortGamesByMostPlayed = true, AutoCleanEnabled = true, AutoCleanLastRunUtc = stamp,
            GlobalTimerPromptAnswered = true, GlobalTimerSetByApp = true,
            IgnoredGamePaths = [@"C:\Overlay\overlay.exe"],
            Games = [Game(A, 4), Game(B, 9)],
        });
        Assert.Equal([B, A], Order(h));   // auto sort was on: beta (9 launches) first
        h.Main.Games.Single(g => g.ExecutablePath == A).Priority = GamePriority.AboveNormal;

        h.Settings.ResetDefaultsCommand.Execute(null);
        h.Settings.ResetDefaultsCommand.Execute(null);

        var saved = h.LastSaved;
        // Back to the defaults.
        Assert.Equal(0, saved.StandbyLimitMb);
        Assert.Equal(0, saved.FreeLimitMb);
        Assert.False(saved.AutoPurgeEnabled);
        Assert.False(saved.GameModeEnabled);
        Assert.Equal(TimerLockMode.Unlocked, saved.TimerLock);
        Assert.Equal(5000, saved.TimerTargetUnits);
        Assert.True(saved.NotifyOnPurge);
        Assert.Equal("Ctrl+Alt+P", saved.PurgeHotkey);
        Assert.Equal(Theme.Dark, saved.Theme);
        Assert.False(saved.AutoSortGamesByMostPlayed);
        Assert.False(saved.AutoCleanEnabled);
        Assert.Equal(Theme.Dark, h.Settings.SelectedTheme);
        Assert.Equal("Ctrl+Alt+P", h.Settings.PurgeHotkeyText);

        // Kept: the library with its rules and counts, the language, this PC's state.
        Assert.Equal([B, A], saved.Games.Select(g => g.ExecutablePath));   // the order stays as it was
        Assert.Equal(GamePriority.AboveNormal, saved.Games.Single(g => g.ExecutablePath == A).Priority);
        Assert.Equal([9, 4], saved.Games.Select(g => g.LaunchCount));
        Assert.Equal([@"C:\Overlay\overlay.exe"], saved.IgnoredGamePaths);
        Assert.Equal(Language.Turkish, saved.Language);
        Assert.True(saved.FirstRunCompleted);
        Assert.Equal(stamp, saved.AutoCleanLastRunUtc);
        Assert.True(saved.GlobalTimerPromptAnswered);
        Assert.True(saved.GlobalTimerSetByApp);
    }
}

// Real registry round trips of the new values, under a throwaway HKCU key.
public sealed class GameOrderingStorageTests : IDisposable
{
    private const string ParentPath = @"SOFTWARE\StandbyAndTimer.Tests";
    private readonly string _keyPath = $@"{ParentPath}\{Guid.NewGuid():N}";
    private readonly string _dir     = Directory.CreateTempSubdirectory("sat-order-").FullName;
    private readonly SettingsService _service;

    public GameOrderingStorageTests() => _service = new SettingsService(_keyPath);

    public void Dispose()
    {
        Registry.CurrentUser.DeleteSubKeyTree(_keyPath, throwOnMissingSubKey: false);
        using (var parent = Registry.CurrentUser.OpenSubKey(ParentPath))
            if (parent is { SubKeyCount: 0, ValueCount: 0 })
                Registry.CurrentUser.DeleteSubKey(ParentPath, throwOnMissingSubKey: false);
        Directory.Delete(_dir, recursive: true);
    }

    private string Exe(string name)
    {
        string p = Path.Combine(_dir, name + ".exe");
        File.WriteAllBytes(p, []);
        return p;
    }

    [Fact]
    public void Launch_counts_order_and_auto_sort_round_trip()
    {
        string a = Exe("alpha"), b = Exe("beta");
        _service.Save(new AppSettings
        {
            AutoSortGamesByMostPlayed = true,
            Games = [new GameEntry { DisplayName = "beta", ExecutablePath = b, LaunchCount = 7 },
                     new GameEntry { DisplayName = "alpha", ExecutablePath = a }],
        });

        var s = _service.Load();

        Assert.True(s.AutoSortGamesByMostPlayed);
        Assert.Equal([b, a], s.Games.Select(g => g.ExecutablePath));   // the saved order is the list order
        Assert.Equal([7, 0], s.Games.Select(g => g.LaunchCount));
    }

    [Fact]
    public void Defaults_write_nothing_new_so_older_versions_see_the_same_key()
    {
        string a = Exe("alpha");
        _service.Save(new AppSettings { Games = [new GameEntry { DisplayName = "alpha", ExecutablePath = a }] });

        using var key = Registry.CurrentUser.OpenSubKey(_keyPath)!;
        Assert.Null(key.GetValue("AutoSortGamesByMostPlayed"));
        Assert.Null(key.GetValue("GameLaunchCounts"));
    }

    [Fact]
    public void A_corrupt_launch_count_value_is_ignored()
    {
        string a = Exe("alpha");
        using (var key = Registry.CurrentUser.CreateSubKey(_keyPath))
        {
            key.SetValue("GamePaths", a);
            key.SetValue("GameLaunchCounts", "{not json");
        }

        Assert.Equal(0, _service.Load().Games.Single().LaunchCount);
    }
}
