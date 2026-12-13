using System.Runtime.InteropServices;
using StandbyAndTimer.Core.Interfaces;
using StandbyAndTimer.Core.Models;
using StandbyAndTimer.Services;
using StandbyAndTimer.ViewModels;

namespace StandbyAndTimer.Tests;

// Settings -> Recent logs -> "Copy for report": what the text says, that it
// carries no user name or game folders, and how the button reacts.
public class DiagnosticsReportTests
{
    [Theory]
    [InlineData(@"C:\Users\samet\AppData\Roaming\x.json", @"C:\Users\<user>\AppData\Roaming\x.json")]
    [InlineData(@"d:\users\Ali Veli\Desktop\game.exe", @"d:\users\<user>\Desktop\game.exe")]
    [InlineData(@"two C:\Users\a\x and E:\Users\b\y", @"two C:\Users\<user>\x and E:\Users\<user>\y")]
    [InlineData(@"C:\Program Files\StandbyAndTimer\updates", @"C:\Program Files\StandbyAndTimer\updates")]
    public void Redact_replaces_the_user_folder_only(string input, string expected) =>
        Assert.Equal(expected, DiagnosticsReport.Redact(input));

    private static DiagnosticsInfo Sample() => new()
    {
        TimerOn = true, ActualTimerMs = 0.5, TimerLock = TimerLockMode.InGame,
        GlobalTimerOn = true, GlobalTimerRestart = true,
        AutoPurge = true, AutoPurgeInGames = true, StandbyLimitMb = 4096, FreeLimitMb = 1024, DeepPurge = true,
        TotalRamMb = 16087, FreeRamMb = 2356, StandbyRamMb = 3600,
        GameMode = true, Language = "Turkish", Theme = "Black",
        Games =
        [
            new GameEntry { DisplayName = "cs2", ExecutablePath = @"D:\SteamLibrary\steamapps\common\Counter-Strike Global Offensive\game\bin\win64\cs2.exe" },
            new GameEntry { DisplayName = "witcher3", ExecutablePath = @"C:\Users\samet\Games\witcher3.exe", AutoAdded = true,
                            IsMissing = true, BoostRefused = true, Priority = GamePriority.AboveNormal, TimerInGame = false },
        ],
    };

    [Fact]
    public void Build_lists_state_and_games_by_exe_name_only()
    {
        string text = DiagnosticsReport.Build(Sample(), "3.0.10+abc", "Windows 11 Home 25H2 (build 26300.1), X64",
                                              ".NET 10.0.1", elevated: true, "line one\nline two\n");

        Assert.Contains("StandbyAndTimer 3.0.10+abc", text);
        Assert.Contains("Windows 11 Home 25H2 (build 26300.1), X64", text);
        Assert.Contains(".NET 10.0.1, administrator: yes", text);
        Assert.Contains("Update channel: stable", text);
        Assert.Contains("Timer: on, system timer now 0.500 ms, lock: InGame, target: 0.5 ms", text);
        Assert.Contains("(GlobalTimerResolutionRequests): on, waiting for a restart", text);
        Assert.Contains("Auto purge: on, standby at least 4096 MB, free below 1024 MB, only while a game runs, deep purge", text);
        Assert.Contains("Memory: 16087 MB total, 2356 MB free, 3600 MB standby", text);
        Assert.Contains("Game mode: on, 2 game(s) listed", text);
        Assert.Contains("  cs2.exe" + Environment.NewLine, text);
        Assert.Contains("  witcher3.exe (AboveNormal, auto, missing, refused the priority, no timer)", text);
        Assert.DoesNotContain("SteamLibrary", text);
        Assert.DoesNotContain("samet", text);
        Assert.EndsWith("line one\nline two\n", text);
    }

