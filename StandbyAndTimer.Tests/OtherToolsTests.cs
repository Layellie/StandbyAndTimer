using StandbyAndTimer.Core.Models;
using StandbyAndTimer.Services;

namespace StandbyAndTimer.Tests;

// Another program doing one of the app's jobs (ISLC, a timer tool) is named
// on the status line, once per session, and only while the app does that job too.
public class OtherToolsTests
{
    private const string Islc  = "Intelligent standby list cleaner ISLC";
    private const string Timer = "SetTimerResolution";

    private static Harness With(params string[] running)
    {
        var h = new Harness();
        h.Main.RunningOtherToolNames = () => new HashSet<string>(running, StringComparer.OrdinalIgnoreCase);
        h.Main.StatusMessage = "before";
        return h;
    }

    [Fact]
    public async Task A_second_standby_cleaner_is_named_while_auto_purge_is_on()
    {
        var h = With(Islc.ToUpperInvariant());   // process names match without case
        h.Main.AutoPurgeEnabled = true;

        await h.Main.CheckOtherToolsAsync();

        Assert.Equal("Str_Status_OtherStandbyCleaner", h.Main.StatusMessage);
    }

    [Fact]
    public async Task Once_per_session()
    {
        var h = With(Islc);
        h.Main.AutoPurgeEnabled = true;
        await h.Main.CheckOtherToolsAsync();

        h.Main.StatusMessage = "later";
        await h.Main.CheckOtherToolsAsync();   // the window shown again

        Assert.Equal("later", h.Main.StatusMessage);
    }

    [Fact]
    public async Task Nothing_is_said_when_the_app_does_not_do_that_job()
    {
        var h = With(Islc, Timer);   // auto purge off, timer off and unlocked

        await h.Main.CheckOtherToolsAsync();

        Assert.Equal("before", h.Main.StatusMessage);
    }

    [Theory]
    [InlineData(TimerLockMode.Locked)]
    [InlineData(TimerLockMode.InGame)]
    public async Task A_timer_tool_is_named_while_the_timer_can_turn_on(TimerLockMode mode)
    {
        var h = With(Timer);
        h.Main.TimerLock = mode;

        await h.Main.CheckOtherToolsAsync();

        Assert.Equal("Str_Status_OtherTimerTool", h.Main.StatusMessage);
    }

    [Fact]
    public async Task One_program_per_show_the_next_one_at_the_next_show()
    {
        var h = With(Islc, Timer);
        h.Main.AutoPurgeEnabled = true;
        h.Main.TimerLock = TimerLockMode.Locked;

        await h.Main.CheckOtherToolsAsync();
        Assert.Equal("Str_Status_OtherStandbyCleaner", h.Main.StatusMessage);

        await h.Main.CheckOtherToolsAsync();
        Assert.Equal("Str_Status_OtherTimerTool", h.Main.StatusMessage);
    }

    [Fact]
    public async Task A_failed_process_query_says_nothing()
    {
        var h = new Harness();
        h.Main.AutoPurgeEnabled = true;
        h.Main.StatusMessage = "before";
        h.Main.RunningOtherToolNames = () => throw new InvalidOperationException("query failed");

        await h.Main.CheckOtherToolsAsync();

        Assert.Equal("before", h.Main.StatusMessage);
    }

    [Fact]
    public void The_filter_holds_every_known_name()
    {
        Assert.Equal(OtherTools.Known.Count, OtherTools.Names.Count);
        Assert.Contains("MEMREDUCT", OtherTools.Names);
    }
}
