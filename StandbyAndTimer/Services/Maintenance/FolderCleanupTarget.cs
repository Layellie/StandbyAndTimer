using System.IO;
using Microsoft.Win32;
using StandbyAndTimer.Core.Interfaces;
using StandbyAndTimer.Core.Models;

namespace StandbyAndTimer.Services.Maintenance;

/// <summary>A cleanup row backed by one or more folders, through SafeFolderCleaner.</summary>
internal sealed class FolderCleanupTarget : ICleanupTarget
{
    private readonly Func<IReadOnlyList<string>> _roots;
    private readonly TimeSpan? _keepNewerThan;
    private readonly Func<FileInfo, bool>? _fileFilter;

    public FolderCleanupTarget(string id, IReadOnlyList<string> roots,
                               TimeSpan? keepNewerThan = null, bool blockedWhileGameRuns = false,
                               Func<FileInfo, bool>? fileFilter = null)
        : this(id, () => roots, keepNewerThan, blockedWhileGameRuns, fileFilter) { }

    // Roots read at each scan and clean (Steam libraries can be added any time).
    public FolderCleanupTarget(string id, Func<IReadOnlyList<string>> roots,
                               TimeSpan? keepNewerThan = null, bool blockedWhileGameRuns = false,
                               Func<FileInfo, bool>? fileFilter = null)
    {
        Id                   = id;
        _roots               = roots;
        _keepNewerThan       = keepNewerThan;
        BlockedWhileGameRuns = blockedWhileGameRuns;
        _fileFilter          = fileFilter;
    }

    public string Id { get; }
    public bool BlockedWhileGameRuns { get; }
    public IReadOnlyList<string> Roots => _roots();

    // Tests set a fixed clock for the keep window.
    internal Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

    public Task<CleanupScan> ScanAsync(CancellationToken ct) =>
        Task.Run(() => SafeFolderCleaner.Scan(_roots(), _keepNewerThan, UtcNow(), _fileFilter, ct), ct);

    public Task<CleanupResult> CleanAsync(CancellationToken ct) =>
        Task.Run(() => SafeFolderCleaner.Clean(_roots(), _keepNewerThan, UtcNow(), _fileFilter, ct), ct);
}

/// <summary>The default folder targets (spec §4.2, §9.1). Row order = registration order in AppBootstrapper.</summary>
internal static class CleanupTargets
{
    /// <summary>Temp folders keep files written in the last 24 hours (a running installer may need them).</summary>
    internal static readonly TimeSpan TempKeepWindow = TimeSpan.FromHours(24);

    private static string Local       => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static string Roaming     => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    private static string LocalLow    => Path.Combine(Path.GetDirectoryName(Local)!, "LocalLow");
    private static string Common      => Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
    private static string Windows     => Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    private static string SystemDrive => Path.GetPathRoot(Environment.SystemDirectory)!;

    public static FolderCleanupTarget NvidiaShader() => new(CleanupTargetIds.NvidiaShader,
    [
        Path.Combine(Local, "NVIDIA", "DXCache"),
        Path.Combine(Local, "NVIDIA", "GLCache"),
        Path.Combine(LocalLow, "NVIDIA", "PerDriverVersion", "DXCache"),
        Path.Combine(LocalLow, "NVIDIA", "DXCache"),   // older drivers (found on a real PC)
        Path.Combine(Common, "NVIDIA Corporation", "NV_Cache"),
    ], blockedWhileGameRuns: true);

    public static FolderCleanupTarget AmdShader() => new(CleanupTargetIds.AmdShader,
    [
        Path.Combine(Local, "AMD", "DxCache"),
        Path.Combine(Local, "AMD", "DxcCache"),
        Path.Combine(Local, "AMD", "VkCache"),
        Path.Combine(Local, "AMD", "GLCache"),
    ], blockedWhileGameRuns: true);

