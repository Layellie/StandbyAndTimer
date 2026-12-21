using StandbyAndTimer.Core.Interfaces;
using StandbyAndTimer.Core.Models;
using StandbyAndTimer.ViewModels;

namespace StandbyAndTimer.Tests;

// Some games close and start their own exe again while they launch (seen in a
// real log: Rainbow Six ran 11 s, was gone 22 s, ran 5 s, was gone 20 s, then
// stayed). That is one launch: one count, one notification, and the timer
// stays on in between.
public class GameRestartTests
{
    private const string Exe = @"C:\Games\RainbowSix.exe";

    private readonly RecordingPurge _purge = new();
    private readonly List<GameStartedArgs> _shown = [];

    private sealed class RecordingPurge : IStandbyPurgeService
    {
        public List<PurgeTrigger> Triggers { get; } = [];
        public bool LightMode { get; set; }
        public bool DeepMode  { get; set; }
        public event EventHandler<PurgeResult>? PurgeSucceeded { add { } remove { } }
        public Task<bool> PurgeAsync(PurgeTrigger trigger = PurgeTrigger.Manual) { Triggers.Add(trigger); return Task.FromResult(true); }
    }

    private async Task<Harness> MakeAsync()
    {
        var h = new Harness(new AppSettings
        {
            TimerLock = TimerLockMode.InGame,
            FirstRunCompleted = true,
            Games = [new GameEntry { DisplayName = "RainbowSix", ExecutablePath = Exe, PurgeOnStart = true, PurgeOnExit = true }],
        }, purge: _purge);
        await h.Main.InitializeAsync();
        h.Main.GameStartedNotification += (_, a) => _shown.Add(a);
        return h;
    }

    private static async Task RunForAsync(Harness h, int seconds, params string[] running)
    {
        for (int i = 0; i < seconds; i++)
        {
            h.NowMs += 1000;
            await h.Main.HandleRunningGamesAsync(running);
        }
    }

    [Fact]
    public async Task A_game_that_restarts_itself_is_one_launch()
    {
        var h = await MakeAsync();

        await RunForAsync(h, 11, Exe);
        await RunForAsync(h, 22);
        await RunForAsync(h, 5, Exe);
        await RunForAsync(h, 20);
        await RunForAsync(h, 60, Exe);

        Assert.Equal(1, h.Main.Games[0].LaunchCount);
        Assert.Single(_shown);
        Assert.Equal([PurgeTrigger.GameStart], _purge.Triggers);
        Assert.Equal((1, 0), (h.Timer.Activations, h.Timer.Deactivations));
        Assert.True(h.Main.Games[0].IsRunning);
    }

    [Fact]
    public async Task A_game_that_stays_closed_has_exited_after_the_grace_time()
    {
        var h = await MakeAsync();
        await RunForAsync(h, 5, Exe);

        await RunForAsync(h, 29);
        Assert.True(h.Main.TimerActive);
        Assert.DoesNotContain(PurgeTrigger.GameExit, _purge.Triggers);

        await RunForAsync(h, 1);
        Assert.False(h.Main.TimerActive);
        Assert.False(h.Main.Games[0].IsRunning);
        Assert.Equal([PurgeTrigger.GameStart, PurgeTrigger.GameExit], _purge.Triggers);

        await RunForAsync(h, 1, Exe);   // a real second launch
        Assert.Equal(2, h.Main.Games[0].LaunchCount);
        Assert.Equal(2, _shown.Count);
    }

    [Fact]
    public async Task The_list_and_the_tray_show_it_as_running_only_while_it_runs()
    {
        var h = await MakeAsync();
        await RunForAsync(h, 5, Exe);
        Assert.Equal(["RainbowSix"], h.Main.RunningGameNames);

        await RunForAsync(h, 1);
        Assert.False(h.Main.Games[0].IsRunning);
        Assert.Empty(h.Main.RunningGameNames);

        await RunForAsync(h, 1, Exe);
        Assert.True(h.Main.Games[0].IsRunning);
    }

    [Fact]
    public async Task A_game_removed_from_the_list_does_not_hold_the_timer()
    {
        var h = await MakeAsync();
        await RunForAsync(h, 5, Exe);

        h.Main.SelectedGame = h.Main.Games[0];
        h.Main.RemoveGameCommand.Execute(null);
        await RunForAsync(h, 1);        // the monitor no longer looks for it

        Assert.False(h.Main.TimerActive);
    }

    [Fact]
    public async Task Turn_off_when_idle_waits_too_while_the_game_restarts_itself()
    {
        var h = await MakeAsync();
        h.Main.Settings.TimerIdleOffEnabled = true;
        var idle = new MemorySnapshot(16_000, 4_000, 4_000) { IdleFor = TimeSpan.FromHours(1) };

        await h.Main.HandleTickAsync(idle with { RunningGamePaths = [Exe] });
        h.NowMs += 10_000;
        await h.Main.HandleTickAsync(idle);

        Assert.Equal((1, 0), (h.Timer.Activations, h.Timer.Deactivations));
    }
}
