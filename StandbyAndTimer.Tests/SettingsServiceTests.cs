using System.IO;
using Microsoft.Win32;
using StandbyAndTimer.Core.Models;
using StandbyAndTimer.Services;

namespace StandbyAndTimer.Tests;

/// <summary>
/// Real registry round trips, under a throwaway HKCU key (never the app's
/// own HKCU\SOFTWARE\StandbyAndTimer). Game paths must exist on disk, since
/// Load drops games whose exe is gone, so the tests create temp files.
/// </summary>
public sealed class SettingsServiceTests : IDisposable
{
    // A root key of its own: under a shared parent, one class deleted the parent while another used it.
    private readonly string _keyPath = $@"SOFTWARE\StandbyAndTimer.Tests.{Guid.NewGuid():N}";
    private readonly string _dir     = Directory.CreateTempSubdirectory("sat-tests-").FullName;
    private readonly SettingsService _service;

    public SettingsServiceTests() => _service = new SettingsService(_keyPath);

    public void Dispose()
    {
        Registry.CurrentUser.DeleteSubKeyTree(_keyPath, throwOnMissingSubKey: false);
        Directory.Delete(_dir, recursive: true);
    }

    private string Exe(string name)
    {
        string p = Path.Combine(_dir, name + ".exe");
        File.WriteAllBytes(p, []);
        return p;
    }

    private RegistryKey Key() => Registry.CurrentUser.CreateSubKey(_keyPath);

    [Fact]
    public void Missing_key_loads_defaults()
    {
        var s = _service.Load();

        Assert.False(s.AutoPurgeEnabled);
        Assert.True(s.UpdateCheckEnabled);
        Assert.True(s.NotifyOnAutoClean);   // new in 3.0.7: on, as the balloon always was
        Assert.Equal(TimerLockMode.Unlocked, s.TimerLock);
        Assert.Empty(s.Games);
    }

    // Windows allows ';' in names, and ';' separates the stored paths.
    [Theory]
    [InlineData("Steins;Gate", "Game")]
    [InlineData("a; b;;c", "x;y")]
    public void A_game_path_with_a_semicolon_survives(string folder, string name)
    {
        string dir = Directory.CreateDirectory(Path.Combine(_dir, folder)).FullName;
        string odd = Path.Combine(dir, name + ".exe"), before = Exe("before"), after = Exe("after");
        File.WriteAllBytes(odd, []);
        GameEntry Game(string path) => new() { DisplayName = Path.GetFileNameWithoutExtension(path), ExecutablePath = path, PurgeOnStart = path == odd };

        _service.Save(new AppSettings { Games = [Game(before), Game(odd), Game(after)], IgnoredGamePaths = [odd, after] });
        var s = _service.Load();

        Assert.Equal([before, odd, after], s.Games.Select(g => g.ExecutablePath));
        Assert.Equal([false, true, false], s.Games.Select(g => g.PurgeOnStart));
        Assert.Equal([odd, after], s.IgnoredGamePaths);
    }

    [Fact]
    public void Extra_separators_in_a_stored_list_are_ignored()
    {
        string a = Exe("a"), b = Exe("b");
        using (var key = Key()) key.SetValue("GamePaths", $";{a};; {b} ;");

        Assert.Equal([a, b], _service.Load().Games.Select(g => g.ExecutablePath));
    }

