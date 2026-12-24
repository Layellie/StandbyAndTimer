using System.Collections.Concurrent;
using StandbyAndTimer.Core.Models;

namespace StandbyAndTimer.Tests;

/// <summary>
/// The save that waits half a second for the typing to stop reads the game
/// list: that has to happen on the thread that changes the list.
/// </summary>
public class SaveOnTheUiThreadTests
{
    private sealed class QueueContext : SynchronizationContext
    {
        public BlockingCollection<(SendOrPostCallback, object?)> Work { get; } = [];
        public override void Post(SendOrPostCallback d, object? state) => Work.Add((d, state));
    }

    [Fact]
    public async Task A_delayed_save_runs_where_the_setting_was_changed()
    {
        var h = new Harness(new AppSettings { FirstRunCompleted = true, GlobalTimerPromptAnswered = true });
        await h.Main.InitializeAsync();
        int before = h.Store.Saved.Count;
        var ui = new QueueContext();
        var old = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(ui);
        try { h.Main.StandbyLimitMb = 4096; }
        finally { SynchronizationContext.SetSynchronizationContext(old); }

        Assert.True(ui.Work.TryTake(out var work, TimeSpan.FromSeconds(10)), "nothing came back to the thread");
        Assert.Equal(before, h.Store.Saved.Count);
        work.Item1(work.Item2);

        Assert.Equal(before + 1, h.Store.Saved.Count);
        Assert.Equal(4096, h.LastSaved.StandbyLimitMb);
    }
}
