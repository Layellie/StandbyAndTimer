using StandbyAndTimer.Core.Models;

namespace StandbyAndTimer.Tests;

/// <summary>Removing a game from the list can be taken back for a few seconds, with its name and rules.</summary>
public class UndoRemoveTests
{
    private static GameEntry Game(string name, bool auto = false) => new()
    {
        DisplayName = "My " + name, ExecutablePath = $@"C:\Games\{name}\{name}.exe", AutoAdded = auto,
        Priority = GamePriority.AboveNormal, AllowAutoPurge = false, PurgeOnExit = true, LaunchCount = 7,
    };

    private static async Task<Harness> List(params GameEntry[] games)
    {
        var h = new Harness(new AppSettings { FirstRunCompleted = true, GlobalTimerPromptAnswered = true, Games = [.. games] });
        await h.Main.InitializeAsync();
        h.Main.UndoDelay = (_, ct) => Task.Delay(Timeout.Infinite, ct);
        return h;
    }

    private static void Remove(Harness h, int index)
    {
        h.Main.SelectedGame = h.Main.Games[index];
        h.Main.RemoveGameCommand.Execute(null);
    }

    [Fact]
    public async Task A_removed_game_comes_back_to_its_place_with_its_rules()
    {
        var h = await List(Game("A"), Game("B"), Game("C"));
        Assert.False(h.Main.CanUndoRemove);

        Remove(h, 1);
        Assert.True(h.Main.CanUndoRemove);
        Assert.Equal(2, h.LastSaved.Games.Count);

        h.Main.UndoRemoveGameCommand.Execute(null);

        Assert.Equal(["My A", "My B", "My C"], h.Main.Games.Select(g => g.DisplayName));
        var back = h.LastSaved.Games[1];
        Assert.Equal((GamePriority.AboveNormal, false, true, 7), (back.Priority, back.AllowAutoPurge, back.PurgeOnExit, back.LaunchCount));
        Assert.Same(h.Main.Games[1], h.Main.SelectedGame);
        Assert.False(h.Main.CanUndoRemove);
    }

    [Fact]
    public async Task An_auto_added_game_is_no_longer_ignored()
    {
        var h = await List(Game("A", auto: true));
        Remove(h, 0);
        Assert.Single(h.LastSaved.IgnoredGamePaths!);

        h.Main.UndoRemoveGameCommand.Execute(null);

        Assert.Empty(h.LastSaved.IgnoredGamePaths!);
        Assert.True(Assert.Single(h.Main.Games).AutoAdded);
    }

    [Fact]
    public async Task The_offer_ends_by_itself()
    {
        var h = await List(Game("A"));
        var wait = new TaskCompletionSource();
        TimeSpan asked = default;
        h.Main.UndoDelay = (t, _) => { asked = t; return wait.Task; };

        Remove(h, 0);
        Assert.True(h.Main.CanUndoRemove);
        wait.SetResult();
        await h.Main.UndoOfferEnded!;

        Assert.False(h.Main.CanUndoRemove);
        Assert.InRange(asked.TotalSeconds, 5, 15);
        h.Main.UndoRemoveGameCommand.Execute(null);
        Assert.Empty(h.Main.Games);
    }

    [Fact]
    public async Task Removing_a_second_game_offers_that_one()
    {
        var h = await List(Game("A"), Game("B"));
        Remove(h, 0);
        Remove(h, 0);

        h.Main.UndoRemoveGameCommand.Execute(null);

        Assert.Equal("My B", Assert.Single(h.Main.Games).DisplayName);
    }

    [Fact]
    public async Task A_game_added_again_meanwhile_is_not_doubled()
    {
        const string notepad = @"C:\Windows\System32\notepad.exe";
        var h = await List(new GameEntry { DisplayName = "N", ExecutablePath = notepad });
        Remove(h, 0);
        h.Main.AddGameFromPath(notepad);

        h.Main.UndoRemoveGameCommand.Execute(null);

        Assert.Single(h.Main.Games);
    }

    [Fact]
    public async Task Another_list_from_an_import_ends_the_offer()
    {
        var h = await List(Game("A"));
        Remove(h, 0);

        h.Settings.ApplyImportedSettings(new AppSettings { FirstRunCompleted = true, Games = [Game("B")] });

        Assert.False(h.Main.CanUndoRemove);
    }

    // Removed by mistake while it is played: taking it back is no new launch.
    [Fact]
    public async Task A_running_game_that_comes_back_was_not_started_again()
    {
        var game = Game("A");
        var h = await List(game);
        int notified = 0;
        h.Main.GameStartedNotification += (_, _) => notified++;
        await h.Main.HandleRunningGamesAsync([game.ExecutablePath]);
        Assert.Equal(1, notified);

        Remove(h, 0);
        h.NowMs += 1000;
        await h.Main.HandleRunningGamesAsync([]);
        h.Main.UndoRemoveGameCommand.Execute(null);
        h.NowMs += 1000;
        await h.Main.HandleRunningGamesAsync([game.ExecutablePath]);

        Assert.Equal(1, notified);
        Assert.Equal(8, h.Main.Games[0].LaunchCount);
        Assert.True(h.Main.Games[0].IsRunning);
    }
}
