using StandbyAndTimer.Services;

namespace StandbyAndTimer.Tests;

/// <summary>
/// The window is prepared in the tray unless a fullscreen game is in front.
/// A listed program that always runs (an overlay, a launcher) is not in front,
/// so it does not hold the preparation back.
/// </summary>
public class GameInFrontTests
{
    [Fact]
    public void A_fullscreen_game_in_front_counts() =>
        Assert.True(GameDetectionService.MayBeGame(@"D:\Games\Hades\Hades.exe"));

    // The bare desktop covers the monitor too; after a sign-in it is often what is in front.
    [Theory]
    [InlineData(@"C:\Windows\explorer.exe")]
    [InlineData(@"C:\Windows\SystemApps\Microsoft.LockApp_cw5n1h2txyewy\LockApp.exe")]
    [InlineData(@"C:\Program Files\Google\Chrome\Application\chrome.exe")]
    public void The_desktop_and_known_programs_do_not_count(string exePath) =>
        Assert.False(GameDetectionService.MayBeGame(exePath));

    // Some protected games refuse even the short question for their path.
    [Fact]
    public void A_program_that_hides_its_path_counts() =>
        Assert.True(GameDetectionService.MayBeGame(null));
}
