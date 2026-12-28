using System.IO;
using System.Security.Principal;
using System.Text;
using StandbyAndTimer.Core.Interfaces;
using StandbyAndTimer.Core.Models;
using StandbyAndTimer.Services;
using StandbyAndTimer.Services.Maintenance;
using StandbyAndTimer.Tests.Maintenance;
using StandbyAndTimer.ViewModels;

namespace StandbyAndTimer.Tests;

public class ControlPagesTests
{
    private const string Exe = @"C:\Games\Hades\Hades.exe", Exe2 = @"C:\Games\Celeste\Celeste.exe";

    private static Harness WithGames()
    {
        var h = new Harness();
        h.Main.Games.Add(new GameEntry { DisplayName = "Hades", ExecutablePath = Exe });
        h.Main.Games.Add(new GameEntry { DisplayName = "Celeste", ExecutablePath = Exe2 });
        return h;
    }

    private static ControlPage Show(Harness h, string page, bool admin = false) => h.Main.ShowControlPage(page, admin);

    private static async Task<ControlPage> Act(Harness h, string page, string item, string? value = null, bool admin = false) =>
        (await h.Main.HandleControlAsync(new ControlRequest(ControlCommand.Act, null, page, item, value) { FromAdmin = admin }))!.Page!;

    private static ControlRow Row(ControlPage page, string id) => page.Sections.SelectMany(s => s.Rows).Single(r => r.Id == id);
    private static bool Has(ControlPage page, string id) => page.Sections.SelectMany(s => s.Rows).Any(r => r.Id == id);

    // ── Every page ──────────────────────────────────────────────────────────

    [Fact]
    public void Every_page_has_rows_a_client_can_draw_and_ids_that_fit_a_request()
    {
        var h = WithGames();
        h.Main.ScanInstalledGames = _ => Task.FromResult<IReadOnlyList<InstalledGameCandidate>>([]);
        h.Main.ListOpenPrograms   = _ => Task.FromResult<IReadOnlyList<InstalledGameCandidate>>([]);
        var todo = new Queue<string>(Show(h, "memory").Tabs.Select(t => t.Id));
        var seen = new HashSet<string>();
        while (todo.TryDequeue(out var id))
        {
            if (!seen.Add(id)) continue;
            var page = Show(h, id);
            Assert.Equal(id, page.Id);
            Assert.NotEmpty(page.Sections);
            var rows = page.Sections.SelectMany(s => s.Rows).ToList();
            Assert.Equal(rows.Count, rows.Select(r => r.Id).Distinct().Count());
            foreach (var r in rows)
            {
                Assert.InRange(r.Id.Length, 1, ControlProtocol.MaxIdLength);
                Assert.False(string.IsNullOrEmpty(r.Label), r.Id);
                switch (r.Kind)
                {
                    case ControlRowKind.Choice: Assert.True(r.Accepts(r.Value), $"{id}/{r.Id}={r.Value}"); break;
                    case ControlRowKind.Number: Assert.True(r.Min < r.Max); break;
                    case ControlRowKind.Button: Assert.False(string.IsNullOrEmpty(r.Button)); break;
                    case ControlRowKind.Link:   todo.Enqueue(r.Target!); break;
                }
                Assert.Equal(r.Kind is not (ControlRowKind.Link or ControlRowKind.Info), r.Run is not null);
            }
        }
        Assert.Contains("downloads", seen);
        Assert.Contains("purgeHistory", seen);
        Assert.Contains("cleanHistory", seen);
        Assert.Equal(2, seen.Count(s => s.StartsWith("game:")));
    }

    [Fact]
    public void An_unknown_page_becomes_the_first_one() => Assert.Equal("memory", Show(new Harness(), "nope").Id);

    [Fact]
    public void No_path_leaves_the_app()
    {
        var h = WithGames();
        var games = Show(h, "games");
        string link = games.Sections.SelectMany(s => s.Rows).First(r => r.Label == "Hades").Target!;
        foreach (var page in new[] { games, Show(h, link) })
            Assert.DoesNotContain("Games\\\\", Encoding.UTF8.GetString(ControlProtocol.Success(new ControlAnswer(null, page))));
    }

    // ── What a row takes ────────────────────────────────────────────────────

    [Theory]
    [InlineData("kind", "Shred")]
    [InlineData("kind", null)]
    [InlineData("auto", "1")]
    [InlineData("standbyLimit", "-1")]
    [InlineData("standbyLimit", "1048577")]
    [InlineData("standbyLimit", " 5")]
    [InlineData("standbyLimit", "99999999999")]
    [InlineData("idleMinutes", "9")]          // switched off while "only when idle" is off
    [InlineData("recommended", "true")]       // a button takes no value
    [InlineData("purgeHistory", null)]        // a link is not pressed
    [InlineData("nope", null)]
    public async Task A_value_the_row_does_not_offer_changes_nothing(string item, string? value)
    {
        var h = new Harness();
        int saved = h.Store.Saved.Count;
        int limit = h.Main.StandbyThresholdInput;

        await Act(h, "memory", item, value);

        Assert.Equal(saved, h.Store.Saved.Count);
        Assert.Equal(limit, h.Main.StandbyThresholdInput);
        Assert.False(h.Main.AutoPurgeEnabled);
    }

