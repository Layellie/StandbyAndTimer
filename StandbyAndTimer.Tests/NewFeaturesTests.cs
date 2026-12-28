using System.IO;
using System.Reflection;
using StandbyAndTimer.Core.Interfaces;
using StandbyAndTimer.Core.Models;
using StandbyAndTimer.Services;
using StandbyAndTimer.Services.Maintenance;
using StandbyAndTimer.Services.Tray;
using StandbyAndTimer.ViewModels;
using WinForms = System.Windows.Forms;

namespace StandbyAndTimer.Tests;

public sealed class NewFeaturesTests : IDisposable
{
    private readonly string _tempDir = Directory.CreateTempSubdirectory("sat-newfeatures-").FullName;
    public void Dispose() => Directory.Delete(_tempDir, recursive: true);

    // ── #4: Smart Cooldown & Recommended Thresholds ──────────────────────

    [Fact]
    public void Cooldown_is_complete_when_disabled_or_elapsed()
    {
        var t0 = new DateTime(2026, 10, 22, 12, 0, 0, DateTimeKind.Utc);

        Assert.True(MemoryMonitorService.IsCooldownComplete(null, t0, 60));
        Assert.True(MemoryMonitorService.IsCooldownComplete(t0, t0.AddSeconds(5), 0));
        Assert.False(MemoryMonitorService.IsCooldownComplete(t0, t0.AddSeconds(30), 60));
        Assert.True(MemoryMonitorService.IsCooldownComplete(t0, t0.AddSeconds(60), 60));
        Assert.True(MemoryMonitorService.IsCooldownComplete(t0, t0.AddSeconds(90), 60));
    }

    [Theory]
    [InlineData(0, 60)]
    [InlineData(-10, 60)]
    [InlineData(2, 5)]
    [InlineData(45, 45)]
    [InlineData(999, 600)]
    public void SystemViewModel_clamps_cooldown_seconds(int input, int expected)
    {
        Assert.Equal(expected, SystemViewModel.ClampCooldown(input));
    }

    [Theory]
    [InlineData(4096,  512,  512)]
    [InlineData(8192,  1024, 1024)]
    [InlineData(16384, 2048, 1024)]
    [InlineData(32768, 4096, 2048)]
    [InlineData(65536, 8192, 2048)]
    public void Recommended_thresholds_match_ram_tiers(long totalRamMb, int expectedStandby, int expectedFree)
    {
        var (standby, free) = MainViewModel.GetRecommendedThresholds(totalRamMb);

        Assert.Equal(expectedStandby, standby);
        Assert.Equal(expectedFree, free);
    }