    [Fact]
    public void Build_includes_timer_target_beta_channel_and_gaming_health()
    {
        var info = Sample() with
        {
            TimerTargetUnits   = 10_000,
            IncludeBetaUpdates = true,
            GamingHealth       = new GamingInfo(true, false, false, true, VbsEnabled: false, WindowedGameOptimization: true),
        };
        string text = DiagnosticsReport.Build(info, "3.0.12-beta2", "Windows 11", ".NET 10", true, "");

        Assert.Contains("Update channel: beta", text);
        Assert.Contains("target: 1.0 ms", text);
        Assert.Contains("Gaming settings: HAGS=on, DirectFlip=on, VBS=off, MemoryIntegrity=off, BackgroundRecording=off, GameMode=on", text);
    }

    [Fact]
    public void Build_removes_the_user_name_from_log_lines()
    {
        string text = DiagnosticsReport.Build(Sample(), "1", "w", "r", elevated: false,
                                              @"12:00:01 [INFO ] Update download finished -> C:\Users\samet\AppData\Local\Temp\x.exe" + "\n");
        Assert.Contains(@"C:\Users\<user>\AppData\Local\Temp\x.exe", text);
        Assert.DoesNotContain("samet", text);
        Assert.Contains("administrator: no", text);
    }

    [Fact]
    public void Build_says_none_when_the_log_is_empty()
    {
        string text = DiagnosticsReport.Build(new DiagnosticsInfo(), "1", "w", "r", true, "");
        Assert.Contains("Last log lines:" + Environment.NewLine + "(none)", text);
        Assert.Contains("Game mode: off, 0 game(s) listed", text);
    }

    private sealed class FixedTail(string text) : ILogTailReader
    {
        public Task<string> ReadTailAsync(int maxLines, CancellationToken ct = default) => Task.FromResult(text);
    }

    private static (SettingsViewModel vm, MainViewModel main) ViewModels(string tail)
    {
        var loc = new FakeLocalization();
        var store = new FakeSettingsStore();
        var settings = new SettingsViewModel(NullProxy.Of<IAutoStartService>(), loc, store, NullProxy.Of<IUpdateService>(),
                                             NullProxy.Of<IThemeService>(), new FixedTail(tail))
        {
            DiagnosticsCopiedFor = TimeSpan.Zero,
        };
        var main = new MainViewModel(new FakeTimer(), NullProxy.Of<IStandbyPurgeService>(), NullProxy.Of<IMemoryMonitorService>(),
                                     store, loc, NullProxy.Of<IGameDetectionService>(), settings);
        return (settings, main);
    }

    [Fact]
    public async Task Copy_puts_the_report_on_the_clipboard_and_says_copied()
    {
        var (vm, main) = ViewModels(@"a line about C:\Users\samet\x" + "\n");
        main.Games.Add(new GameEntry { DisplayName = "eldenring", ExecutablePath = @"E:\Games\ELDEN RING\Game\eldenring.exe" });
        string? copied = null;
        vm.SetClipboardText = t => copied = t;
        var shown = new List<bool>();
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(SettingsViewModel.DiagnosticsCopied)) shown.Add(vm.DiagnosticsCopied); };

        await vm.CopyDiagnosticsCommand.ExecuteAsync(null);

        Assert.NotNull(copied);
        Assert.StartsWith("StandbyAndTimer ", copied);
        Assert.Contains("  eldenring.exe", copied);
        Assert.Contains(@"C:\Users\<user>\x", copied);
        Assert.DoesNotContain("ELDEN RING", copied);
        Assert.Equal(new[] { true, false }, shown);   // "Copied", then back to the label
        Assert.Equal(string.Empty, vm.UpdateStatus);
    }

    [Fact]
    public async Task A_busy_clipboard_is_reported_not_swallowed()
    {
        var (vm, _) = ViewModels("x\n");
        vm.SetClipboardText = _ => throw new ExternalException("OpenClipboard failed");

        await vm.CopyDiagnosticsCommand.ExecuteAsync(null);

        Assert.False(vm.DiagnosticsCopied);
        Assert.Equal("Str_Settings_ReportFailed", vm.UpdateStatus);
    }
}