    [Fact]
    public void Everything_saved_loads_back()
    {
        string cs2 = Exe("cs2"), val = Exe("VALORANT");
        var saved = new AppSettings
        {
            StandbyLimitMb = 4096, FreeLimitMb = 1024,
            AutoPurgeUsePercent = true, StandbyLimitPercent = 20, FreeLimitPercent = 10,
            AutoPurgeEnabled = true,
            GameModeEnabled = true, TimerLock = TimerLockMode.InGame,
            AutoPurgeOnlyInGames = true, LightPurge = true, IdleThresholdMinutes = 7,
            Language = Language.Turkish, Theme = Theme.Light,
            PurgeHotkey = "Ctrl+Shift+F9", NotifyOnPurge = false,
            TimerIdleOffEnabled = true, TimerIdleOffMinutes = 25,
            AutoPurgeCooldownEnabled = true, AutoPurgeCooldownSeconds = 120, CloseToTrayDirectly = true,
            TimerOffOnBattery = true, NotifyOnAutoClean = false, WindowSize = WindowSize.Large,
            TimerTargetUnits = 10_000, IncludeBetaUpdates = true,
            AutoCleanEnabled = true, AutoCleanIntervalDays = 30,
            AutoCleanLastRunUtc = new DateTime(2026, 11, 2, 17, 0, 0, DateTimeKind.Utc),
            Games =
            [
                new GameEntry { DisplayName = "Counter-Strike 2", ExecutablePath = cs2, Priority = GamePriority.AboveNormal, PurgeOnExit = true },
                new GameEntry { DisplayName = "VALORANT", ExecutablePath = val, AutoAdded = true,
                                BoostPriority = false, AllowAutoPurge = false, PurgeOnStart = true, TimerInGame = false },
            ],
        };

        _service.Save(saved);
        var s = _service.Load();

        Assert.Equal(4096, s.StandbyLimitMb);
        Assert.Equal(1024, s.FreeLimitMb);
        Assert.True(s.AutoPurgeUsePercent);
        Assert.Equal(20, s.StandbyLimitPercent);
        Assert.Equal(10, s.FreeLimitPercent);
        Assert.True(s.AutoPurgeEnabled);
        Assert.Equal(TimerLockMode.InGame, s.TimerLock);
        Assert.Equal(10_000, s.TimerTargetUnits);
        Assert.True(s.IncludeBetaUpdates);
        Assert.True(s.AutoPurgeOnlyInGames);
        Assert.True(s.LightPurge);
        Assert.Equal(7, s.IdleThresholdMinutes);
        Assert.Equal(Language.Turkish, s.Language);
        Assert.Equal(Theme.Light, s.Theme);
        Assert.Equal("Ctrl+Shift+F9", s.PurgeHotkey);
        Assert.False(s.NotifyOnPurge);
        Assert.True(s.TimerIdleOffEnabled);
        Assert.Equal(25, s.TimerIdleOffMinutes);
        Assert.True(s.AutoPurgeCooldownEnabled);
        Assert.Equal(120, s.AutoPurgeCooldownSeconds);
        Assert.True(s.CloseToTrayDirectly);
        Assert.Equal(WindowSize.Large, s.WindowSize);
        Assert.True(s.TimerOffOnBattery);
        Assert.False(s.NotifyOnAutoClean);
        Assert.True(s.AutoCleanEnabled);
        Assert.Equal(30, s.AutoCleanIntervalDays);
        Assert.Equal(new DateTime(2026, 11, 2, 17, 0, 0, DateTimeKind.Utc), s.AutoCleanLastRunUtc);

        Assert.Equal([cs2, val], s.Games.Select(g => g.ExecutablePath));
        Assert.Equal("Counter-Strike 2", s.Games[0].DisplayName);
        Assert.Equal("VALORANT", s.Games[1].DisplayName);
        Assert.True(s.Games[0].BoostPriority);
        Assert.True(s.Games[0].AllowAutoPurge);
        Assert.False(s.Games[0].AutoAdded);
        Assert.True(s.Games[1].AutoAdded);
        Assert.False(s.Games[1].BoostPriority);
        Assert.True(s.Games[1].PurgeOnStart);
        Assert.False(s.Games[0].PurgeOnStart);
        Assert.False(s.Games[1].AllowAutoPurge);
        Assert.True(s.Games[0].TimerInGame);    // the default: the in-game lock turns the timer on for it
        Assert.False(s.Games[1].TimerInGame);
        Assert.Equal(GamePriority.AboveNormal, s.Games[0].Priority);
        Assert.Equal(GamePriority.Unchanged, s.Games[1].Priority);   // the old unticked "Give high priority"
        Assert.True(s.Games[0].PurgeOnExit);
        Assert.False(s.Games[1].PurgeOnExit);
    }

