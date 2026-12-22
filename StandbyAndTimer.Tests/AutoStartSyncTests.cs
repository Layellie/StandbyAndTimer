using StandbyAndTimer.Core.Models;

namespace StandbyAndTimer.Tests;

// The switch used to show the saved setting only. The installer's own tick,
// an import or the Task Scheduler window could leave it saying the opposite
// of what Windows does at logon.
public class AutoStartSyncTests
{
    private static async Task<(Harness H, FakeAutoStart Task)> LoadAsync(bool saved, bool? task)
    {
        var auto = new FakeAutoStart(task);
        var h = new Harness(new AppSettings { FirstRunCompleted = true, AutoStartEnabled = saved }, autoStart: auto);
        await h.Main.InitializeAsync();
        h.Store.Saved.Clear();
        return (h, auto);
    }

    [Theory]
    [InlineData(false, true)]    // ticked in the installer
    [InlineData(true, false)]    // removed or switched off in the Task Scheduler
    public async Task The_switch_follows_the_task_and_is_saved(bool saved, bool task)
    {
        var (h, auto) = await LoadAsync(saved, task);

        await h.Settings.SyncAutoStartAsync();

        Assert.Equal(task, h.Settings.AutoStartEnabled);
        Assert.Equal(task, h.LastSaved.AutoStartEnabled);
        Assert.Empty(auto.Calls);   // only read: the task itself stays as it is
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, null)]     // not readable: keep what is saved
    public async Task Nothing_is_saved_when_there_is_nothing_to_correct(bool saved, bool? task)
    {
        var (h, _) = await LoadAsync(saved, task);

        await h.Settings.SyncAutoStartAsync();

        Assert.Equal(saved, h.Settings.AutoStartEnabled);
        Assert.Empty(h.Store.Saved);
    }

    [Fact]
    public async Task A_click_while_the_state_is_read_wins()
    {
        var (h, auto) = await LoadAsync(saved: false, task: false);
        auto.Reading = () => h.Settings.AutoStartEnabled = true;

        await h.Settings.SyncAutoStartAsync();

        Assert.True(h.Settings.AutoStartEnabled);
        Assert.True(auto.TaskOn);
    }

    [Theory]
    [InlineData(false, true, "on")]
    [InlineData(true, false, "off")]
    public async Task An_import_makes_or_removes_the_task(bool before, bool imported, string call)
    {
        var (h, auto) = await LoadAsync(before, before);

        h.Settings.ApplyImportedSettings(new AppSettings { FirstRunCompleted = true, AutoStartEnabled = imported });

        Assert.Equal([call], auto.Calls);
        Assert.Equal(imported, auto.TaskOn);
        Assert.Equal(imported, h.Settings.AutoStartEnabled);
    }

    [Fact]
    public async Task An_import_with_the_same_choice_leaves_the_task_alone()
    {
        var (h, auto) = await LoadAsync(saved: true, task: true);

        h.Settings.ApplyImportedSettings(new AppSettings { FirstRunCompleted = true, AutoStartEnabled = true });

        Assert.Empty(auto.Calls);
    }

    [Fact]
    public async Task Reset_defaults_removes_the_task_once()
    {
        var (h, auto) = await LoadAsync(saved: true, task: true);

        h.Settings.ResetDefaultsCommand.Execute(null);
        h.Settings.ResetDefaultsCommand.Execute(null);

        Assert.Equal(["off"], auto.Calls);
        Assert.False(h.Settings.AutoStartEnabled);
    }

    [Fact]
    public async Task A_refused_change_puts_the_switch_back_and_says_so()
    {
        var (h, auto) = await LoadAsync(saved: false, task: false);
        auto.Works = false;

        h.Settings.AutoStartEnabled = true;

        Assert.False(h.Settings.AutoStartEnabled);
        Assert.False(h.LastSaved.AutoStartEnabled);
        Assert.Equal("Str_Settings_AutoStartFailedOn", h.Settings.UpdateStatus);
    }

    // schtasks fails when there is no task to delete; off is what was asked for.
    [Fact]
    public async Task Switching_off_without_a_task_is_not_an_error()
    {
        var (h, auto) = await LoadAsync(saved: true, task: false);
        auto.Works = false;

        h.Settings.AutoStartEnabled = false;

        Assert.False(h.Settings.AutoStartEnabled);
        Assert.NotEqual("Str_Settings_AutoStartFailedOff", h.Settings.UpdateStatus);
    }
}
