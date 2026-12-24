using System.Xml.Linq;
using StandbyAndTimer.Services;

namespace StandbyAndTimer.Tests;

// The logon task used to be made with schtasks switches, which leave Windows'
// own defaults in place: below-normal CPU, low I/O and memory priority, not
// on battery, ended after 72 hours.
public class AutoStartTaskTests
{
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    // What "schtasks /create /sc onlogon /rl highest" stored (3.0.13 and older).
    private const string SchtasksXml = """
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <RegistrationInfo><Author>PC\user</Author><URI>\StandbyAndTimer_AutoStart</URI></RegistrationInfo>
          <Principals><Principal id="Author"><UserId>S-1-5-21-1-2-3-1001</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
          <Settings>
            <DisallowStartIfOnBatteries>true</DisallowStartIfOnBatteries>
            <StopIfGoingOnBatteries>true</StopIfGoingOnBatteries>
            <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
          </Settings>
          <Triggers><LogonTrigger><StartBoundary>2026-12-14T01:43:00</StartBoundary></LogonTrigger></Triggers>
          <Actions Context="Author"><Exec><Command>"C:\Program Files\StandbyAndTimer\StandbyAndTimer.exe"</Command><Arguments>-hidden</Arguments></Exec></Actions>
        </Task>
        """;

    private static void AssertRunsLikeAProgramStartedByHand(string xml)
    {
        var settings = XDocument.Parse(xml).Root!.Element(Ns + "Settings")!;
        Assert.Equal("4",     settings.Element(Ns + "Priority")?.Value);
        Assert.Equal("false", settings.Element(Ns + "DisallowStartIfOnBatteries")?.Value);
        Assert.Equal("false", settings.Element(Ns + "StopIfGoingOnBatteries")?.Value);
        Assert.Equal("PT0S",  settings.Element(Ns + "ExecutionTimeLimit")?.Value);   // no limit
    }

    [Fact]
    public void A_new_task_runs_at_normal_priority_on_battery_and_without_a_time_limit()
    {
        string xml = AutoStartService.TaskXml(@"C:\Games & Tools\StandbyAndTimer.exe", "S-1-5-21-1-2-3-1001");

        AssertRunsLikeAProgramStartedByHand(xml);
        var root = XDocument.Parse(xml).Root!;
        Assert.Equal(@"""C:\Games & Tools\StandbyAndTimer.exe""", root.Descendants(Ns + "Command").Single().Value);
        Assert.Equal("-hidden", root.Descendants(Ns + "Arguments").Single().Value);
        Assert.Equal("HighestAvailable", root.Descendants(Ns + "RunLevel").Single().Value);
        Assert.Equal("S-1-5-21-1-2-3-1001", root.Descendants(Ns + "UserId").Single().Value);
        Assert.Single(root.Descendants(Ns + "LogonTrigger"));
    }

    // Asks the real Task Scheduler (read only).
    [Fact]
    public void A_task_that_does_not_exist_is_off() =>
        Assert.False(AutoStartService.IsEnabled("StandbyAndTimer_Tests_NoSuchTask"));

    [Fact]
    public void An_older_task_gets_the_new_settings_and_keeps_the_rest()
    {
        string? upgraded = AutoStartService.Upgraded(SchtasksXml);

        Assert.NotNull(upgraded);
        AssertRunsLikeAProgramStartedByHand(upgraded);
        var before = XDocument.Parse(SchtasksXml).Root!;
        var after  = XDocument.Parse(upgraded).Root!;
        foreach (string part in new[] { "Principals", "Triggers", "Actions" })
            Assert.True(XNode.DeepEquals(before.Element(Ns + part), after.Element(Ns + part)), part);
        Assert.Equal("IgnoreNew", after.Descendants(Ns + "MultipleInstancesPolicy").Single().Value);
    }

    [Fact]
    public void An_upgraded_task_is_not_upgraded_again() =>
        Assert.Null(AutoStartService.Upgraded(AutoStartService.Upgraded(SchtasksXml)!));

    // The Task Scheduler window writes the priority out when it saves a task:
    // its settings are then the user's own choice.
    [Fact]
    public void A_task_the_user_edited_in_Windows_is_left_alone() =>
        Assert.Null(AutoStartService.Upgraded(SchtasksXml.Replace("</Settings>", "<Priority>7</Priority></Settings>")));

    [Fact]
    public void Windows_accepts_both_definitions()
    {
        // Checked by the Task Scheduler itself; "validate only" registers nothing.
        string user = System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value;
        string fresh = AutoStartService.TaskXml(@"C:\Games & Tools\StandbyAndTimer.exe", user);

        AutoStartService.Validate(fresh);
        AutoStartService.Validate(AutoStartService.Upgraded(SchtasksXml.Replace("S-1-5-21-1-2-3-1001", user))!);
        Assert.ThrowsAny<Exception>(() =>
            AutoStartService.Validate(fresh.Replace("<Priority>4</Priority>", "<Priority>99</Priority>")));
    }

    // The status line sends the user to the log, so the reason has to be there.
    [Fact]
    public async Task A_failed_schtasks_call_leaves_its_reason_in_the_log()
    {
        string noSuchTask = $"StandbyAndTimer.Tests.{Guid.NewGuid():N}";

        Assert.False(await AutoStartService.RunSchtasksAsync($"/query /tn \"{noSuchTask}\""));

        Assert.Contains(TestLogSetup.ReadLog().Split('\n'), l => l.Contains(noSuchTask) && l.Contains("exit code 1"));
    }

    [Theory]
    [InlineData("en-US", "details in the log")]
    [InlineData("tr-TR", "ayrıntı log'da")]
    public void The_failure_texts_name_no_tool_and_point_to_the_log(string culture, string pointer)
    {
        var s = WelcomeTextTests.Strings(culture);
        foreach (string key in new[] { "Str_Settings_AutoStartFailedOn", "Str_Settings_AutoStartFailedOff" })
        {
            Assert.DoesNotContain("schtasks", s[key]);
            Assert.EndsWith(pointer, s[key]);
        }
    }
}
