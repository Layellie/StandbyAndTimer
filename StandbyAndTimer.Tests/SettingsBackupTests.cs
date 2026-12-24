using System.IO;
using System.Text.Json;
using StandbyAndTimer.Core.Interfaces;
using StandbyAndTimer.Core.Models;
using StandbyAndTimer.Services;
using StandbyAndTimer.ViewModels;

namespace StandbyAndTimer.Tests;

/// <summary>An in-app update first writes the settings to a file that Import Settings reads.</summary>
public sealed class SettingsBackupTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sat-backup-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); }

    private static AppSettings Sample(int limit = 4096) => new()
    {
        StandbyLimitMb = limit, Theme = Theme.Light, FirstRunCompleted = true,
        Games = [new GameEntry { DisplayName = "Steins;Gate", ExecutablePath = @"C:\G\a.exe", PurgeOnExit = true, LaunchCount = 3 }],
    };

    [Fact]
    public void The_file_holds_the_settings_the_way_import_reads_them()
    {
        string file = SettingsBackup.Write(Sample(), "3.0.16+abc", _dir)!;

        Assert.Equal("settings-v3.0.16.json", Path.GetFileName(file));
        var back = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(file))!;
        Assert.Equal((4096, Theme.Light), (back.StandbyLimitMb, back.Theme));
        var game = Assert.Single(back.Games);
        Assert.Equal(("Steins;Gate", true, 3), (game.DisplayName, game.PurgeOnExit, game.LaunchCount));
    }

    [Fact]
    public void The_last_three_versions_are_kept_and_other_files_left_alone()
    {
        Directory.CreateDirectory(_dir);
        string mine = Path.Combine(_dir, "my-own.json");
        File.WriteAllText(mine, "{}");
        for (int v = 1; v <= 5; v++)
            File.SetLastWriteTimeUtc(SettingsBackup.Write(Sample(v), $"1.0.{v}", _dir)!, new DateTime(2026, 1, v, 0, 0, 0, DateTimeKind.Utc));

        SettingsBackup.Write(Sample(50), "1.0.5", _dir);   // the same version again: its file is replaced

        Assert.Equal(["my-own.json", "settings-v1.0.3.json", "settings-v1.0.4.json", "settings-v1.0.5.json"],
                     Directory.GetFiles(_dir).Select(Path.GetFileName).Order());
        Assert.Contains("\"StandbyLimitMb\": 50", File.ReadAllText(Path.Combine(_dir, "settings-v1.0.5.json")));
    }

    [Fact]
    public void A_folder_that_cannot_be_written_is_logged_and_does_not_throw()
    {
        File.WriteAllText(_dir, "a file where the folder should be");
        try { Assert.Null(SettingsBackup.Write(Sample(), "1.0.0", _dir)); }
        finally { File.Delete(_dir); }
    }

    // Writes something else than announced, so the installer is refused and never started.
    private sealed class WrongDownload : IUpdateService
    {
        public string? Target;
        public bool IncludePreReleases { get; set; }
        public Task<UpdateCheckResult> CheckAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task DownloadAsync(string assetUrl, string targetPath, string expectedSha256, IProgress<double>? progress = null, CancellationToken ct = default)
        {
            Target = targetPath;
            return File.WriteAllTextAsync(targetPath, "not the installer", ct);
        }
    }

    [Fact]
    public async Task Updating_writes_the_backup_before_the_installer_is_started()
    {
        var download = new WrongDownload();
        var s = new SettingsViewModel(NullProxy.Of<IAutoStartService>(), new FakeLocalization(), new FakeSettingsStore(),
                                      download, NullProxy.Of<IThemeService>(), NullProxy.Of<ILogTailReader>())
        { SnapshotProvider = () => Sample(), BackupDirectory = _dir };
        s.ApplyUpdateResult(new UpdateCheckResult(true, "v9.9.9", "https://github.com/Layellie/StandbyAndTimer/releases/tag/v9.9.9",
            "https://github.com/Layellie/StandbyAndTimer/releases/download/v9.9.9/setup.exe", new string('b', 64), ""), openNotes: false);

        await s.DownloadAndInstallCommand.ExecuteAsync(null);
        File.Delete(download.Target!);

        Assert.StartsWith("Str_Settings_DownloadFailed", s.UpdateStatus);
        Assert.Single(Directory.GetFiles(_dir, "settings-v*.json"));
    }
}
