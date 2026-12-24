using System.IO;
using StandbyAndTimer.Services;

namespace StandbyAndTimer.Tests;

/// <summary>
/// SCAN has to list the exe that runs while the game is played. On a real PC
/// it chose the console tool of Counter-Strike 2 and the link handler of
/// Aimlabs, because they are the bigger files.
/// </summary>
public sealed class ScanPicksTheGameTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("sat-scan-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Exe(int size, params string[] path)
    {
        string p = Path.Combine([_dir, .. path]);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, new byte[size]);
        return p;
    }

    [Theory]
    [InlineData("vconsole2.exe")]   // the real one
    [InlineData("sometool.exe")]    // any other bigger program: the initials decide
    public void The_initials_of_the_game_beat_a_bigger_tool(string tool)
    {
        const string folder = "Counter-Strike Global Offensive";
        string cs2 = Exe(3000, folder, "game", "bin", "win64", "cs2.exe");
        Exe(5000, folder, "game", "bin", "win64", tool);

        Assert.Equal(cs2, InstalledGamesScanner.FindBestExecutable(Path.Combine(_dir, folder), "Counter-Strike 2", folder));
    }

    // Half-Life: Alyx: neither name nor initials match hlvr.exe.
    [Fact]
    public void The_Source_2_console_is_never_the_game()
    {
        string game = Exe(3000, "Half-Life Alyx", "game", "bin", "win64", "hlvr.exe");
        Exe(5000, "Half-Life Alyx", "game", "bin", "win64", "vconsole2.exe");

        Assert.Equal(game, InstalledGamesScanner.FindBestExecutable(Path.Combine(_dir, "Half-Life Alyx"), "Half-Life: Alyx", "Half-Life Alyx"));
    }

    // Unity: "Name.exe" next to the folder "Name_Data".
    [Fact]
    public void A_Unity_game_is_the_exe_next_to_its_data_folder()
    {
        string game = Exe(700, "Aim Lab", "AimLab_tb.exe");
        Exe(24_000, "Aim Lab", "AimLab_tb_Data", "StreamingAssets", "DeepLinking", "AimLabLinksHandler.exe");

        Assert.Equal(game, InstalledGamesScanner.FindBestExecutable(Path.Combine(_dir, "Aim Lab"), "Aimlabs", "Aim Lab"));
    }

    private string? EpicPick(string launchExecutable)
    {
        string item = Path.Combine(_dir, "a.item");
        File.WriteAllText(item, System.Text.Json.JsonSerializer.Serialize(
            new { DisplayName = "My Game", InstallLocation = Path.Combine(_dir, "MyGame"), LaunchExecutable = launchExecutable }));
        return InstalledGamesScanner.TryReadEpicManifest(item)?.ExecutablePath;
    }

    // Unreal: the exe Epic starts only starts the real one and is gone or idle while the game runs.
    [Theory]
    [InlineData("MyGame.exe")]
    [InlineData("MyGame/Binaries/Win64/MyGameLauncher.exe")]
    public void Epic_lists_the_Shipping_exe_not_the_one_that_starts_it(string starter)
    {
        Exe(300, ["MyGame", .. starter.Split('/')]);
        string game = Exe(3000, "MyGame", "MyGame", "Binaries", "Win64", "MyGame-Win64-Shipping.exe");

        Assert.Equal(game, EpicPick(starter));
    }

    [Fact]
    public void Epic_keeps_its_own_exe_when_there_is_no_Shipping_one()
    {
        string game = Exe(300, "MyGame", "bin", "play.exe");
        Exe(9000, "MyGame", "editor.exe");

        Assert.Equal(game, EpicPick("bin/play.exe"));
    }

    // Lists filled by an older version hold the wrong exe: the one seen
    // fullscreen has to get in, or the game is never boosted.
    [Fact]
    public void The_game_seen_fullscreen_is_added_next_to_another_exe_of_its_folder()
    {
        string bin  = Path.Combine("steamapps", "common", "Counter-Strike Global Offensive", "game", "bin", "win64");
        string tool = Exe(5, bin, "vconsole2.exe"), cs2 = Exe(3, bin, "cs2.exe");
        var h = new Harness();
        h.Main.AddGameFromPath(tool);

        h.Main.AutoAddDetectedGame(cs2);
        h.Main.AutoAddDetectedGame(cs2);

        Assert.Equal([tool, cs2], h.Main.Games.Select(g => g.ExecutablePath));
        Assert.True(h.Main.Games[1].AutoAdded);
    }

    // The listed exe runs, so it is the right one: a second program of the
    // same folder that fills the screen is not another game (3.0.3).
    [Fact]
    public void Nothing_is_added_while_the_listed_exe_of_that_folder_runs()
    {
        string root = Path.Combine("steamapps", "common", "Game");
        var h = new Harness();
        h.Main.AddGameFromPath(Exe(5, root, "Game.exe"));
        h.Main.Games[0].IsRunning = true;

        h.Main.AutoAddDetectedGame(Exe(5, root, "MapEditor.exe"));

        Assert.Single(h.Main.Games);
    }

    // Rainbow Six: listed in the game's folder, running from its multiexe folder.
    [Fact]
    public void The_same_exe_name_elsewhere_in_the_folder_is_not_added_twice()
    {
        string root = Path.Combine("steamapps", "common", "Siege");
        var h = new Harness();
        h.Main.AddGameFromPath(Exe(5, root, "RainbowSix.exe"));

        h.Main.AutoAddDetectedGame(Exe(5, root, "multiexe", "RainbowSix.exe"));

        Assert.Single(h.Main.Games);
    }

    [Fact]
    public void A_dismissed_game_folder_stays_dismissed()
    {
        string root = Path.Combine("steamapps", "common", "NotAGame");
        var h = new Harness();
        h.Main.AutoAddDetectedGame(Exe(5, root, "app.exe"));
        h.Main.SelectedGame = h.Main.Games[0];
        h.Main.RemoveGameCommand.Execute(null);

        h.Main.AutoAddDetectedGame(Exe(5, root, "helper2.exe"));

        Assert.Empty(h.Main.Games);
    }
}
