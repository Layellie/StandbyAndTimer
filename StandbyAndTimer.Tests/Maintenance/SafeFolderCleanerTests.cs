using System.Diagnostics;
using System.IO;
using StandbyAndTimer.Services.Maintenance;

namespace StandbyAndTimer.Tests.Maintenance;

public sealed class SafeFolderCleanerTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("sat-clean-").FullName;
    private static readonly DateTime Now = new(2026, 10, 16, 12, 0, 0, DateTimeKind.Utc);

    public void Dispose()
    {
        // Remove junctions first (non-recursive), so cleanup never walks into a target.
        foreach (var d in Directory.EnumerateDirectories(_dir, "*", SearchOption.AllDirectories)
                     .Where(d => new DirectoryInfo(d).Attributes.HasFlag(FileAttributes.ReparsePoint)).ToList())
            Directory.Delete(d);
        Directory.Delete(_dir, recursive: true);
    }

    private string File_(string relative, int bytes, DateTime? writtenUtc = null)
    {
        string path = Path.Combine(_dir, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[bytes]);
        File.SetLastWriteTimeUtc(path, writtenUtc ?? Now.AddDays(-3));
        return path;
    }

    private static void Junction(string link, string target)
    {
        using var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
            { CreateNoWindow = true, UseShellExecute = false })!;
        p.WaitForExit();
        Assert.True(Directory.Exists(link), "mklink /J failed");
    }

    [Fact]
    public void Scan_counts_bytes_and_files_and_clean_frees_the_same()
    {
        string root = Path.Combine(_dir, "root");
        File_("root/a.bin", 1000);
        File_("root/sub/b.bin", 500);

        var scan = SafeFolderCleaner.Scan([root], null, Now, default);
        var result = SafeFolderCleaner.Clean([root], null, Now, default);

        Assert.True(scan.Found);
        Assert.Equal(1500, scan.Bytes);
        Assert.Equal(2, scan.Files);
        Assert.Equal(new Core.Models.CleanupResult(1500, 2, 0), result);
    }

    [Fact]
    public void The_root_survives_and_empty_sub_folders_go()
    {
        string root = Path.Combine(_dir, "root");
        File_("root/sub/deeper/x.bin", 10);

        SafeFolderCleaner.Clean([root], null, Now, default);

        Assert.True(Directory.Exists(root));
        Assert.Empty(Directory.EnumerateFileSystemEntries(root));
    }

    [Fact]
    public void A_junction_inside_is_removed_but_its_target_survives()
    {
        string root = Path.Combine(_dir, "root");
        Directory.CreateDirectory(root);
        string outside = File_("outside/keep.bin", 100);
        Junction(Path.Combine(root, "link"), Path.Combine(_dir, "outside"));

        var scan = SafeFolderCleaner.Scan([root], null, Now, default);
        SafeFolderCleaner.Clean([root], null, Now, default);

        Assert.Equal(0, scan.Bytes);                   // the link's target is not counted
        Assert.True(File.Exists(outside));             // nor touched
        Assert.False(Directory.Exists(Path.Combine(root, "link")));
    }

    [Fact]
    public void A_file_in_use_is_skipped_and_counted()
    {
        string root = Path.Combine(_dir, "root");
        string locked = File_("root/locked.bin", 100);
        File_("root/free.bin", 50);

        Core.Models.CleanupResult r;
        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
            r = SafeFolderCleaner.Clean([root], null, Now, default);

        Assert.Equal(50, r.FreedBytes);
        Assert.Equal(1, r.Deleted);
        Assert.Equal(1, r.Skipped);
        Assert.True(File.Exists(locked));
    }

    [Fact]
    public void Files_newer_than_the_keep_window_are_left_alone()
    {
        string root = Path.Combine(_dir, "root");
        string fresh = File_("root/fresh.tmp", 10, Now.AddHours(-2));
        File_("root/old.tmp", 20, Now.AddDays(-2));

        var scan = SafeFolderCleaner.Scan([root], TimeSpan.FromHours(24), Now, default);
        var result = SafeFolderCleaner.Clean([root], TimeSpan.FromHours(24), Now, default);

        Assert.Equal(20, scan.Bytes);
        Assert.Equal(new Core.Models.CleanupResult(20, 1, 0), result);
        Assert.True(File.Exists(fresh));
    }

    [Fact]
    public void Read_only_files_are_deleted()
    {
        string root = Path.Combine(_dir, "root");
        string ro = File_("root/ro.bin", 10);
        File.SetAttributes(ro, FileAttributes.ReadOnly);

        var result = SafeFolderCleaner.Clean([root], null, Now, default);

        Assert.Equal(1, result.Deleted);
        Assert.False(File.Exists(ro));
    }

    [Fact]
    public void Missing_roots_report_not_found()
    {
        var scan = SafeFolderCleaner.Scan([Path.Combine(_dir, "nope")], null, Now, default);
        var result = SafeFolderCleaner.Clean([Path.Combine(_dir, "nope")], null, Now, default);

        Assert.False(scan.Found);
        Assert.Equal(Core.Models.CleanupResult.Nothing, result);
    }

    [Fact]
    public void A_cancelled_scan_throws()
    {
        string root = Path.Combine(_dir, "root");
        File_("root/a.bin", 1);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() => SafeFolderCleaner.Scan([root], null, Now, cts.Token));
    }

    // ── File roots (MEMORY.DMP) ─────────────────────────────────────────────

    [Fact]
    public void A_file_root_is_counted_and_deleted_with_the_same_rules()
    {
        string dump = File_("MEMORY.DMP", 700);
        string fresh = File_("fresh.dmp", 30, Now.AddHours(-1));

        var scan = SafeFolderCleaner.Scan([dump, fresh], TimeSpan.FromHours(24), Now, default);
        var result = SafeFolderCleaner.Clean([dump, fresh], TimeSpan.FromHours(24), Now, default);

        Assert.Equal(new Core.Models.CleanupScan(true, 700, 1), scan);
        Assert.Equal(new Core.Models.CleanupResult(700, 1, 0), result);
        Assert.False(File.Exists(dump));
        Assert.True(File.Exists(fresh));
    }

    [Fact]
    public void A_file_root_that_is_a_link_is_never_followed()
    {
        string target = File_("outside/real.dmp", 100);
        string link = Path.Combine(_dir, "MEMORY.DMP");
        try { File.CreateSymbolicLink(link, target); }
        catch (IOException) { return; }                 // no symlink rights on this machine: nothing to test
        catch (UnauthorizedAccessException) { return; }

        var scan = SafeFolderCleaner.Scan([link], null, Now, default);
        var result = SafeFolderCleaner.Clean([link], null, Now, default);

        Assert.Equal(0, scan.Bytes);
        Assert.Equal(Core.Models.CleanupResult.Nothing, result);
        Assert.True(File.Exists(target));
        File.Delete(link);
    }

    // C:\NVIDIA and C:\AMD can be created by any user: one made a junction to
    // another folder must not get that folder emptied by the elevated app.
    [Fact]
    public void A_folder_root_that_is_a_junction_is_never_followed()
    {
        string outside = File_("outside/keep.bin", 100);
        string root = Path.Combine(_dir, "NVIDIA");
        Junction(root, Path.Combine(_dir, "outside"));

        var scan = SafeFolderCleaner.Scan([root], null, Now, default);
        var result = SafeFolderCleaner.Clean([root], null, Now, default);

        Assert.Equal(0, scan.Bytes);
        Assert.Equal(Core.Models.CleanupResult.Nothing, result);
        Assert.True(File.Exists(outside));
        Assert.True(Directory.Exists(root));           // the link itself is not deleted either
    }

    // %LOCALAPPDATA%\NVIDIA\DXCache: the root is a real folder, but the folder
    // above it is a link, so the root really lies somewhere else.
    [Fact]
    public void A_root_below_a_junction_is_never_touched()
    {
        string outside = File_("outside/DXCache/keep.bin", 100);
        Junction(Path.Combine(_dir, "NVIDIA"), Path.Combine(_dir, "outside"));
        string root = Path.Combine(_dir, "NVIDIA", "DXCache");

        var scan = SafeFolderCleaner.Scan([root], null, Now, default);
        var result = SafeFolderCleaner.Clean([root], null, Now, default);

        Assert.Equal(0, scan.Bytes);
        Assert.Equal(Core.Models.CleanupResult.Nothing, result);
        Assert.True(File.Exists(outside));
    }

    [Fact]
    public void Folders_above_a_trusted_base_are_not_checked()
    {
        // The base stands for the user profile: a profile that was moved with
        // a link (done by an administrator) still gets cleaned.
        File_("outside/base/cache/old.bin", 100);
        Junction(Path.Combine(_dir, "moved"), Path.Combine(_dir, "outside"));
        string viaLink = Path.Combine(_dir, "moved", "base");

        Assert.True(SafeFolderCleaner.HasLinkAbove(Path.Combine(viaLink, "cache"), [_dir]));
        Assert.False(SafeFolderCleaner.HasLinkAbove(Path.Combine(viaLink, "cache"), [viaLink]));
    }

    // A Steam library moved to another drive with a junction (D:\Games ->
    // E:\Games) is common. Such a root lies under none of the folders the
    // check protects, so it is cleaned as before; its own folder still must
    // not be a link.
    [Fact]
    public void A_root_outside_every_trusted_base_is_cleaned_through_a_link_above_it()
    {
        File_("elsewhere/SteamLibrary/steamapps/shadercache/old.bin", 100);
        Junction(Path.Combine(_dir, "Games"), Path.Combine(_dir, "elsewhere"));
        string root = Path.Combine(_dir, "Games", "SteamLibrary", "steamapps", "shadercache");

        Assert.False(SafeFolderCleaner.HasLinkAbove(root, [Path.Combine(_dir, "some-other-base")]));
        Assert.False(SafeFolderCleaner.HasLinkAbove(root, []));
    }

    // The swap a user-level program can try against the elevated cleaner:
    // replace a folder by a link to somewhere else after the cleaner looked
    // at it and before it lists what is inside.
    [Fact]
    public void A_folder_cannot_be_swapped_for_a_junction_while_it_is_being_cleaned()
    {
        string root = Path.Combine(_dir, "root");
        string sub = Path.Combine(root, "sub");
        File_("root/sub/old.bin", 10);
        string outside = File_("outside/keep.bin", 100);
        bool swapped = false;

        SafeFolderCleaner.Clean([root], null, Now, onEnter: entered =>
        {
            if (!entered.Equals(sub, StringComparison.OrdinalIgnoreCase)) return;
            try
            {
                Directory.Move(sub, sub + "-moved");
                Junction(sub, Path.Combine(_dir, "outside"));
                swapped = true;
            }
            catch (IOException) { }                    // held by the cleaner: cannot be renamed
            catch (UnauthorizedAccessException) { }
        }, ct: default);

        Assert.False(swapped);
        Assert.True(File.Exists(outside));
    }

    [Fact]
    public void A_pinned_folder_cannot_be_renamed_and_a_junction_is_not_pinned()
    {
        string real = Path.Combine(_dir, "real");
        Directory.CreateDirectory(real);
        Junction(Path.Combine(_dir, "link"), real);

        Assert.Null(SafeFolderCleaner.Pin(Path.Combine(_dir, "link")));
        using (var pin = SafeFolderCleaner.Pin(real))
        {
            Assert.NotNull(pin);
            Assert.ThrowsAny<IOException>(() => Directory.Move(real, real + "-2"));
        }
        Directory.Move(real, real + "-2");             // released: free again
    }

    [Fact]
    public void A_very_long_path_is_still_cleaned()
    {
        string deep = string.Join('/', Enumerable.Repeat("a-rather-long-folder-name-0123456789", 9));
        File_($"root/{deep}/old.bin", 10);
        string root = Path.Combine(_dir, "root");

        var result = SafeFolderCleaner.Clean([root], null, Now, default);

        Assert.Equal(new Core.Models.CleanupResult(10, 1, 0), result);
        Assert.Empty(Directory.EnumerateFileSystemEntries(root));
    }

    private string Folder_(string relative, DateTime createdUtc)
    {
        string path = Path.Combine(_dir, relative);
        Directory.CreateDirectory(path);
        Directory.SetCreationTimeUtc(path, createdUtc);
        Directory.SetLastWriteTimeUtc(path, createdUtc);
        return path;
    }

    // A running installer makes its temp folder first and fills it later.
    [Fact]
    public void Folders_and_links_newer_than_the_keep_window_are_left_alone()
    {
        string root  = Path.Combine(_dir, "root");
        string fresh = Folder_("root/fresh", Now.AddHours(-2));
        string old   = Folder_("root/old",   Now.AddDays(-2));
        File_("outside/keep.bin", 1);
        string link  = Path.Combine(root, "link");
        Junction(link, Path.Combine(_dir, "outside"));   // made right now, so later than Now

        SafeFolderCleaner.Clean([root], TimeSpan.FromHours(24), Now, default);

        Assert.True(Directory.Exists(fresh));
        Assert.True(Directory.Exists(link));
        Assert.False(Directory.Exists(old));
    }

    // Deleting the files inside changes the folder's own write time.
    [Fact]
    public void An_old_folder_goes_together_with_its_old_files()
    {
        string root = Path.Combine(_dir, "root");
        File_("root/old/a.tmp", 10, Now.AddDays(-2));
        string old = Folder_("root/old", Now.AddDays(-2));

        SafeFolderCleaner.Clean([root], TimeSpan.FromHours(24), Now, default);

        Assert.False(Directory.Exists(old));
    }

    // With a file filter (thumbnails) only the named files are the row's business.
    [Fact]
    public void A_file_filter_leaves_folders_and_links_alone()
    {
        string root  = Path.Combine(_dir, "root");
        string thumb = File_("root/thumbcache_16.db", 10);
        string empty = Folder_("root/empty", Now.AddDays(-9));
        File_("outside/keep.bin", 1);
        string link  = Path.Combine(root, "link");
        Junction(link, Path.Combine(_dir, "outside"));

        SafeFolderCleaner.Clean([root], null, Now, CleanupTargets.IsThumbnailCacheFile, default);

        Assert.False(File.Exists(thumb));
        Assert.True(Directory.Exists(empty));
        Assert.True(Directory.Exists(link));
    }
}