    [Theory]
    [InlineData("a\nb", false)]
    [InlineData("Ölü Hücreler", true)]
    [InlineData("", true)]
    public void A_name_is_one_line(string text, bool ok) =>
        Assert.Equal(ok, new ControlRow("name", ControlRowKind.Text, "x").Accepts(text));

    // ── Memory and timer ────────────────────────────────────────────────────

    [Fact]
    public async Task Memory_settings_are_changed_and_shown_back()
    {
        var h = new Harness();

        Assert.Equal("Deep", Row(await Act(h, "memory", "kind", "Deep"), "kind").Value);
        Assert.True(h.Main.DeepPurge);
        await Act(h, "memory", "kind", "Light");
        Assert.True(h.Main.LightPurge);
        Assert.False(h.Main.DeepPurge);

        await Act(h, "memory", "auto", "true");
        await Act(h, "memory", "auto", "true");
        Assert.True(h.Main.AutoPurgeEnabled);

        await Act(h, "memory", "standbyLimit", "2048");
        Assert.Equal(2048, h.Main.StandbyLimitMb);
        var percent = await Act(h, "memory", "unit", "%");
        Assert.Equal(100, Row(percent, "standbyLimit").Max);
        await Act(h, "memory", "freeLimit", "30");
        Assert.Equal(30, h.Main.FreeLimitPercent);

        var idle = await Act(h, "memory", "idleOnly", "true");
        Assert.True(Row(idle, "idleMinutes").Enabled);
        await Act(h, "memory", "idleMinutes", "9");
        Assert.Equal(9, h.Main.IdleThresholdMinutes);
        Assert.Equal("false", Row(await Act(h, "memory", "onlyInGames", "true"), "idleOnly").Value);
    }

    [Fact]
    public async Task Timer_settings_are_changed_and_shown_back()
    {
        var h = new Harness();

        Assert.Equal("true", Row(await Act(h, "timer", "timer", "true"), "timer").Value);
        Assert.Equal(1, h.Timer.Activations);
        await Act(h, "timer", "target", "1.0");
        Assert.Equal(10_000u, h.Timer.TargetUnits);

        await Act(h, "timer", "lock", "InGame");
        Assert.Equal(TimerLockMode.InGame, h.Main.TimerLock);
        await Act(h, "timer", "lock", "Unlocked");
        Assert.Equal(TimerLockMode.Unlocked, h.Main.TimerLock);

        Assert.False(Has(Show(h, "timer"), "idleOffMinutes"));
        string custom = SettingsViewModel.IdleOffCustom.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(Has(await Act(h, "timer", "idleOff", custom), "idleOffMinutes"));
        await Act(h, "timer", "idleOffMinutes", "42");
        Assert.Equal(42, h.Settings.TimerIdleOffMinutes);
    }

    // ── Games ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_games_rules_are_changed_for_that_game_only()
    {
        var h = WithGames();
        var game = h.Main.Games[0];
        string page = Show(h, "games").Sections.SelectMany(s => s.Rows).First(r => r.Label == "Hades").Target!;

        await Act(h, page, "priority", "Unchanged");
        await Act(h, page, "timer", "false");
        await Act(h, page, "autoPurge", "false");
        await Act(h, page, "purgeOnce", "Both");
        Assert.Equal((GamePriority.Unchanged, false, false, true, true),
            (game.Priority, game.TimerInGame, game.AllowAutoPurge, game.PurgeOnStart, game.PurgeOnExit));
        Assert.False(h.Main.Games[1].HasCustomRules);

        Assert.Equal("Ölü", (await Act(h, page, "name", " Ölü ")).Title);
        await Act(h, page, "resetName");
        Assert.Equal(game.DefaultDisplayName, game.DisplayName);

        await Act(h, page, "down");
        Assert.Same(game, h.Main.Games[1]);
    }

    [Fact]
    public async Task A_removed_game_leads_back_to_the_list_with_undo()
    {
        var h = WithGames();
        string page = Show(h, "games").Sections.SelectMany(s => s.Rows).First(r => r.Label == "Hades").Target!;

        var list = await Act(h, page, "remove");

        Assert.Equal("games", list.Id);
        Assert.Single(h.Main.Games);
        Assert.Equal("games", Show(h, page).Id);   // its own page is gone
        await Act(h, "games", "undo");
        Assert.Equal(2, h.Main.Games.Count);
    }