    [Fact]
    public void Locked_is_also_written_as_the_2_2_flag()
    {
        _service.Save(new AppSettings { TimerLock = TimerLockMode.Locked, TimerLocked = true });

        using var key = Key();
        Assert.Equal("1", key.GetValue("TimerLocked"));
        Assert.Equal("Locked", key.GetValue("TimerLockMode"));
    }

    [Fact]
    public void Key_written_by_2_2_loads_with_the_old_lock_and_default_game_switches()
    {
        string cs2 = Exe("cs2");
        using (var key = Key())
        {
            key.SetValue("TimerLocked", "1");
            key.SetValue("GamePaths", cs2);
        }

        var s = _service.Load();

        Assert.True(s.TimerLocked);
        Assert.Equal(TimerLockMode.Unlocked, s.TimerLock);   // the view model maps this to Locked
        Assert.True(s.Games.Single().BoostPriority);
        Assert.True(s.Games.Single().AllowAutoPurge);
    }

    [Fact]
    public void Games_whose_exe_is_gone_are_dropped()
    {
        string cs2 = Exe("cs2");
        using (var key = Key())
            key.SetValue("GamePaths", $@"{cs2};{_dir}\deleted.exe");

        Assert.Equal([cs2], _service.Load().Games.Select(g => g.ExecutablePath));
    }

