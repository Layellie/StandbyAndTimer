using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Text;
using System.Text.Json;
using StandbyAndTimer.Core.Interfaces;
using StandbyAndTimer.Core.Models;
using StandbyAndTimer.Services;

namespace StandbyAndTimer.Tests;

public class ControlProtocolTests
{
    private static ControlRequest? Parse(string line) => ControlProtocol.Parse(Encoding.UTF8.GetBytes(line));

    [Fact]
    public void Every_request_is_understood()
    {
        Assert.Equal(new ControlRequest(ControlCommand.Status, null), Parse("""{"cmd":"status"}"""));
        Assert.Equal(new ControlRequest(ControlCommand.Purge, null), Parse("""{"cmd":"purge"}"""));
        Assert.Equal(new ControlRequest(ControlCommand.Timer, true), Parse("""{"cmd":"timer","on":true}"""));
        Assert.Equal(new ControlRequest(ControlCommand.AutoPurge, false), Parse("""{"cmd":"autoPurge","on":false}"""));
        Assert.Equal(new ControlRequest(ControlCommand.GameMode, true), Parse("""{"on":true,"cmd":"gameMode"}"""));
    }

    [Theory]
    [InlineData("")]
    [InlineData("status")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"cmd":1}""")]
    [InlineData("""{"cmd":"Status"}""")]
    [InlineData("""{"cmd":"exit"}""")]
    [InlineData("""{"cmd":"timer"}""")]              // a switch without the wanted state
    [InlineData("""{"cmd":"timer","on":1}""")]
    [InlineData("""{"cmd":"timer","on":null}""")]
    [InlineData("""{"cmd":"purge","on":true}""")]
    [InlineData("""{"cmd":"status"} {"cmd":"purge"}""")]
    [InlineData("""{"cmd":"\ud800"}""")]
    [InlineData("""{"cmd":[[[[[[1]]]]]]}""")]
    public void Anything_else_is_refused(string line) => Assert.Null(Parse(line));
}

public class ControlPipeServerTests
{
    private static readonly ControlStatus Status = new("3.1.0", new ControlTimer(true, 0.5, "Locked"), true, false,
        ["Hades"], "Normal", null);

    private static string NewName() => "SatTest_" + Guid.NewGuid().ToString("N");

    private static ControlPipeServer Serve(string name, Func<ControlRequest, Task<ControlAnswer?>> handle, int timeoutMs = 2000)
    {
        var server = new ControlPipeServer(name, handle) { ClientTimeout = TimeSpan.FromMilliseconds(timeoutMs) };
        Assert.True(server.Start());
        return server;
    }

    private static async Task<JsonElement> AskAsync(string name, string request)
    {
        await using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(5000);
        await client.WriteAsync(Encoding.UTF8.GetBytes(request));
        using var reader = new StreamReader(client);
        string? line = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
        using var doc = JsonDocument.Parse(line!);
        return doc.RootElement.Clone();
    }

    [Fact]
    public async Task Clients_are_answered_one_after_another()
    {
        string name = NewName();
        var seen = new List<ControlRequest>();
        using var server = Serve(name, r => { seen.Add(r); return Task.FromResult<ControlAnswer?>(new(Status)); });

        var first = await AskAsync(name, "{\"cmd\":\"status\"}\n");
        await AskAsync(name, "{\"cmd\":\"timer\",\"on\":false}\n");

        Assert.True(first.GetProperty("ok").GetBoolean());
        Assert.Equal(1, first.GetProperty("schema").GetInt32());
        Assert.False(first.TryGetProperty("error", out _));
        var status = first.GetProperty("status");
        Assert.Equal(0.5, status.GetProperty("timer").GetProperty("ms").GetDouble());
        Assert.Equal("Hades", status.GetProperty("runningGames")[0].GetString());
        Assert.Equal([new(ControlCommand.Status, null), new(ControlCommand.Timer, false)], seen.Select(r => r with { FromAdmin = false }));
    }

    [Fact]
    public async Task Bad_and_too_long_requests_never_reach_the_app()
    {
        string name = NewName();
        int handled = 0;
        using var server = Serve(name, _ => { handled++; return Task.FromResult<ControlAnswer?>(new(Status)); });

        var bad  = await AskAsync(name, "{\"cmd\":\"format\"}\n");
        var huge = await AskAsync(name, new string(' ', ControlProtocol.MaxRequestBytes + 1));

        Assert.Equal("bad_request", bad.GetProperty("error").GetString());
        Assert.Equal("bad_request", huge.GetProperty("error").GetString());
        Assert.Equal(0, handled);
    }

    [Fact]
    public async Task A_failing_command_is_reported_and_the_next_one_works()
    {
        string name = NewName();
        int call = 0;
        using var server = Serve(name, _ => ++call switch
        {
            1 => throw new InvalidOperationException("test"),
            2 => Task.FromResult<ControlAnswer?>(null),
            _ => Task.FromResult<ControlAnswer?>(new(Status)),
        });

        Assert.Equal("failed", (await AskAsync(name, "{\"cmd\":\"purge\"}\n")).GetProperty("error").GetString());
        Assert.Equal("failed", (await AskAsync(name, "{\"cmd\":\"purge\"}\n")).GetProperty("error").GetString());
        Assert.True((await AskAsync(name, "{\"cmd\":\"status\"}\n")).GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task A_silent_client_does_not_keep_the_others_out()
    {
        string name = NewName();
        using var server = Serve(name, _ => Task.FromResult<ControlAnswer?>(new(Status)), timeoutMs: 200);
        await using var silent = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await silent.ConnectAsync(5000);

        Assert.True((await AskAsync(name, "{\"cmd\":\"status\"}\n")).GetProperty("ok").GetBoolean());
    }

    [Fact]
    public void A_name_already_taken_is_reported_not_thrown()
    {
        string name = NewName();
        using var other = new NamedPipeServerStream(name, PipeDirection.InOut, 2);
        using var server = new ControlPipeServer(name, _ => Task.FromResult<ControlAnswer?>(new(Status)));

        Assert.False(server.Start());
    }

    [Fact]
    public void Stopping_does_not_wait_for_a_client()
    {
        var server = Serve(NewName(), _ => Task.FromResult<ControlAnswer?>(new(Status)));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        server.Dispose();
        Assert.True(clock.ElapsedMilliseconds < 900, $"{clock.ElapsedMilliseconds} ms");
    }
}

public class ControlRequestTests
{
    // Only PurgeAsync's answer matters here.
    public class PurgeProxy : DispatchProxy
    {
        public bool Works = true;
        public int Purges;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name != nameof(IStandbyPurgeService.PurgeAsync))
                return method.ReturnType == typeof(bool) ? false : null;
            Purges++;
            return Task.FromResult(Works);
        }
    }

    private static async Task<ControlStatus?> Ask(Harness h, ControlCommand command, bool? on = null) =>
        (await h.Main.HandleControlAsync(new ControlRequest(command, on)))?.Status;

    [Fact]
    public async Task The_timer_goes_to_the_wanted_state_and_stays_there()
    {
        var h = new Harness();

        Assert.True((await Ask(h, ControlCommand.Timer, true))!.Timer.Active);
        Assert.True((await Ask(h, ControlCommand.Timer, true))!.Timer.Active);
        Assert.Equal(1, h.Timer.Activations);

        var off = (await Ask(h, ControlCommand.Timer, false))!.Timer;
        Assert.False(off.Active);
        Assert.Equal(15.625, off.Ms);
    }

    [Fact]
    public async Task Switching_off_a_paused_timer_keeps_it_off()
    {
        var h = new Harness();
        h.Settings.TimerIdleOffEnabled = true;
        await Ask(h, ControlCommand.Timer, true);
        await h.Main.ApplyIdleStateAsync(TimeSpan.FromHours(1), anyGameRunning: false);
        Assert.False(h.Timer.IsActive);

        await Ask(h, ControlCommand.Timer, false);
        await h.Main.ApplyIdleStateAsync(TimeSpan.Zero, anyGameRunning: false);

        Assert.False(h.Timer.IsActive);
    }

    [Fact]
    public async Task The_switches_are_set_not_flipped()
    {
        var h = new Harness();

        Assert.True((await Ask(h, ControlCommand.AutoPurge, true))!.AutoPurge);
        Assert.True((await Ask(h, ControlCommand.AutoPurge, true))!.AutoPurge);
        Assert.True((await Ask(h, ControlCommand.GameMode, true))!.GameMode);
        Assert.True((await Ask(h, ControlCommand.GameMode, true))!.GameMode);
        Assert.False((await Ask(h, ControlCommand.GameMode, false))!.GameMode);
        Assert.True(h.Main.AutoPurgeEnabled);
    }

    [Fact]
    public async Task A_purge_Windows_refuses_is_an_error()
    {
        var purge = DispatchProxy.Create<IStandbyPurgeService, PurgeProxy>();
        var h = new Harness(purge: purge);

        Assert.NotNull(await Ask(h, ControlCommand.Purge));
        ((PurgeProxy)(object)purge).Works = false;
        Assert.Null(await Ask(h, ControlCommand.Purge));
        Assert.Equal(2, ((PurgeProxy)(object)purge).Purges);
    }

    [Fact]
    public async Task Asking_for_the_state_changes_nothing()
    {
        var h = new Harness();
        int saved = h.Store.Saved.Count;

        var status = await Ask(h, ControlCommand.Status);

        Assert.Equal("Normal", status!.PurgeKind);
        Assert.Equal(0, h.Timer.Activations);
        Assert.Equal(saved, h.Store.Saved.Count);
    }
}