    [Fact]
    public async Task Open_programs_are_ticked_and_added()
    {
        var h = new Harness();
        string exe = Environment.ProcessPath!;
        h.Main.ListOpenPrograms = _ => Task.FromResult<IReadOnlyList<InstalledGameCandidate>>([new("Test", exe, "")]);

        var picker = Show(h, "openPrograms");
        Assert.False(Row(picker, "add").Enabled);
        string item = picker.Sections[0].Rows.Single(r => r.Label == "Test").Id;
        Assert.True(Row(await Act(h, "openPrograms", item, "true"), "add").Enabled);
        var after = await Act(h, "openPrograms", "add");

        Assert.Equal("games", after.Id);
        Assert.Equal(exe, Assert.Single(h.Main.Games).ExecutablePath);
    }

    [Fact]
    public async Task File_dialogs_open_after_the_answer()
    {
        var h = new Harness();
        var later = new List<Action>();
        h.Main.RunAfterAnswer = later.Add;

        await Act(h, "games", "addFile");
        await Act(h, "app", "export");
        await Act(h, "app", "import");

        Assert.Equal(3, later.Count);
    }

    // ── Rights ──────────────────────────────────────────────────────────────

    private static (Harness h, FakeTarget target, FakeTools tools) WithTarget(string id)
    {
        var target = new FakeTarget(id, new CleanupScan(true, 100L * 1024 * 1024, 10));
        var tools = new FakeTools();
        var maintenance = new MaintenanceViewModel([target], new InMemoryCleanupStatsStore(), NullProxy.Of<ISystemInfoService>(),
            tools, NullProxy.Of<IDownloadsService>(), new FakeLocalization());
        return (new Harness(maintenance: maintenance), target, tools);
    }

    [Fact]
    public async Task Cleaning_and_Windows_tools_need_an_administrator()
    {
        var (h, target, tools) = WithTarget(CleanupTargetIds.AutoSafe.First());
        Show(h, "maintenance");
        await Act(h, "maintenance", "clean." + target.Id, "true");

        var page = await Act(h, "maintenance", "cleanSelected");
        await Act(h, "maintenance", "tool.RepairSystemFiles");
        await Act(h, "maintenance", "autoClean", "true");
        Assert.True(Row(page, "cleanSelected").Admin);
        Assert.False(Row(page, "cleanSelected").Enabled);
        Assert.Equal(0, target.Cleaned);
        Assert.Empty(tools.Launched);
        Assert.False(h.Main.Maintenance.AutoCleanEnabled);

        Assert.False(Row(Show(h, "maintenance", admin: true), "cleanSelected").Admin);
        await Act(h, "maintenance", "cleanSelected", admin: true);
        await Act(h, "maintenance", "tool.RepairSystemFiles", admin: true);
        Assert.Equal(1, target.Cleaned);
        Assert.Equal([SystemTool.RepairSystemFiles], tools.Launched);
    }

    [Fact]
    public void Whatever_reaches_beyond_the_app_is_marked()
    {
        var h = new Harness();
        Assert.True(Row(Show(h, "timer"), "global").Admin);
        Assert.True(Row(Show(h, "app"), "autoStart").Admin);
        Assert.True(Row(Show(h, "maintenance"), "tool.VirtualMemory").Admin);
        Assert.False(Row(Show(h, "app"), "notifyPurge").Admin);
    }

    [Fact]
    public async Task What_cannot_be_brought_back_is_asked_first()
    {
        var (h, target, _) = WithTarget(CleanupTargetIds.AutoReview.First());
        Show(h, "maintenance");
        Assert.Null(Row(Show(h, "maintenance"), "cleanSelected").Confirm);
        Assert.NotNull(Row(await Act(h, "maintenance", "clean." + target.Id, "true"), "cleanSelected").Confirm);
        Assert.NotNull(Row(Show(h, "app"), "resetDefaults").Confirm);
        Assert.NotNull(Row(Show(h, "purgeHistory"), "reset").Confirm);
    }

    // Ticks from an hour ago must not wait for one press on "move".
    [Fact]
    public async Task A_page_left_alone_starts_over()
    {
        var h = new Harness();
        h.Main.ListOpenPrograms = _ => Task.FromResult<IReadOnlyList<InstalledGameCandidate>>([new("Test", Environment.ProcessPath!, "")]);
        string item = Show(h, "openPrograms").Sections[0].Rows[0].Id;
        await Act(h, "openPrograms", item, "true");
        Assert.Equal("true", Row(Show(h, "openPrograms"), item).Value);

        h.NowMs += MainViewModel.ControlPageKeptMs + 1;

        Assert.Equal("false", Row(Show(h, "openPrograms"), item).Value);
    }

