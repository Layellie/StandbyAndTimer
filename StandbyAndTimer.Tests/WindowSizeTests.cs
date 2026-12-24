using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Windows;
using StandbyAndTimer.Core.Models;
using StandbyAndTimer.Services;

namespace StandbyAndTimer.Tests;

/// <summary>
/// Settings → Appearance → window size: Compact (what every version up to
/// 3.0.16 had), Medium (10 % bigger) or Large (20 % bigger): the same shape,
/// with more air between the rows.
/// </summary>
public class WindowSizeTests
{
    [Fact]
    public void The_default_is_the_size_the_window_always_had()
    {
        Assert.Equal(WindowSize.Compact, new AppSettings().WindowSize);
        Assert.Equal(new Size(760, 520), WindowSizes.Of(WindowSize.Compact));
    }

    [Theory]
    [InlineData(WindowSize.Medium, 1.1)]
    [InlineData(WindowSize.Large, 1.2)]
    public void The_bigger_sizes_keep_the_shape(WindowSize size, double scale)
    {
        Assert.Equal(760 * scale, WindowSizes.Of(size).Width, 6);
        Assert.Equal(520 * scale, WindowSizes.Of(size).Height, 6);
    }

    [Theory]
    [InlineData(1920, 1040, WindowSize.Large)]     // 1080p at 100 %
    [InlineData(1280, 672, WindowSize.Large)]      // 1080p at 150 %
    [InlineData(1093, 574, WindowSize.Medium)]     // 1366x768 at 125 %: 624 high does not fit, 572 does
    [InlineData(900, 1000, WindowSize.Medium)]     // too narrow for Large
    [InlineData(1093, 560, WindowSize.Compact)]    // too low for both
    [InlineData(700, 400, WindowSize.Compact)]     // nothing fits: the smallest there is
    public void Large_falls_back_to_the_biggest_size_that_fits(double width, double height, WindowSize used) =>
        Assert.Equal(used, WindowSizes.Fitting(WindowSize.Large, new Size(width, height)));

    [Fact]
    public void Medium_never_becomes_large() =>
        Assert.Equal(WindowSize.Medium, WindowSizes.Fitting(WindowSize.Medium, new Size(3840, 2080)));

    [Fact]
    public void Compact_stays_compact_on_any_screen() =>
        Assert.Equal(WindowSize.Compact, WindowSizes.Fitting(WindowSize.Compact, new Size(3840, 2080)));

    // The window grows around its middle, but never over the edge of the screen's work area.
    [Theory]
    [InlineData(500, 300, 424, 248)]        // room on every side: same middle
    [InlineData(0, 0, 0, 0)]                // top left corner
    [InlineData(1160, 520, 1008, 416)]      // bottom right corner
    public void Growing_keeps_the_middle_and_stays_on_the_screen(double left, double top, double newLeft, double newTop)
    {
        var workArea = new Rect(0, 0, 1920, 1040);

        Point moved = WindowSizes.Resized(new Rect(left, top, 760, 520), new Size(912, 624), workArea);

        Assert.Equal(new Point(newLeft, newTop), moved);
    }

    [Fact]
    public void A_second_screen_left_of_the_first_has_negative_positions()
    {
        var workArea = new Rect(-1920, 0, 1920, 1040);

        Point moved = WindowSizes.Resized(new Rect(-1900, 10, 760, 520), new Size(912, 624), workArea);

        Assert.Equal(new Point(-1920, 0), moved);
    }

    // ── The spacing files ─────────────────────────────────────────────────

    // A key missing from one file would silently be 0 in that size.
    [Fact]
    public void Every_size_defines_every_spacing_the_views_use()
    {
        string views = Path.Combine(RepoRoot(), "StandbyAndTimer", "Views");
        string[] Keys(string file) => [.. Regex.Matches(File.ReadAllText(file), "x:Key=\"(\\w+)\"").Select(m => m.Groups[1].Value).Order()];
        string[] compact = Keys(Path.Combine(views, "Styles", "Size.Compact.xaml"));
        string[] used = [.. Directory.GetFiles(views, "*.xaml", SearchOption.AllDirectories)
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), @"\{DynamicResource (Size\w+)\}").Select(m => m.Groups[1].Value))
            .Distinct().Order()];

        foreach (var size in Enum.GetNames<WindowSize>())
            Assert.Equal(compact, Keys(Path.Combine(views, "Styles", $"Size.{size}.xaml")));
        Assert.Equal(compact, used);
    }

    private static string RepoRoot([CallerFilePath] string thisFile = "") => Path.GetDirectoryName(Path.GetDirectoryName(thisFile))!;

    // ── The setting ───────────────────────────────────────────────────────

    [Theory]
    [InlineData(WindowSize.Medium)]
    [InlineData(WindowSize.Large)]
    public async Task Choosing_a_size_saves_it(WindowSize size)
    {
        var h = new Harness();
        await h.Main.InitializeAsync();
        Assert.Contains(size, h.Settings.WindowSizeOptions);

        h.Settings.SelectedWindowSize = size;

        Assert.Equal(size, h.LastSaved.WindowSize);
    }

    [Fact]
    public async Task The_saved_size_is_loaded_without_saving_again()
    {
        // The one-time timer question saves its own answer, so it is answered already.
        var h = new Harness(new AppSettings { FirstRunCompleted = true, GlobalTimerPromptAnswered = true, WindowSize = WindowSize.Large });

        await h.Main.InitializeAsync();

        Assert.Equal(WindowSize.Large, h.Settings.SelectedWindowSize);
        Assert.Empty(h.Store.Saved);
    }

    [Fact]
    public async Task Reset_defaults_goes_back_to_compact()
    {
        var h = new Harness(new AppSettings { FirstRunCompleted = true, WindowSize = WindowSize.Large });
        await h.Main.InitializeAsync();

        h.Settings.ResetDefaultsCommand.Execute(null);
        h.Settings.ResetDefaultsCommand.Execute(null);   // "Sure?"

        Assert.Equal(WindowSize.Compact, h.Settings.SelectedWindowSize);
        Assert.Equal(WindowSize.Compact, h.LastSaved.WindowSize);
    }

    [Fact]
    public async Task An_import_brings_its_size()
    {
        var h = new Harness(new AppSettings { FirstRunCompleted = true });
        await h.Main.InitializeAsync();

        h.Settings.ApplyImportedSettings(new AppSettings { FirstRunCompleted = true, WindowSize = WindowSize.Large });

        Assert.Equal(WindowSize.Large, h.Settings.SelectedWindowSize);
        Assert.Equal(WindowSize.Large, h.LastSaved.WindowSize);
    }
}
