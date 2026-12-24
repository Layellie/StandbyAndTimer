using System.IO;
using StandbyAndTimer.Core.Models;
using StandbyAndTimer.Services;
using StandbyAndTimer.ViewModels;

namespace StandbyAndTimer.Tests;

/// <summary>
/// ADD lists the programs that are open right now, so nobody has to know
/// where a game's .exe is, and games detection and SCAN miss (windowed, other
/// stores) get in with one tick.
/// </summary>
public sealed class OpenProgramsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("sat-open-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Exe(params string[] path)
    {
        string p = Path.Combine([_dir, .. path]);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, [1]);
        return p;
    }

    // ── Which windows are offered ─────────────────────────────────────────

    [Fact]
    public void Each_program_is_offered_once_in_the_order_of_its_windows()
    {
        var found = OpenPrograms.Pick(
        [
            (@"D:\Games\Hades\Hades.exe", "Hades"),
            (@"C:\Tools\Editor.exe", "notes.txt"),
            (@"d:\games\hades\hades.exe", "Hades console"),
        ], windowsDirectory: @"C:\Windows");

        Assert.Equal(["Hades", "notes.txt"], found.Select(c => c.Name));
        Assert.Equal(@"D:\Games\Hades\Hades.exe", found[0].ExecutablePath);
        Assert.Equal("Hades.exe", found[0].Source);
    }

    [Theory]
    [InlineData(null, "a protected process does not tell its path")]
    [InlineData(@"C:\Windows\ImmersiveControlPanel\SystemSettings.exe", "Settings")]
    [InlineData(@"C:\Program Files\Google\Chrome\Application\chrome.exe", "a browser")]
    [InlineData(@"C:\Program Files\StandbyAndTimer\StandbyAndTimer.exe", "this app")]
    [InlineData(@"D:\Games\X\X.exe", "   ")]
    public void Windows_itself_and_programs_that_are_no_games_are_left_out(string? path, string title) =>
        Assert.Empty(OpenPrograms.Pick([(path, title)], @"C:\Windows"));

    [Fact]
    public async Task Asking_the_real_desktop_works_and_never_offers_Windows()
    {
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\";

        var found = await OpenPrograms.ListAsync(CancellationToken.None);

        Assert.All(found, c => Assert.True(File.Exists(c.ExecutablePath), c.ExecutablePath));
        Assert.DoesNotContain(found, c => c.ExecutablePath.StartsWith(windows, StringComparison.OrdinalIgnoreCase));
    }

    // ── The dialog ────────────────────────────────────────────────────────

    private static async Task<InstalledGamesViewModel> OpenDialog(Harness h, params (string Title, string Path)[] open)
    {
        h.Main.ListOpenPrograms = _ => Task.FromResult<IReadOnlyList<InstalledGameCandidate>>(
            [.. open.Select(o => new InstalledGameCandidate(o.Title, o.Path, Path.GetFileName(o.Path)))]);
        await h.Main.OpenAddGameCommand.ExecuteAsync(null);
        return h.Main.InstalledGamesDialog!;
    }

    [Fact]
    public async Task Nothing_is_ticked_and_the_ticked_program_is_added_under_its_exe_name()
    {
        var h = new Harness();
        string game = Exe("Hades", "Hades.exe"), other = Exe("Editor.exe");
        var dialog = await OpenDialog(h, ("Hades - 144 FPS", game), ("notes.txt", other));

        Assert.True(dialog.IsOpenPrograms);
        Assert.Equal("Str_Open_Title", dialog.Title);
        Assert.All(dialog.Items, i => Assert.False(i.IsChecked));
        Assert.False(dialog.AddSelectedCommand.CanExecute(null));

        dialog.Items[0].IsChecked = true;
        dialog.AddSelectedCommand.Execute(null);

        var added = Assert.Single(h.Main.Games);
        Assert.Equal(game, added.ExecutablePath);
        Assert.Equal("Hades", added.DisplayName);
        Assert.False(added.AutoAdded);
        Assert.Null(h.Main.InstalledGamesDialog);
        Assert.Contains(h.LastSaved.Games, g => g.ExecutablePath == game);
        Assert.Equal("Str_Status_GameAdded", h.Main.StatusMessage);
    }

    [Fact]
    public async Task A_listed_game_is_not_offered_again()
    {
        var h = new Harness();
        string game = Exe("Hades", "Hades.exe");
        h.Main.AddGameFromPath(game);

        var dialog = await OpenDialog(h, ("Hades", game));

        Assert.Empty(dialog.Items);
        Assert.Equal("Str_Open_Empty", dialog.Message);
    }

    // The list may hold the wrong exe of a game (a launcher): the open one still gets in.
    [Fact]
    public async Task The_open_exe_gets_in_next_to_another_one_of_the_same_folder()
    {
        var h = new Harness();
        string launcher = Exe("steamapps", "common", "Game", "Launcher2.exe"), game = Exe("steamapps", "common", "Game", "bin", "Game.exe");
        h.Main.AddGameFromPath(launcher);
        h.Main.Games[0].IsRunning = true;   // both are open

        var dialog = await OpenDialog(h, ("Game", game));
        Assert.Single(dialog.Items).IsChecked = true;
        dialog.AddSelectedCommand.Execute(null);

        Assert.Equal([launcher, game], h.Main.Games.Select(g => g.ExecutablePath));
    }

    [Fact]
    public async Task Adding_a_dismissed_program_by_hand_clears_the_dismissal()
    {
        var h = new Harness();
        string game = Exe("Hades", "Hades.exe");
        h.Main.AutoAddDetectedGame(game);
        h.Main.SelectedGame = h.Main.Games[0];
        h.Main.RemoveGameCommand.Execute(null);

        var dialog = await OpenDialog(h, ("Hades", game));
        dialog.Items[0].IsChecked = true;
        dialog.AddSelectedCommand.Execute(null);

        Assert.Single(h.Main.Games);
        Assert.Empty(h.LastSaved.IgnoredGamePaths!);
    }

    [Fact]
    public async Task Scan_keeps_its_own_texts_and_its_ticks()
    {
        var h = new Harness();
        h.Main.ScanInstalledGames = _ => Task.FromResult<IReadOnlyList<InstalledGameCandidate>>([new("Hades", Exe("Hades.exe"), "Steam")]);

        await h.Main.OpenInstalledGamesCommand.ExecuteAsync(null);

        var dialog = h.Main.InstalledGamesDialog!;
        Assert.False(dialog.IsOpenPrograms);
        Assert.Equal("Str_Scan_Title", dialog.Title);
        Assert.True(Assert.Single(dialog.Items).IsChecked);
    }

    // Added by detection because the listed exe of that folder is not the one
    // that runs: the next start must not throw it out again.
    [Fact]
    public async Task An_auto_added_exe_next_to_another_one_of_its_folder_survives_a_restart()
    {
        GameEntry At(string file, bool auto) => new() { DisplayName = file, ExecutablePath = Exe("steamapps", "common", "CS", file), AutoAdded = auto };
        var h = new Harness(new AppSettings { FirstRunCompleted = true, Games = [At("vconsole2.exe", false), At("cs2.exe", true)] });

        await h.Main.InitializeAsync();

        Assert.Equal(["vconsole2.exe", "cs2.exe"], h.Main.Games.Select(g => Path.GetFileName(g.ExecutablePath)));
    }
}