    [Fact]
    public void ApplyRecommendedThresholds_updates_limits_and_persists()
    {
        var h = new Harness();
        typeof(MainViewModel).GetField("_totalRamMb", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(h.Main, 8192L);

        h.Main.ApplyRecommendedThresholdsCommand.Execute(null);

        Assert.Equal(1024, h.Main.StandbyLimitMb);
        Assert.Equal(1024, h.Main.FreeLimitMb);
        Assert.Equal(1024, h.Store.Saved[^1].StandbyLimitMb);
        Assert.Equal(1024, h.Store.Saved[^1].FreeLimitMb);
    }

    // ── #3: Intel Shader Cache & Downloads Quick Filters ─────────────────

    [Fact]
    public void Intel_shader_cache_target_is_configured_and_blocked_while_game_runs()
    {
        var target = CleanupTargets.IntelShader();

        Assert.Equal(CleanupTargetIds.IntelShader, target.Id);
        Assert.True(target.BlockedWhileGameRuns);
        Assert.NotEmpty(target.Roots);
    }

    private sealed class FakeDownloadsForFilters(IReadOnlyList<DownloadEntry> entries) : IDownloadsService
    {
        public string? FolderPath => @"C:\Users\x\Downloads";
        public Task<CleanupScan> ScanAsync(CancellationToken ct) =>
            Task.FromResult(new CleanupScan(true, entries.Sum(e => e.Bytes), entries.Count));
        public Task<IReadOnlyList<DownloadEntry>> ListAsync(CancellationToken ct) =>
            Task.FromResult(entries);
        public Task<IReadOnlyList<DownloadEntry>> MoveToRecycleBinAsync(IReadOnlyList<DownloadEntry> e) =>
            Task.FromResult<IReadOnlyList<DownloadEntry>>([]);
    }

    [Fact]
    public async Task Downloads_quick_filters_select_installers_and_old_items()
    {
        var now = new DateTime(2026, 10, 22, 12, 0, 0);
        var entries = new[]
        {
            new DownloadEntry(@"C:\Dl\setup.exe",   "setup.exe",   false, 100 << 20, now.AddDays(-5)),
            new DownloadEntry(@"C:\Dl\archive.zip", "archive.zip", false, 200 << 20, now.AddDays(-40)),
            new DownloadEntry(@"C:\Dl\notes.txt",   "notes.txt",   false, 1 << 20,   now.AddDays(-60)),
            new DownloadEntry(@"C:\Dl\folder.zip",  "folder.zip",  true,  50 << 20,  now.AddDays(-10)),
        };
        using var vm = new DownloadsViewModel(new FakeDownloadsForFilters(entries), new FakeLocalization(), (_, _, _) => { })
        {
            Now = () => now
        };
        await vm.LoadAsync();
        DownloadRow Row(string name) => vm.Items.Single(i => i.Name == name);

        vm.SelectInstallersCommand.Execute(null);
        Assert.True(Row("setup.exe").IsChecked);
        Assert.True(Row("archive.zip").IsChecked);
        Assert.False(Row("notes.txt").IsChecked);
        Assert.False(Row("folder.zip").IsChecked);   // directory named folder.zip

        vm.SelectOldCommand.Execute(null);
        Assert.False(Row("setup.exe").IsChecked);    // 5 days old
        Assert.True(Row("archive.zip").IsChecked);   // 40 days old
        Assert.True(Row("notes.txt").IsChecked);     // 60 days old
        Assert.False(Row("folder.zip").IsChecked);   // 10 days old
    }

    // ── #2: Tray Auto Purge Toggle & Live RAM Tooltip ────────────────────

    private sealed class TrayFormatLoc : ILocalizationService
    {
        public Language CurrentLanguage => Language.English;
        public void SetLanguage(Language lang) { }
        public string GetString(string key) => key switch
        {
            "Str_Tray_TooltipFormat"    => "StandbyAndTimer\nTimer: {0}  •  Purges: {1}",
            "Str_Tray_TooltipRamFormat" => "Free: {0}  •  Standby: {1}",
            "Str_Tray_TimerStateOn"     => "ON",
            "Str_Tray_TimerStateOff"    => "OFF",
            "Str_Tray_AutoPurge"        => "Auto purge: {0}",
            "Str_Tray_On"               => "On",
            "Str_Tray_Off"              => "Off",
            _                           => key,
        };
        public event EventHandler? LanguageChanged { add { } remove { } }
    }

    [Fact]
    public void Tray_menu_includes_auto_purge_and_tooltip_includes_ram_summary()
    {
        var tray = new TrayIconService(new TrayFormatLoc());
        var menu = (WinForms.ContextMenuStrip)typeof(TrayIconService)
            .GetMethod("BuildMenu", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(tray, null)!;
        bool toggled = false;
        tray.AutoPurgeToggleRequested += (_, _) => toggled = true;

        var state = new TrayState(true, 4, DeepPurge: false, GameMode: true, TimerLock: TimerLockMode.Locked,
                                  AutoPurge: true, FreeRamMb: 4096, StandbyRamMb: 2048);
        tray.Refresh(state);

        var autoItem = menu.Items.OfType<WinForms.ToolStripMenuItem>().Single(i => (i.Text ?? "").StartsWith("Auto purge:"));
        Assert.Equal("Auto purge: On", autoItem.Text);
        autoItem.PerformClick();
        Assert.True(toggled);

        string tooltip = tray.FormatTooltip(state);
        Assert.Contains("Free: 4.0 GB", tooltip.Replace(',', '.'));
        Assert.Contains("Standby: 2.0 GB", tooltip.Replace(',', '.'));
        Assert.True(tooltip.Length <= 127);

        menu.Dispose();
    }

    // ── #1: Steam & Epic Installed Games Scanner & Game Mode Actions ─────

    [Fact]
    public void Steam_scanner_finds_game_exe_and_skips_redistributables_and_crash_handlers()
    {
        string steamApps = Path.Combine(_tempDir, "steamapps");
        string common = Path.Combine(steamApps, "common");
        Directory.CreateDirectory(common);

        // 1. Valid game with a crash handler and the real game binary
        File.WriteAllText(Path.Combine(steamApps, "appmanifest_730.acf"), """
            "AppState"
            {
                "appid"      "730"
                "name"       "Counter-Strike 2"
                "installdir" "Counter-Strike Global Offensive"
            }
            """);
        string csDir = Path.Combine(common, "Counter-Strike Global Offensive", "game", "bin", "win64");
        Directory.CreateDirectory(csDir);
        File.WriteAllBytes(Path.Combine(csDir, "UnityCrashHandler64.exe"), new byte[4096]);
        string csExe = Path.Combine(csDir, "cs2.exe");
        File.WriteAllBytes(csExe, new byte[2048]);

        // 2. Steamworks Common Redistributables (should be ignored)
        File.WriteAllText(Path.Combine(steamApps, "appmanifest_228980.acf"), """
            "AppState"
            {
                "appid"      "228980"
                "name"       "Steamworks Common Redistributables"
                "installdir" "Steamworks Shared"
            }
            """);
        string redistDir = Path.Combine(common, "Steamworks Shared");
        Directory.CreateDirectory(redistDir);
        File.WriteAllBytes(Path.Combine(redistDir, "vc_redist.x64.exe"), new byte[8192]);

        var found = InstalledGamesScanner.ScanDirectories([steamApps], []);

        var game = Assert.Single(found);
        Assert.Equal("Counter-Strike 2", game.Name);
        Assert.Equal(csExe, game.ExecutablePath);
        Assert.Equal("Steam", game.Source);
    }

    [Fact]
    public void A_corrupt_steam_manifest_is_skipped_and_the_scan_goes_on()
    {
        string steamApps = Path.Combine(_tempDir, "steamapps");
        string gameDir = Path.Combine(steamApps, "common", "Good Game");
        Directory.CreateDirectory(gameDir);
        string exe = Path.Combine(gameDir, "GoodGame.exe");
        File.WriteAllBytes(exe, new byte[1024]);
        File.WriteAllText(Path.Combine(steamApps, "appmanifest_1.acf"),
            "\"AppState\"\n{\n\"name\"\t\"Broken\"\n\"installdir\"\t\"Bro\0ken\"\n}\n");   // half-written file
        File.WriteAllText(Path.Combine(steamApps, "appmanifest_2.acf"),
            "\"AppState\"\n{\n\"name\"\t\"Good Game\"\n\"installdir\"\t\"Good Game\"\n}\n");

        var found = InstalledGamesScanner.ScanDirectories([steamApps], []);

        Assert.Equal(exe, Assert.Single(found).ExecutablePath);
    }

    [Fact]
    public void Epic_scanner_reads_item_manifests()
    {
        string manifestsDir = Path.Combine(_tempDir, "EpicManifests");
        string gameDir = Path.Combine(_tempDir, "EpicGames", "AlanWake2");
        Directory.CreateDirectory(manifestsDir);
        Directory.CreateDirectory(gameDir);

        string exePath = Path.Combine(gameDir, "AlanWake2.exe");
        File.WriteAllBytes(exePath, new byte[1024]);

        string itemPath = Path.Combine(manifestsDir, "aw2.item");
        File.WriteAllText(itemPath, $$"""
            {
                "DisplayName": "Alan Wake 2",
                "InstallLocation": {{System.Text.Json.JsonSerializer.Serialize(gameDir)}},
                "LaunchExecutable": "AlanWake2.exe",
                "bIsIncompleteInstall": false
            }
            """);

        var found = InstalledGamesScanner.ScanDirectories([], [manifestsDir]);

        var game = Assert.Single(found);
        Assert.Equal("Alan Wake 2", game.Name);
        Assert.Equal(exePath, game.ExecutablePath);
        Assert.Equal("Epic", game.Source);
    }

    // One manifest of an unexpected shape used to end the whole scan: the
    // dialog then said "no games found", Steam's included.
    [Theory]
    [InlineData("[]")]
    [InlineData("5")]
    [InlineData("""{ "DisplayName": 5, "InstallLocation": "C:\\x" }""")]
    [InlineData("""{ "DisplayName": "X", "InstallLocation": ["C:\\x"] }""")]
    public void An_odd_epic_manifest_does_not_hide_the_other_games(string oddManifest)
    {
        string manifestsDir = Path.Combine(_tempDir, "EpicManifests");
        string gameDir = Path.Combine(_tempDir, "EpicGames", "AlanWake2");
        Directory.CreateDirectory(manifestsDir);
        Directory.CreateDirectory(gameDir);
        File.WriteAllBytes(Path.Combine(gameDir, "AlanWake2.exe"), new byte[1024]);
        File.WriteAllText(Path.Combine(manifestsDir, "a-odd.item"), oddManifest);
        File.WriteAllText(Path.Combine(manifestsDir, "b-good.item"), System.Text.Json.JsonSerializer.Serialize(
            new { DisplayName = "Alan Wake 2", InstallLocation = gameDir, LaunchExecutable = "AlanWake2.exe" }));

        Assert.Equal("Alan Wake 2", Assert.Single(InstalledGamesScanner.ScanDirectories([], [manifestsDir])).Name);
    }

    [Fact]
    public async Task InstalledGames_dialog_hides_existing_and_auto_added_games_and_blocks_readding()
    {
        string steamCommon = Path.Combine(_tempDir, "steamapps", "common");
        string game1Root = Path.Combine(steamCommon, "Ready Or Not");
        string game1BinDir = Path.Combine(game1Root, "ReadyOrNot", "Binaries", "Win64");
        string game2Root = Path.Combine(steamCommon, "GameTwo");
        Directory.CreateDirectory(game1BinDir);
        Directory.CreateDirectory(game2Root);

        string exe1Shipping = Path.Combine(game1BinDir, "ReadyOrNotSteam-Win64-Shipping.exe");
        string exe1Launcher = Path.Combine(game1Root, "ReadyOrNot.exe");
        string exe2 = Path.Combine(game2Root, "game2.exe");
        File.WriteAllBytes(exe1Shipping, [1]);
        File.WriteAllBytes(exe1Launcher, [1]);
        File.WriteAllBytes(exe2, [2]);

        var h = new Harness();
        // Auto-add game 1 (via its shipping binary)
        h.Main.AutoAddDetectedGame(exe1Shipping);
        Assert.Single(h.Main.Games);
        Assert.True(h.Main.Games[0].AutoAdded);

        // Attempting to re-add via ADD (either the same exe or the root launcher in the same game folder) is blocked
        h.Main.AddGameFromPath(exe1Shipping);
        h.Main.AddGameFromPath(exe1Launcher);
        Assert.Single(h.Main.Games);

        h.Main.ScanInstalledGames = _ => Task.FromResult<IReadOnlyList<InstalledGameCandidate>>(
        [
            new("Ready or Not", exe1Launcher, "Steam", game1Root),
            new("Game Two", exe2, "Epic", game2Root),
        ]);

        await h.Main.OpenInstalledGamesCommand.ExecuteAsync(null);
        var dialog = h.Main.InstalledGamesDialog!;

        // Auto-added game 1 is filtered out completely; only Game Two is shown
        var single = Assert.Single(dialog.Items);
        Assert.Equal("Game Two", single.Name);
        Assert.True(single.CanSelect);
        Assert.True(single.IsChecked);

        Assert.True(dialog.AddSelectedCommand.CanExecute(null));
        dialog.AddSelectedCommand.Execute(null);

        Assert.Null(h.Main.InstalledGamesDialog);
        Assert.Equal(2, h.Main.Games.Count);
        Assert.Contains(h.Main.Games, g => g.ExecutablePath == exe2);
    }

    [Fact]
    public void SystemSettings_CloseToTrayDirectly_persists_when_toggled()
    {
        var h = new Harness();
        Assert.False(h.Main.SystemSettings.CloseToTrayDirectly);

        h.Main.SystemSettings.CloseToTrayDirectly = true;

        Assert.True(h.Main.SystemSettings.CloseToTrayDirectly);
        Assert.True(h.Store.Saved[^1].CloseToTrayDirectly);
    }

    // ── Percent-based Auto Purge ─────────────────────────────────────────

    [Fact]
    public void Percent_auto_purge_uses_total_ram_percentage()
    {
        var snap = new MemorySnapshot(TotalMb: 16_000, FreeMb: 1_200, StandbyMb: 4_100);

        // 25% of 16000 = 4000 (4100 >= 4000), 10% of 16000 = 1600 (1200 <= 1600)
        Assert.True(MemoryMonitorService.ShouldAutoPurge(
            enabled: true, standbyLimitMb: 0, freeLimitMb: 0, snap,
            idleGatePassed: true, blockingGameRunning: false, onlyInGames: false, anyGameRunning: false,
            usePercent: true, standbyLimitPercent: 25, freeLimitPercent: 10));

        // 30% of 16000 = 4800 -> standby 4100 < 4800 -> false
        Assert.False(MemoryMonitorService.ShouldAutoPurge(
            enabled: true, standbyLimitMb: 0, freeLimitMb: 0, snap,
            idleGatePassed: true, blockingGameRunning: false, onlyInGames: false, anyGameRunning: false,
            usePercent: true, standbyLimitPercent: 30, freeLimitPercent: 10));

        // 5% of 16000 = 800 -> free 1200 > 800 -> false
        Assert.False(MemoryMonitorService.ShouldAutoPurge(
            enabled: true, standbyLimitMb: 0, freeLimitMb: 0, snap,
            idleGatePassed: true, blockingGameRunning: false, onlyInGames: false, anyGameRunning: false,
            usePercent: true, standbyLimitPercent: 25, freeLimitPercent: 5));

        // Zero percent or zero total never purges
        Assert.False(MemoryMonitorService.ShouldAutoPurge(
            enabled: true, standbyLimitMb: 100, freeLimitMb: 5000, snap,
            idleGatePassed: true, blockingGameRunning: false, onlyInGames: false, anyGameRunning: false,
            usePercent: true, standbyLimitPercent: 0, freeLimitPercent: 10));
    }

    [Fact]
    public void Auto_purge_unit_switch_keeps_mb_and_percent_separate_and_clamps()
    {
        var mem = new FakeMemory();
        var h = new Harness(memory: mem);
        typeof(MainViewModel).GetField("_totalRamMb", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(h.Main, 16384L);

        h.Main.StandbyThresholdInput = 2048;
        h.Main.FreeThresholdInput = 1024;

        h.Main.SetAutoPurgeUnitCommand.Execute("%");
        Assert.True(h.Main.AutoPurgeUsePercent);
        Assert.True(mem.AutoPurgeUsePercent);

        h.Main.StandbyThresholdInput = 150;   // clamped to 100
        h.Main.FreeThresholdInput = -5;       // clamped to 0
        Assert.Equal(100, h.Main.StandbyLimitPercent);
        Assert.Equal(0, h.Main.FreeLimitPercent);

        h.Main.ApplyRecommendedThresholdsCommand.Execute(null);
        Assert.Equal(15, h.Main.StandbyLimitPercent);
        Assert.Equal(8, h.Main.FreeLimitPercent);

        // Switching back to MB preserves original MB values
        h.Main.SetAutoPurgeUnitCommand.Execute("MB");
        Assert.False(h.Main.AutoPurgeUsePercent);
        Assert.Equal(2048, h.Main.StandbyThresholdInput);
        Assert.Equal(1024, h.Main.FreeThresholdInput);
    }

    // ── Running Game Highlight & Tray Active Game ────────────────────────

    [Fact]
    public async Task Running_games_update_IsRunning_and_RunningGameNames()
    {
        var h = new Harness();
        string exe1 = Path.Combine(_tempDir, "cs2.exe");
        string exe2 = Path.Combine(_tempDir, "hades.exe");
        File.WriteAllBytes(exe1, [1]);
        File.WriteAllBytes(exe2, [1]);
        h.Main.AddGameFromPath(exe1);
        h.Main.AddGameFromPath(exe2);

        await h.Main.HandleRunningGamesAsync([exe1]);
        Assert.True(h.Main.Games[0].IsRunning);
        Assert.False(h.Main.Games[1].IsRunning);
        Assert.Equal(["cs2"], h.Main.RunningGameNames);

        await h.Main.HandleRunningGamesAsync([exe1, exe2]);
        Assert.True(h.Main.Games[1].IsRunning);
        Assert.Equal(["cs2", "hades"], h.Main.RunningGameNames);

        await h.GamesClosedAsync();
        Assert.False(h.Main.Games[0].IsRunning);
        Assert.False(h.Main.Games[1].IsRunning);
        Assert.Empty(h.Main.RunningGameNames);
    }

    [Fact]
    public void Tray_shows_active_game_in_menu_and_tooltip_and_hides_when_idle()
    {
        var loc = new FakeLocalization();
        var tray = new TrayIconService(loc);
        var menu = (WinForms.ContextMenuStrip)typeof(TrayIconService)
            .GetMethod("BuildMenu", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(tray, null)!;
        var activeItem = (WinForms.ToolStripMenuItem)typeof(TrayIconService)
            .GetField("_activeGameMenuItem", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(tray)!;

        // No active games -> menu item hidden
        tray.Refresh(new TrayState(true, 1, ActiveGames: []));
        Assert.False(activeItem.Available);
        Assert.False(activeItem.Enabled);

        // One active game -> visible and formatted
        tray.Refresh(new TrayState(true, 1, ActiveGames: ["Counter-Strike 2"]));
        Assert.True(activeItem.Available);
        Assert.Contains("Counter-Strike 2", activeItem.Text);
        string tip1 = tray.FormatTooltip(new TrayState(true, 1, FreeRamMb: 4000, StandbyRamMb: 2000, ActiveGames: ["Counter-Strike 2"]));
        Assert.Contains("Counter-Strike 2", tip1);
        Assert.True(tip1.Length <= 127);

        // Multiple games with very long name -> truncated safely within 127 chars
        string longName = new('A', 120);
        string tip2 = tray.FormatTooltip(new TrayState(true, 1, FreeRamMb: 4000, StandbyRamMb: 2000, ActiveGames: [longName, "Hades"]));
        Assert.Contains("(+1)", TrayIconService.FormatActiveGameSummary([longName, "Hades"]));
        Assert.True(tip2.Length <= 127);

        menu.Dispose();
    }

    // ── New Safe Maintenance Targets & Right-Click Folder Actions ────────

    [Fact]
    public async Task Thumbnail_cache_target_only_cleans_thumbcache_db_files()
    {
        string explorerDir = Path.Combine(_tempDir, "Explorer");
        Directory.CreateDirectory(explorerDir);
        string thumb1 = Path.Combine(explorerDir, "thumbcache_256.db");
        string thumb2 = Path.Combine(explorerDir, "thumbcache_idx.db");
        string icon   = Path.Combine(explorerDir, "iconcache_32.db");
        string other  = Path.Combine(explorerDir, "notes.txt");
        File.WriteAllBytes(thumb1, new byte[1024]);
        File.WriteAllBytes(thumb2, new byte[512]);
        File.WriteAllBytes(icon,   new byte[2048]);
        File.WriteAllBytes(other,  new byte[256]);

        var target = new FolderCleanupTarget(CleanupTargetIds.ThumbnailCache, [explorerDir], fileFilter: CleanupTargets.IsThumbnailCacheFile);
        var scan = await target.ScanAsync(CancellationToken.None);

        Assert.True(scan.Found);
        Assert.Equal(2, scan.Files);
        Assert.Equal(1536, scan.Bytes);

        var result = await target.CleanAsync(CancellationToken.None);
        Assert.Equal(2, result.Deleted);
        Assert.False(File.Exists(thumb1));
        Assert.False(File.Exists(thumb2));
        Assert.True(File.Exists(icon));
        Assert.True(File.Exists(other));
    }

    [Fact]
    public void Launcher_cache_roots_discover_steam_epic_webcache_and_discord()
    {
        string local = Path.Combine(_tempDir, "Local");
        string roaming = Path.Combine(_tempDir, "Roaming");
        Directory.CreateDirectory(Path.Combine(local, "EpicGamesLauncher", "Saved", "webcache_4430", "Cache"));

        var roots = CleanupTargets.LauncherCacheRoots(local, roaming);

        Assert.Contains(Path.Combine(local, "Steam", "htmlcache", "Cache"), roots);
        Assert.Contains(Path.Combine(local, "EpicGamesLauncher", "Saved", "webcache_4430", "Cache"), roots);
        Assert.Contains(Path.Combine(roaming, "discord", "Cache", "Cache_Data"), roots);
    }

    [Fact]
    public void Maintenance_location_actions_handle_folders_recycle_bin_and_groups()
    {
        string dirA = Path.Combine(_tempDir, "DirA");
        string dirB = Path.Combine(_tempDir, "DirB");
        string missing = Path.Combine(_tempDir, "DoesNotExist");
        Directory.CreateDirectory(dirA);
        Directory.CreateDirectory(dirB);

        var singleTarget = new FolderCleanupTarget(CleanupTargetIds.UserTemp, [dirA, missing]);
        var multiTarget  = new FolderCleanupTarget(CleanupTargetIds.LauncherCaches, [dirA, dirB]);
        var binTarget    = new RecycleBinTarget(() => default, () => 0);

        var vm = new MaintenanceViewModel(
            [singleTarget, multiTarget, binTarget],
            new InMemoryCleanupStatsStore(), NullProxy.Of<ISystemInfoService>(),
            NullProxy.Of<ISystemToolLauncher>(), NullProxy.Of<IDownloadsService>(),
            new FakeLocalization());

        var singleActions = vm.GetLocationActions(vm.Rows[0]);
        Assert.Single(singleActions);
        Assert.Equal(dirA, singleActions[0].Target);
        Assert.False(singleActions[0].IsShellUri);

        var multiActions = vm.GetLocationActions(vm.Rows[1]);
        Assert.Equal(2, multiActions.Count);

        var binActions = vm.GetLocationActions(vm.Rows[2]);
        Assert.Single(binActions);
        Assert.True(binActions[0].IsShellUri);
        Assert.Equal("shell:RecycleBinFolder", binActions[0].Target);

        string? launchedTarget = null;
        vm.LaunchLocation = (target, _) => { launchedTarget = target; return true; };
        vm.OpenLocationCommand.Execute(singleActions[0]);
        Assert.Equal(dirA, launchedTarget);
    }

    // ── Readable Game Names, Rename & Ignored Games Manager ──────────────

    [Fact]
    public async Task Library_scan_preserves_readable_name_and_rename_updates_running_names_and_persists()
    {
        string gameExe = Path.Combine(_tempDir, "FactoryGameSteam-Win64-Shipping.exe");
        File.WriteAllBytes(gameExe, [1]);

        var h = new Harness();
        h.Main.ScanInstalledGames = _ => Task.FromResult<IReadOnlyList<InstalledGameCandidate>>(
        [
            new("Satisfactory", gameExe, "Steam", _tempDir)
        ]);

        await h.Main.OpenInstalledGamesCommand.ExecuteAsync(null);
        h.Main.InstalledGamesDialog!.AddSelectedCommand.Execute(null);

        var entry = Assert.Single(h.Main.Games);
        Assert.Equal("Satisfactory", entry.DisplayName);
        Assert.True(entry.HasCustomDisplayName);

        await h.Main.HandleRunningGamesAsync([gameExe]);
        Assert.Equal(["Satisfactory"], h.Main.RunningGameNames);

        h.Main.OpenRenameGameCommand.Execute(entry);
        Assert.True(h.Main.IsRenameGameVisible);
        Assert.Equal("Satisfactory", h.Main.RenameGameInput);
        h.Main.RenameGameInput = "Satisfactory 1.0";
        h.Main.SaveRenameGameCommand.Execute(null);

        Assert.False(h.Main.IsRenameGameVisible);
        Assert.Equal("Satisfactory 1.0", entry.DisplayName);
        Assert.Equal(["Satisfactory 1.0"], h.Main.RunningGameNames);
        Assert.Equal("Satisfactory 1.0", h.LastSaved.Games[0].DisplayName);

        // Blank name resets back to executable filename
        h.Main.OpenRenameGameCommand.Execute(entry);
        h.Main.RenameGameInput = "   ";
        h.Main.SaveRenameGameCommand.Execute(null);
        Assert.Equal("FactoryGameSteam-Win64-Shipping", entry.DisplayName);
        Assert.False(entry.HasCustomDisplayName);
    }

    [Fact]
    public void Ignored_games_manager_lists_restores_and_clears_dismissed_auto_games()
    {
        string exe1 = Path.Combine(_tempDir, "auto1.exe");
        string exe2 = Path.Combine(_tempDir, "auto2.exe");
        File.WriteAllBytes(exe1, [1]);
        File.WriteAllBytes(exe2, [1]);

        var h = new Harness();
        h.Main.AutoAddDetectedGame(exe1);
        h.Main.AutoAddDetectedGame(exe2);

        h.Main.SelectedGame = h.Main.Games[0];
        h.Main.RemoveGameCommand.Execute(null);
        h.Main.SelectedGame = h.Main.Games[0];
        h.Main.RemoveGameCommand.Execute(null);

        Assert.Equal(2, h.Main.IgnoredGamesCount);
        Assert.True(h.Main.HasIgnoredGames);

        h.Main.OpenIgnoredGamesCommand.Execute(null);
        Assert.True(h.Main.IsIgnoredGamesVisible);
        Assert.Equal(2, h.Main.IgnoredGames.Count);

        h.Main.RestoreIgnoredGameCommand.Execute(exe1);
        Assert.Equal(1, h.Main.IgnoredGamesCount);
        Assert.DoesNotContain(exe1, h.LastSaved.IgnoredGamePaths);

        // Restored exe can be auto-added again
        h.Main.AutoAddDetectedGame(exe1);
        Assert.Single(h.Main.Games);

        h.Main.ClearIgnoredGamesCommand.Execute(null);
        Assert.Equal(0, h.Main.IgnoredGamesCount);
        Assert.Empty(h.LastSaved.IgnoredGamePaths);
    }

    [Theory]
    [InlineData("code")]
    [InlineData("devenv")]
    [InlineData("rider64")]
    [InlineData("spotify")]
    [InlineData("telegram")]
    [InlineData("windowsterminal")]
    [InlineData("Sidewatt")]
    [InlineData("YanPanel")]
    public void GameDetection_ignores_common_fullscreen_desktop_apps(string procName) =>
        Assert.True(GameDetectionService.IsIgnoredProcess(procName));

    // ── Timer Target Selection & Sleep(1) Jitter Benchmark ───────────────

    [Theory]
    [InlineData(5000u,  156250u, 5000u, 5000u)]
    [InlineData(5000u,  156250u, 4900u, 4900u)]
    [InlineData(10000u, 156250u, 5000u, 10000u)]
    [InlineData(10000u, 156250u, 10000u, 10000u)]
    public void Timer_target_units_resolve_within_chipset_bounds(uint desired, uint minRes, uint maxRes, uint expected) =>
        Assert.Equal(expected, TimerResolutionService.ResolveTargetUnits(desired, minRes, maxRes));

    [Fact]
    public async Task Switching_timer_target_updates_service_and_reactivates_when_active()
    {
        var h = new Harness();
        await h.Main.InitializeAsync();
        await h.Main.ToggleTimerResolutionCommand.ExecuteAsync(null);
        Assert.Equal(0.5, h.Main.ActualTimerMs);

        await h.Main.SetTimerTargetCommand.ExecuteAsync("1.0");
        Assert.True(h.Main.IsTimerTargetOneMs);
        Assert.Equal(10_000u, h.Timer.TargetUnits);
        Assert.Equal(1.0, h.Main.ActualTimerMs);
        Assert.Equal(10_000, h.LastSaved.TimerTargetUnits);
    }

    [Fact]
    public async Task Timer_jitter_benchmark_computes_metrics_and_verdict()
    {
        var result = TimerJitterResult.FromSamples([1.05, 1.15, 1.40, 1.00], kernelResolutionMs: 0.5);
        Assert.Equal(4, result.SampleCount);
        Assert.Equal(1.00, result.MinSleepMs, precision: 3);
        Assert.Equal(1.40, result.MaxSleepMs, precision: 3);
        Assert.Equal(1.15, result.AverageSleepMs, precision: 3);
        Assert.Equal(0.15, result.AverageDeltaMs, precision: 3);
        Assert.Equal(0.40, result.MaxDeltaMs, precision: 3);

        var h = new Harness();
        await h.Main.InitializeAsync();
        await h.Main.ToggleTimerResolutionCommand.ExecuteAsync(null);
        h.Main.MeasureTimerJitter = _ => Task.FromResult(result);

        await h.Main.OpenTimerVerifyCommand.ExecuteAsync(null);
        Assert.True(h.Main.IsTimerVerifyVisible);
        Assert.Equal("Good", h.Main.TimerVerifyTone);
        Assert.Equal("Str_TimerVerify_VerdictGood", h.Main.TimerVerifyVerdictText);

        h.Main.CloseTimerVerifyCommand.Execute(null);
        Assert.False(h.Main.IsTimerVerifyVisible);
    }

    // ── Stacked RAM Bar ──────────────────────────────────────────────────

    [Fact]
    public void Memory_bar_computes_segments_and_auto_purge_threshold_marker()
    {
        var h = new Harness();
        h.Main.ShowSnapshot(new MemorySnapshot(TotalMb: 16_000, FreeMb: 2_000, StandbyMb: 4_000));

        Assert.Equal(10_000, h.Main.UsedRamMb);
        Assert.Equal(10_000, h.Main.MemoryBarUsedLength.Value);
        Assert.Equal(4_000, h.Main.MemoryBarStandbyLength.Value);
        Assert.Equal(2_000, h.Main.MemoryBarFreeLength.Value);
        Assert.Equal(2.0, h.Main.MemoryBarGapLength.Value);
        Assert.False(h.Main.ShowMemoryThresholdMarker);

        h.Main.ShowSnapshot(new MemorySnapshot(TotalMb: 16_000, FreeMb: 6_000, StandbyMb: 0));
        Assert.Equal(0.0, h.Main.MemoryBarGapLength.Value);
        h.Main.ShowSnapshot(new MemorySnapshot(TotalMb: 16_000, FreeMb: 2_000, StandbyMb: 4_000));

        h.Main.AutoPurgeEnabled = true;
        h.Main.FreeLimitMb = 1_600;   // 10% of 16,000
        Assert.True(h.Main.ShowMemoryThresholdMarker);
        Assert.Equal(0.90, h.Main.MemoryThresholdLeftLength.Value, precision: 3);
        Assert.Equal(0.10, h.Main.MemoryThresholdRightLength.Value, precision: 3);

        h.Main.AutoPurgeUsePercent = true;
        h.Main.FreeLimitPercent = 25;
        Assert.True(h.Main.ShowMemoryThresholdMarker);
        Assert.Equal(0.75, h.Main.MemoryThresholdLeftLength.Value, precision: 3);
        Assert.Equal(0.25, h.Main.MemoryThresholdRightLength.Value, precision: 3);
    }

    // ── Updater Cancel + Pending Notes & ImportSettings Bug Fix ──────────

    private sealed class SlowCancelableUpdateService : IUpdateService
    {
        public bool IncludePreReleases { get; set; }
        public TaskCompletionSource DownloadStarted { get; } = new();
        public Task<UpdateCheckResult> CheckAsync(CancellationToken ct = default) =>
            Task.FromResult(new UpdateCheckResult(true, "v9.9.9-beta1", "https://github.com/Layellie/StandbyAndTimer/releases/tag/v9.9.9-beta1",
                "https://github.com/Layellie/StandbyAndTimer/releases/download/v9.9.9-beta1/setup.exe", new string('b', 64),
                "## What's New in v9.9.9-beta1\n- Beta feature"));

        public async Task DownloadAsync(string assetUrl, string targetPath, string expectedSha256,
                                        IProgress<double>? progress = null, CancellationToken ct = default)
        {
            DownloadStarted.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
        }
    }

    [Fact]
    public async Task Update_download_can_be_canceled_and_pending_notes_open_on_demand()
    {
        var svc = new SlowCancelableUpdateService();
        var s = new SettingsViewModel(NullProxy.Of<IAutoStartService>(), new FakeLocalization(),
            new FakeSettingsStore(), svc, NullProxy.Of<IThemeService>(), NullProxy.Of<ILogTailReader>());

        s.IncludeBetaUpdates = true;
        Assert.True(svc.IncludePreReleases);

        var check = await svc.CheckAsync();
        s.ApplyUpdateResult(check, openNotes: false);
        Assert.True(s.UpdateAvailable);
        Assert.False(s.IsUpdateNotesVisible);

        Assert.True(s.OpenPendingUpdateNotes());
        Assert.True(s.IsUpdateNotesVisible);
        s.CloseUpdateNotesCommand.Execute(null);

        var dlTask = s.DownloadAndInstallCommand.ExecuteAsync(null);
        await svc.DownloadStarted.Task;
        Assert.True(s.IsDownloading);
        Assert.True(s.CancelDownloadCommand.CanExecute(null));

        s.CancelDownloadCommand.Execute(null);
        await dlTask;

        Assert.False(s.IsDownloading);
        Assert.True(s.UpdateAvailable);
        Assert.Equal("Str_Settings_DownloadCanceled", s.UpdateStatus);
    }

    private sealed class RecordingThemeService : IThemeService
    {
        public Theme CurrentTheme { get; private set; } = Theme.Dark;
        public Theme EffectiveTheme => CurrentTheme;
        public List<Theme> Applied { get; } = [];
        public void SetTheme(Theme theme) { CurrentTheme = theme; Applied.Add(theme); }
        public void SetCustomAccent(string hex, bool pureBlack) => CustomThemePalette.Configure(hex, pureBlack);
        public event EventHandler? ThemeChanged { add { } remove { } }
        public void Dispose() { }
    }

    private sealed class RecordingLocService : ILocalizationService
    {
        public Language CurrentLanguage { get; private set; } = Language.English;
        public List<Language> Applied { get; } = [];
        public void SetLanguage(Language lang) { CurrentLanguage = lang; Applied.Add(lang); }
        public string GetString(string key) => key;
        public event EventHandler? LanguageChanged { add { } remove { } }
    }

    private sealed class FixedGlobalTimer : IGlobalTimerSetting
    {
        public bool IsSupported => true;
        public bool IsEnabled => true;
        public bool TrySetEnabled(bool enabled) => true;
        public DateTime LastBootUtc => new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
    }

    [Fact]
    public async Task ImportSettings_preserves_machine_state_in_storage_and_applies_language_and_theme_live()
    {
        var localChangedUtc  = new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc);
        var localAutoClean   = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);
        var store = new FakeSettingsStore(new AppSettings
        {
            FirstRunCompleted         = true,
            Language                  = Language.English,
            Theme                     = Theme.Dark,
            GlobalTimerPromptAnswered = true,
            GlobalTimerSetByApp       = true,
            GlobalTimerChangedUtc     = localChangedUtc,
            GlobalTimerBootValue      = false,
            AutoCleanLastRunUtc       = localAutoClean,
        });
        var loc   = new RecordingLocService();
        var theme = new RecordingThemeService();
        var settingsVm = new SettingsViewModel(NullProxy.Of<IAutoStartService>(), loc, store,
            NullProxy.Of<IUpdateService>(), theme, NullProxy.Of<ILogTailReader>());
        var systemVm = new SystemViewModel(new FixedGlobalTimer());
        var main = new MainViewModel(new FakeTimer(), NullProxy.Of<IStandbyPurgeService>(),
            NullProxy.Of<IMemoryMonitorService>(), store, loc, NullProxy.Of<IGameDetectionService>(),
            settingsVm, systemVm);
        await main.InitializeAsync();
        store.Saved.Clear();

        var importedFromOtherPc = new AppSettings
        {
            Language                  = Language.Turkish,
            Theme                     = Theme.Light,
            StandbyLimitMb            = 3072,
            GlobalTimerPromptAnswered = false,
            GlobalTimerSetByApp       = false,
            GlobalTimerChangedUtc     = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            GlobalTimerBootValue      = true,
            AutoCleanLastRunUtc       = new DateTime(2025, 2, 2, 0, 0, 0, DateTimeKind.Utc),
        };

        settingsVm.ApplyImportedSettings(importedFromOtherPc);

        // Machine-specific values survived in the ONLY persisted save!
        var persisted = Assert.Single(store.Saved);
        Assert.True(persisted.GlobalTimerPromptAnswered);
        Assert.True(persisted.GlobalTimerSetByApp);
        Assert.Equal(localChangedUtc, persisted.GlobalTimerChangedUtc);
        Assert.False(persisted.GlobalTimerBootValue);
        Assert.Equal(localAutoClean, persisted.AutoCleanLastRunUtc);
        Assert.Equal(3072, persisted.StandbyLimitMb);

        // Language and theme applied live without waiting for restart!
        Assert.Equal(Language.Turkish, loc.CurrentLanguage);
        Assert.Equal(Theme.Light, theme.CurrentTheme);
        Assert.Contains(Language.Turkish, loc.Applied);
        Assert.Contains(Theme.Light, theme.Applied);
    }

    [Fact]
    public void ThemeSwatchConverter_provides_non_transparent_bg_and_accent_for_every_theme()
    {
        var conv = new StandbyAndTimer.Views.Converters.ThemeSwatchConverter();
        foreach (Theme t in Enum.GetValues<Theme>())
        {
            var bg     = Assert.IsAssignableFrom<System.Windows.Media.Brush>(conv.Convert(t, typeof(System.Windows.Media.Brush), "bg", System.Globalization.CultureInfo.InvariantCulture));
            var accent = Assert.IsAssignableFrom<System.Windows.Media.Brush>(conv.Convert(t, typeof(System.Windows.Media.Brush), "accent", System.Globalization.CultureInfo.InvariantCulture));
            Assert.NotSame(System.Windows.Media.Brushes.Transparent, bg);
            Assert.NotSame(System.Windows.Media.Brushes.Transparent, accent);
        }
    }

    [Fact]
    public async Task OpenUpdateNotesCommand_opens_notes_when_pending_or_settings_fallback()
    {
        var svc = new SlowCancelableUpdateService();
        var s = new SettingsViewModel(NullProxy.Of<IAutoStartService>(), new FakeLocalization(),
            new FakeSettingsStore(), svc, NullProxy.Of<IThemeService>(), NullProxy.Of<ILogTailReader>());

        // No pending notes -> navigates to Settings tab
        s.OpenUpdateNotesCommand.Execute(null);
        Assert.True(s.IsOpen);
        s.IsOpen = false;

        // Pending update -> opens What's New dialog directly
        var check = await svc.CheckAsync();
        s.ApplyUpdateResult(check, openNotes: false);
        s.OpenUpdateNotesCommand.Execute(null);
        Assert.True(s.IsUpdateNotesVisible);
    }
}