    /// <summary>Intel graphics driver shader cache (Iris Xe / Arc).</summary>
    public static FolderCleanupTarget IntelShader() => new(CleanupTargetIds.IntelShader,
    [
        Path.Combine(Local, "Intel", "ShaderCache"),
        Path.Combine(LocalLow, "Intel", "ShaderCache"),
    ], blockedWhileGameRuns: true);

    /// <summary>Windows' own DirectX shader cache.</summary>
    public static FolderCleanupTarget DirectXShader() =>
        new(CleanupTargetIds.DirectXShader, [Path.Combine(Local, "D3DSCache")], blockedWhileGameRuns: true);

    /// <summary>steamapps\shadercache of every Steam library, looked up at each scan.</summary>
    public static FolderCleanupTarget SteamShader() =>
        new(CleanupTargetIds.SteamShader, () =>
        {
            string? steam = ReadSteamPath();
            return SteamShaderRoots(steam, ReadLibraryFolders(steam));
        }, blockedWhileGameRuns: true);

    /// <summary>Logs keep the files written in the last 24 hours (today's troubleshooting).</summary>
    internal static readonly TimeSpan LogKeepWindow = TimeSpan.FromHours(24);

    /// <summary>
    /// Driver installers that NVIDIA and AMD extract to the system drive and
    /// leave there, and the driver packages the NVIDIA app downloaded and kept.
    /// </summary>
    public static FolderCleanupTarget DriverLeftovers() => new(CleanupTargetIds.DriverLeftovers,
    [
        Path.Combine(SystemDrive, "NVIDIA"),
        Path.Combine(SystemDrive, "AMD"),
        Path.Combine(Common, "NVIDIA Corporation", "Downloader"),
    ]);

    /// <summary>Blue-screen dumps (MEMORY.DMP is a file root) and GPU driver reset reports.</summary>
    public static FolderCleanupTarget SystemCrashDumps() => new(CleanupTargetIds.SystemCrashDumps,
    [
        Path.Combine(Windows, "MEMORY.DMP"),
        Path.Combine(Windows, "Minidump"),
        Path.Combine(Windows, "LiveKernelReports"),
    ]);

    /// <summary>Servicing logs that can grow to GBs after a broken update.</summary>
    public static FolderCleanupTarget WindowsLogs() =>
        new(CleanupTargetIds.WindowsLogs, [Path.Combine(Windows, "Logs", "CBS"), Path.Combine(Windows, "Logs", "DISM")], LogKeepWindow);

    public static FolderCleanupTarget UserTemp() =>
        new(CleanupTargetIds.UserTemp, [Path.TrimEndingDirectorySeparator(Path.GetTempPath())], TempKeepWindow);

    public static FolderCleanupTarget WindowsTemp() =>
        new(CleanupTargetIds.WindowsTemp, [Path.Combine(Windows, "Temp")], TempKeepWindow);

    public static FolderCleanupTarget WindowsUpdate() =>
        new(CleanupTargetIds.WindowsUpdate, [Path.Combine(Windows, "SoftwareDistribution", "Download")]);

    /// <summary>Crash dumps and Windows Error Reporting reports (per user and machine wide).</summary>
    public static FolderCleanupTarget CrashDumps() => new(CleanupTargetIds.CrashDumps,
    [
        Path.Combine(Local, "CrashDumps"),
        Path.Combine(Local, "Microsoft", "Windows", "WER", "ReportArchive"),
        Path.Combine(Local, "Microsoft", "Windows", "WER", "ReportQueue"),
        Path.Combine(Common, "Microsoft", "Windows", "WER", "ReportArchive"),
        Path.Combine(Common, "Microsoft", "Windows", "WER", "ReportQueue"),
    ]);

    /// <summary>Windows Explorer thumbnail caches (thumbcache_*.db); icon caches and other files stay untouched.</summary>
    public static FolderCleanupTarget ThumbnailCache() => new(
        CleanupTargetIds.ThumbnailCache,
        [Path.Combine(Local, "Microsoft", "Windows", "Explorer")],
        fileFilter: IsThumbnailCacheFile);