    // A game on a drive that is not there right now (USB disk unplugged, a
    // drive that mounts after logon while the app auto-starts) is not an
    // uninstalled game: dropping it erased it and its rules at the next save.
    [Fact]
    public void Games_on_a_drive_that_is_not_there_are_kept_with_their_rules()
    {
        char letter = "ZYXWVUTSRQPONMLKJIHGFED".First(c => !Directory.Exists($@"{c}:\"));
        string away = $@"{letter}:\Games\Away\away.exe";
        string cs2  = Exe("cs2");
        using (var key = Key())
        {
            key.SetValue("GamePaths", $"{cs2};{away}");
            key.SetValue("PurgeOnStartGamePaths", away);
        }

        var loaded = _service.Load();
        Assert.Equal([cs2, away], loaded.Games.Select(g => g.ExecutablePath));
        Assert.True(loaded.Games[1].PurgeOnStart);
        Assert.False(loaded.Games[0].IsMissing);
        Assert.True(loaded.Games[1].IsMissing);    // the list shows it dimmed

        _service.Save(loaded);
        using (var key = Key())
        {
            Assert.Equal($"{cs2};{away}", key.GetValue("GamePaths"));
            Assert.Equal(away, key.GetValue("PurgeOnStartGamePaths"));
        }
    }

    [Theory]
    [InlineData(@"C:\Games\x.exe", true, true)]     // the file is there
    [InlineData(@"C:\Games\x.exe", false, false)]   // gone from a drive that is there: uninstalled
    [InlineData(@"Q:\Games\x.exe", false, true)]    // the drive itself is away
    [InlineData(@"relative\x.exe", false, false)]   // no drive to wait for
    public void A_saved_game_is_kept_when_its_file_or_only_its_drive_is_missing(string path, bool fileExists, bool kept)
    {
        bool driveExists(string root) => root.StartsWith('C');

        Assert.Equal(kept, SettingsService.KeepSavedGame(path, _ => fileExists, driveExists));
    }

    [Theory]
    [InlineData("7")]          // a number outside the enum
    [InlineData("-1")]
    [InlineData("Sometimes")]
    public void Unknown_lock_mode_falls_back_to_unlocked(string raw)
    {
        using (var key = Key())
            key.SetValue("TimerLockMode", raw);

        Assert.Equal(TimerLockMode.Unlocked, _service.Load().TimerLock);
    }

    [Theory]
    [InlineData(Theme.Black)]
    [InlineData(Theme.White)]
    [InlineData(Theme.System)]
    public void Every_theme_loads_back(Theme theme)
    {
        _service.Save(new AppSettings { Theme = theme });

        Assert.Equal(theme, _service.Load().Theme);
    }

    [Theory]                   // values written before Black/White existed
    [InlineData("Dark", Theme.Dark)]
    [InlineData("Light", Theme.Light)]
    [InlineData("System", Theme.System)]
    public void Themes_saved_by_older_versions_still_load(string raw, Theme expected)
    {
        using (var key = Key())
            key.SetValue("Theme", raw);

        Assert.Equal(expected, _service.Load().Theme);
    }

    [Fact]
    public void Imported_true_false_and_string_numbers_are_read()
    {
        using (var key = Key())
        {
            key.SetValue("AutoPurgeEnabled", "True");
            key.SetValue("StandbyLimitMb", "2048");
        }

        var s = _service.Load();

        Assert.True(s.AutoPurgeEnabled);
        Assert.Equal(2048, s.StandbyLimitMb);
    }

    [Fact]
    public void A_failed_load_never_overwrites_the_stored_settings()
    {
        _service.Save(new AppSettings { StandbyLimitMb = 4096, Theme = Theme.Black, TimerLock = TimerLockMode.Locked });
        var broken = new SettingsService(_keyPath) { BeforeRead = () => throw new InvalidOperationException("read bug") };

        var fallback = broken.Load();          // what a buggy update would see
        broken.Save(fallback);                 // and write back at exit

        var s = _service.Load();
        Assert.Equal(4096, s.StandbyLimitMb);
        Assert.Equal(Theme.Black, s.Theme);
        Assert.Equal(TimerLockMode.Locked, s.TimerLock);
    }

    [Fact]
    public void The_window_size_is_stored_only_when_it_is_not_the_default()
    {
        _service.Save(new AppSettings { WindowSize = WindowSize.Large });
        using (var key = Key()) Assert.Equal("Large", key.GetValue("WindowSize"));

        _service.Save(new AppSettings());
        using (var key = Key()) Assert.Null(key.GetValue("WindowSize"));
    }

    [Fact]
    public void An_unknown_window_size_loads_as_compact()
    {
        using (var key = Key()) key.SetValue("WindowSize", "Huge");

        Assert.Equal(WindowSize.Compact, _service.Load().WindowSize);
    }

    [Fact]
    public void Settings_stored_by_2_4_0_survive_an_update_unchanged()
    {
        string cs2 = Exe("cs2");
        // Value for value what 2.4.0 writes (a real user's key, game paths swapped).
        using (var key = Key())
        {
            key.SetValue("StandbyLimitMb", 60, RegistryValueKind.DWord);
            key.SetValue("FreeLimitMb", 60, RegistryValueKind.DWord);
            foreach (var (n, v) in new[] {
                ("GameModeEnabled", "1"), ("AutoStartEnabled", "1"), ("TimerResolutionActive", "1"),
                ("UpdateCheckEnabled", "1"), ("Language", "English"), ("Theme", "Light"),
                ("AutoPurgeEnabled", "0"), ("FirstRunCompleted", "1"), ("NotifyOnPurge", "1"),
                ("NotifyOnTimerToggle", "1"), ("NotifyOnGameDetected", "0"), ("AutoPurgeIdleOnly", "0"),
                ("PurgeHotkey", "Ctrl+Alt+P"), ("TimerHotkey", "Ctrl+Shift+T"), ("AutoPurgeHotkey", "Ctrl+Alt+O"),
                ("IgnoredGamePaths", @"C:\Games\witcher3.exe"), ("TimerLocked", "1"), ("TimerLockMode", "Locked"),
                ("AutoPurgeOnlyInGames", "0"), ("LightPurge", "1"), ("TimerIdleOffEnabled", "1"),
                ("GamePaths", cs2), ("NoBoostGamePaths", cs2) })
                key.SetValue(n, v);
            key.SetValue("IdleThresholdMinutes", 5, RegistryValueKind.DWord);
            key.SetValue("TimerIdleOffMinutes", 25, RegistryValueKind.DWord);
        }

        var first = _service.Load();
        _service.Save(first);                  // the updated app saves at exit
        var second = _service.Load();

        Assert.Equal(60, first.StandbyLimitMb);
        Assert.Equal(Theme.Light, first.Theme);
        Assert.Equal("Ctrl+Shift+T", first.TimerHotkey);
        Assert.False(first.NotifyOnGameDetected);
        Assert.True(first.LightPurge);
        Assert.False(first.DeepPurge);   // not in a 2.4.0 key: off
        Assert.Equal(WindowSize.Compact, first.WindowSize);   // nor this one: the size it always had
        Assert.Equal(TimerLockMode.Locked, first.TimerLock);
        Assert.Equal(25, first.TimerIdleOffMinutes);
        Assert.False(Assert.Single(first.Games).BoostPriority);
        Assert.Equal([@"C:\Games\witcher3.exe"], first.IgnoredGamePaths);
        // Nothing changes on the way through a save.
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(first), System.Text.Json.JsonSerializer.Serialize(second));
    }
    [Fact]
    public void Cleanup_selection_round_trips_and_missing_stays_missing()
    {
        var s = _service.Load();
        Assert.Null(s.CleanupSelection);            // 2.5.2 key or fresh install: defaults apply
        _service.Save(s);
        using (var key = Key())
            Assert.Null(key.GetValue("CleanupSelection"));

        s.CleanupSelection = "";                    // the user unticked everything
        _service.Save(s);
        Assert.Equal("", _service.Load().CleanupSelection);

        s.CleanupSelection = "user-temp,nvidia-shader";
        _service.Save(s);
        Assert.Equal("user-temp,nvidia-shader", _service.Load().CleanupSelection);
    }

    [Fact]
    public void Settings_stored_by_2_5_2_survive_an_update_unchanged()
    {
        string cs2 = Exe("cs2"), val = Exe("VALORANT");
        // Value for value what 2.5.2 writes: every name SettingsService.Save
        // wrote in 2.5.2, with the same value kinds. No CleanupSelection.
        using (var key = Key())
        {
            foreach (var (n, v) in new[] { ("StandbyLimitMb", 2048), ("FreeLimitMb", 512),
                                           ("IdleThresholdMinutes", 5), ("TimerIdleOffMinutes", 15) })
                key.SetValue(n, v, RegistryValueKind.DWord);
            foreach (var (n, v) in new[] {
                ("AutoPurgeEnabled", "1"), ("GameModeEnabled", "1"), ("AutoStartEnabled", "1"),
                ("TimerResolutionActive", "0"), ("TimerLocked", "0"), ("TimerLockMode", "InGame"),
                ("AutoPurgeOnlyInGames", "0"), ("UpdateCheckEnabled", "1"), ("FirstRunCompleted", "1"),
                ("NotifyOnPurge", "1"), ("NotifyOnTimerToggle", "0"), ("NotifyOnGameDetected", "1"),
                ("AutoPurgeIdleOnly", "0"), ("LightPurge", "0"), ("DeepPurge", "1"),
                ("TimerIdleOffEnabled", "1"), ("GlobalTimerPromptAnswered", "1"), ("GlobalTimerSetByApp", "1"),
                ("GlobalTimerBootValue", "1"), ("GlobalTimerChangedUtc", "2026-09-30T18:12:45.1234567Z"),
                ("PurgeHotkey", "Ctrl+Alt+P"), ("TimerHotkey", "Ctrl+Alt+T"), ("AutoPurgeHotkey", "Ctrl+Alt+O"),
                ("Language", "Turkish"), ("Theme", "Black"),
                ("GamePaths", cs2 + ";" + val), ("AutoGamePaths", val), ("IgnoredGamePaths", @"C:\Games\witcher3.exe"),
                ("NoBoostGamePaths", cs2), ("NoAutoPurgeGamePaths", val), ("PurgeOnStartGamePaths", cs2) })
                key.SetValue(n, v);
        }
        var before = Values();

        var first = _service.Load();
        _service.Save(first);                  // the updated app saves at exit

        Assert.Null(first.CleanupSelection);   // not in a 2.5.2 key: the default ticks apply
        Assert.Equal(before, Values());        // every value, name and kind unchanged, nothing added
    }

    private List<(string Name, RegistryValueKind Kind, string Value)> Values()
    {
        using var key = Key();
        return key.GetValueNames().Order(StringComparer.Ordinal)
                  .Select(n => (n, key.GetValueKind(n), Convert.ToString(key.GetValue(n), System.Globalization.CultureInfo.InvariantCulture)!))
                  .ToList();
    }
}