    // ── The app page ────────────────────────────────────────────────────────

    [Fact]
    public async Task A_refused_hotkey_says_why_and_the_old_ones_work_again()
    {
        var h = new Harness();
        var calls = new List<string>();
        h.Settings.RegisterHotkey   = (id, text) => { calls.Add($"reg {id}={text}"); return true; };
        h.Settings.UnregisterHotkey = id => calls.Add($"unreg {id}");
        string old = h.Settings.PurgeHotkeyText;

        var page = await Act(h, "app", "hotkey.purge", "P");

        Assert.Equal(old, Row(page, "hotkey.purge").Value);
        Assert.Contains(page.Sections, s => !string.IsNullOrEmpty(s.Note) && s.Rows.Any(r => r.Id == "hotkey.purge"));
        Assert.Equal(3, calls.Count(c => c.StartsWith("reg ")));
        Assert.False(h.Settings.IsRecordingPurge);

        Assert.Equal("Ctrl+Alt+M", Row(await Act(h, "app", "hotkey.purge", "Ctrl+Alt+M"), "hotkey.purge").Value);
    }

    [Fact]
    public async Task App_settings_are_changed()
    {
        var h = new Harness();
        bool was = h.Settings.NotifyOnPurge;

        await Act(h, "app", "notifyPurge", was ? "false" : "true");
        await Act(h, "app", "language", "Turkish");

        Assert.Equal(!was, h.Settings.NotifyOnPurge);
        Assert.Equal(Language.Turkish, h.Settings.SelectedLanguage);
    }
}

public class ControlPageRequestTests
{
    private static ControlRequest? Parse(string line) => ControlProtocol.Parse(Encoding.UTF8.GetBytes(line));

    [Fact]
    public void Page_requests_are_understood()
    {
        Assert.Equal(new ControlRequest(ControlCommand.Page, null, "timer"), Parse("""{"cmd":"page","page":"timer"}"""));
        Assert.Equal(new ControlRequest(ControlCommand.Act, null, "timer", "verify"),
            Parse("""{"cmd":"act","page":"timer","item":"verify"}"""));
        Assert.Equal(new ControlRequest(ControlCommand.Act, null, "game:1", "name", "Ölü"),
            Parse("""{"cmd":"act","page":"game:1","item":"name","value":"Ölü"}"""));
    }

    [Theory]
    [InlineData("""{"cmd":"page"}""")]
    [InlineData("""{"cmd":"page","page":1}""")]
    [InlineData("""{"cmd":"page","page":"timer","item":"x"}""")]
    [InlineData("""{"cmd":"page","page":"timer","on":true}""")]
    [InlineData("""{"cmd":"act","page":"timer"}""")]
    [InlineData("""{"cmd":"act","page":"timer","item":"x","value":true}""")]
    [InlineData("""{"cmd":"status","page":"timer"}""")]
    public void Others_are_refused(string line) => Assert.Null(Parse(line));

    [Fact]
    public void Too_long_texts_are_refused()
    {
        string Long(int n) => new('a', n);
        Assert.Null(Parse($$"""{"cmd":"page","page":"{{Long(ControlProtocol.MaxIdLength + 1)}}"}"""));
        Assert.Null(Parse($$"""{"cmd":"act","page":"a","item":"b","value":"{{Long(ControlProtocol.MaxValueLength + 1)}}"}"""));
        Assert.NotNull(Parse($$"""{"cmd":"act","page":"a","item":"b","value":"{{Long(ControlProtocol.MaxValueLength)}}"}"""));
    }

    [Fact]
    public void Nobody_can_claim_to_be_an_administrator() =>
        Assert.False(Parse("""{"cmd":"page","page":"timer","fromAdmin":true}""")!.FromAdmin);

    // This process is its own client here, so the answer is what Windows says of it.
    [Fact]
    public async Task The_clients_rights_are_asked_of_Windows()
    {
        using var me = WindowsIdentity.GetCurrent();
        bool admin = new WindowsPrincipal(me).IsInRole(WindowsBuiltInRole.Administrator);
        string name = "SatTest_" + Guid.NewGuid().ToString("N");
        ControlRequest? seen = null;
        using var server = new ControlPipeServer(name, r => { seen = r; return Task.FromResult<ControlAnswer?>(null); });
        Assert.True(server.Start());

        // As the panel connects: the server may look at who it is, not act as it.
        await using var client = new System.IO.Pipes.NamedPipeClientStream(".", name, System.IO.Pipes.PipeDirection.InOut,
            System.IO.Pipes.PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        await client.ConnectAsync(5000);
        await client.WriteAsync("{\"cmd\":\"page\",\"page\":\"timer\"}\n"u8.ToArray());
        using var reader = new StreamReader(client);
        await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(admin, seen!.FromAdmin);
    }
}