    internal static bool IsThumbnailCacheFile(FileInfo file) =>
        file.Name.StartsWith("thumbcache_", StringComparison.OrdinalIgnoreCase)
        && file.Extension.Equals(".db", StringComparison.OrdinalIgnoreCase);

    /// <summary>Safe web/GPU cache folders of game launchers and Discord (never touches login cookies or session storage).</summary>
    public static FolderCleanupTarget LauncherCaches() => new(
        CleanupTargetIds.LauncherCaches,
        () => LauncherCacheRoots(Local, Roaming));

    internal static IReadOnlyList<string> LauncherCacheRoots(string localAppData, string roamingAppData)
    {
        var roots = new List<string>
        {
            Path.Combine(localAppData, "Steam", "htmlcache", "Cache"),
            Path.Combine(localAppData, "Steam", "htmlcache", "Code Cache"),
            Path.Combine(localAppData, "Steam", "htmlcache", "GPUCache"),
            Path.Combine(localAppData, "Steam", "htmlcache", "DawnGraphiteCache"),
            Path.Combine(localAppData, "Steam", "htmlcache", "DawnWebGPUCache"),
            Path.Combine(localAppData, "EpicGamesLauncher", "Saved", "Logs"),
            Path.Combine(roamingAppData, "discord", "Cache", "Cache_Data"),
            Path.Combine(roamingAppData, "discord", "Code Cache"),
            Path.Combine(roamingAppData, "discord", "GPUCache"),
        };

        string epicSaved = Path.Combine(localAppData, "EpicGamesLauncher", "Saved");
        if (Directory.Exists(epicSaved))
        {
            try
            {
                foreach (string webcache in Directory.EnumerateDirectories(epicSaved, "webcache*"))
                {
                    roots.Add(Path.Combine(webcache, "Cache"));
                    roots.Add(Path.Combine(webcache, "Code Cache"));
                    roots.Add(Path.Combine(webcache, "GPUCache"));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        return roots;
    }

    /// <summary>
    /// The shader cache folder of the Steam install and of every library in
    /// libraryfolders.vdf (lines <c>"path"  "D:\\SteamLibrary"</c>). The file is
    /// user-editable: anything that is not such a line with a full path is skipped.
    /// </summary>
    internal static IReadOnlyList<string> SteamShaderRoots(string? steamPath, string? libraryFoldersVdf) =>
        SteamLibraryRoots(steamPath, libraryFoldersVdf)
            .Select(l => Path.Combine(l, "steamapps", "shadercache"))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    internal static IReadOnlyList<string> SteamLibraryRoots(string? steamPath, string? libraryFoldersVdf)
    {
        var libraries = new List<string>();
        if (FullPath(steamPath) is { } steam) libraries.Add(steam);
        foreach (string line in (libraryFoldersVdf ?? "").Split('\n'))
        {
            // "path"<tabs>"D:\\SteamLibrary" splits into: "", path, <tabs>, D:\\SteamLibrary, ""
            string[] parts = line.Trim().Split('"');
            if (parts.Length != 5 || parts[0].Length != 0 || parts[1] != "path" ||
                parts[2].Trim().Length != 0 || parts[4].Length != 0) continue;
            if (FullPath(parts[3].Replace(@"\\", @"\")) is { } library) libraries.Add(library);
        }
        return libraries.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string? FullPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        path = path.Replace('/', '\\');
        if (!Path.IsPathFullyQualified(path)) return null;
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    internal static string? ReadSteamPath()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            return key?.GetValue("SteamPath") as string;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return null; }
    }

    internal static string? ReadLibraryFolders(string? steamPath)
    {
        if (FullPath(steamPath) is not { } steam) return null;
        try { return File.ReadAllText(Path.Combine(steam, "steamapps", "libraryfolders.vdf")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}
