using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StandbyAndTimer.Core.Interfaces;
using StandbyAndTimer.Core.Models;
using StandbyAndTimer.Services;
using StandbyAndTimer.Services.Maintenance;

namespace StandbyAndTimer.ViewModels;

/// <summary>One cleanup row: tick, name, size (or state), result of the last clean.</summary>
public sealed partial class CleanupRowViewModel : ObservableObject
{
    public CleanupRowViewModel(ICleanupTarget target) => Target = target;

    public ICleanupTarget Target { get; }
    public string Id => Target.Id;

    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _tip  = "";
    [ObservableProperty] private bool   _isChecked;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanClean))]
    private CleanupScan? _scan;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanClean))]
    private bool _isBlocked;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayText))]
    private string _sizeText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayText))]
    private string _resultText = "";

    /// <summary>What the last clean of this row did (null: not cleaned, still cleaning, or failed).</summary>
    [ObservableProperty] private CleanupResult? _lastResult;

    /// <summary>The last clean's result until the next plain scan, else the size.</summary>
    public string DisplayText => ResultText.Length > 0 ? ResultText : SizeText;

    public bool CanClean => Scan is { Found: true } && !IsBlocked;
}

/// <summary>
/// One cleanup group row (e.g. shader caches, app caches, crash dumps). The
/// underlying targets stay rows of their own (ids, ticks, cleaning); this
/// groups them in the list and opens a shared chooser dialog.
/// </summary>
public sealed partial class ShaderGroupViewModel : ObservableObject
{
    public ShaderGroupViewModel(
        IReadOnlyList<CleanupRowViewModel> caches,
        string id = "shader-caches",
        string nameKey = "Str_Clean_shader-caches",
        string subtitleKey = "Str_Shaders_Subtitle",
        string tipKey = "Str_CleanTip_shader-caches")
    {
        Caches      = caches;
        Id          = id;
        NameKey     = nameKey;
        SubtitleKey = subtitleKey;
        TipKey      = tipKey;
        foreach (var cache in caches)
            cache.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(CleanupRowViewModel.IsChecked) or nameof(CleanupRowViewModel.CanClean))
                {
                    OnPropertyChanged(nameof(IsChecked));
                    OnPropertyChanged(nameof(CanClean));
                    OnPropertyChanged(nameof(IsBlocked));
                }
            };
    }

    public IReadOnlyList<CleanupRowViewModel> Caches { get; }
    public string Id          { get; }
    public string NameKey     { get; }
    public string SubtitleKey { get; }
    public string TipKey      { get; }

    [ObservableProperty] private string _name        = "";
    [ObservableProperty] private string _subtitle    = "";
    [ObservableProperty] private string _tip         = "";
    [ObservableProperty] private string _displayText = "";

    public bool CanClean  => Caches.Any(c => c.CanClean);
    public bool IsBlocked => Caches.Any(c => c.IsBlocked);

    public bool? IsChecked
    {
        get
        {
            int cleanable = Caches.Count(c => c.CanClean);
            int ticked    = Caches.Count(c => c.CanClean && c.IsChecked);
            return ticked == 0 ? false : ticked == cleanable ? true : null;
        }
        set
        {
            foreach (var cache in Caches) cache.IsChecked = value == true && cache.CanClean;
        }
    }
}

public sealed record CleanupLocationAction(string Label, string Target, bool IsShellUri);

/// <summary>
/// One line of the auto maintenance dialog: its own tick (the main card's ticks
/// are not touched) over a cleanup row, which supplies name, size and result.
/// </summary>
public sealed partial class AutoItemViewModel : ObservableObject, IDisposable
{
    private readonly Action _changed;

    public AutoItemViewModel(CleanupRowViewModel row, bool isChecked, Action changed)
    {
        Row         = row;
        _isChecked  = isChecked;
        _changed    = changed;
        row.PropertyChanged += OnRowChanged;
    }

    public CleanupRowViewModel Row { get; }
    public string Id   => Row.Id;
    public string Name => Row.Name;
    public string Tip  => Row.Tip;
    public string DisplayText => Row.DisplayText;
    public bool CanClean => Row.CanClean;

    [ObservableProperty] private bool _isChecked;

    partial void OnIsCheckedChanged(bool value) => _changed();

    private void OnRowChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(CleanupRowViewModel.Name):        OnPropertyChanged(nameof(Name)); break;
            case nameof(CleanupRowViewModel.Tip):         OnPropertyChanged(nameof(Tip)); break;
            case nameof(CleanupRowViewModel.DisplayText): OnPropertyChanged(nameof(DisplayText)); break;
            case nameof(CleanupRowViewModel.CanClean):
            case nameof(CleanupRowViewModel.Scan):
                OnPropertyChanged(nameof(CanClean));
                _changed();
                break;
        }
    }

    public void Dispose() => Row.PropertyChanged -= OnRowChanged;
}

public sealed record CleanupHistoryRow(CleanupRecord Record, string Time, string What, string Freed);

/// <summary>One bar of the history's all-time chart: short label, height in px, the largest one, tooltip.</summary>
public sealed record TargetBar(string Label, double Height, bool IsTop, string Tip);

/// <summary>
/// The Maintenance tab. MainViewModel owns it: sets IsActive when the tab is
/// selected or left, persists SelectionText, says whether a game runs.
/// Nothing runs while the tab is not shown: scans start on selection (and
/// Rescan / after a clean) and are cancelled when the tab is left.
/// </summary>
public sealed partial class MaintenanceViewModel : ObservableObject, IDisposable
{
    private readonly ICleanupStatsStore _store;
    private readonly ISystemInfoService _info;
    private readonly ISystemToolLauncher _tools;
    private readonly IDownloadsService _downloads;
    private readonly ILocalizationService _loc;
    private CleanupStats? _stats;               // loaded on first use, not at start-up
    private CancellationTokenSource? _scanCts;
    private bool _initializing;
    private string? _rawSelection;

    public MaintenanceViewModel(IEnumerable<ICleanupTarget> targets, ICleanupStatsStore store, ISystemInfoService info,
                                ISystemToolLauncher tools, IDownloadsService downloads, ILocalizationService loc)
    {
        _store     = store;
        _info      = info;
        _tools     = tools;
        _downloads = downloads;
        _loc       = loc;
        foreach (var t in targets)
        {
            var row = new CleanupRowViewModel(t);
            row.PropertyChanged += OnRowChanged;
            Rows.Add(row);
        }
        // Grouped rows appear once at the position of their first member.
        Shaders   = BuildGroup(ShaderIds,   "shader-caches",     "Str_Clean_shader-caches",     "Str_Shaders_Subtitle",    "Str_CleanTip_shader-caches");
        AppCaches = BuildGroup(AppCacheIds, "app-caches",        "Str_Clean_app-caches",        "Str_AppCaches_Subtitle",  "Str_CleanTip_app-caches");
        Dumps     = BuildGroup(DumpIds,     "crash-dumps-group", "Str_Clean_crash-dumps-group", "Str_CrashDumps_Subtitle", "Str_CleanTip_crash-dumps-group");

        var seenGroups = new HashSet<ShaderGroupViewModel>();
        foreach (var row in Rows)
        {
            if (GroupOf(row.Id) is { } group)
            {
                if (seenGroups.Add(group)) DisplayRows.Add(group);
            }
            else
            {
                DisplayRows.Add(row);
            }
        }
        Relabel();
        _loc.LanguageChanged += (_, _) => System.Windows.Application.Current?.Dispatcher.InvokeAsync(Relabel);
    }

    private ShaderGroupViewModel? BuildGroup(HashSet<string> ids, string id, string nameKey, string subtitleKey, string tipKey)
    {
        var members = Rows.Where(r => ids.Contains(r.Id)).ToList();
        return members.Count > 0 ? new ShaderGroupViewModel(members, id, nameKey, subtitleKey, tipKey) : null;
    }

    private ShaderGroupViewModel? GroupOf(string targetId) =>
        ShaderIds.Contains(targetId)   ? Shaders
      : AppCacheIds.Contains(targetId) ? AppCaches
      : DumpIds.Contains(targetId)     ? Dumps
      : null;

    private IEnumerable<ShaderGroupViewModel> AllGroups()
    {
        if (Shaders   is not null) yield return Shaders;
        if (AppCaches is not null) yield return AppCaches;
        if (Dumps     is not null) yield return Dumps;
    }

    /// <summary>No targets, nothing on disk: tests and tools that don't need the tab.</summary>
    internal static MaintenanceViewModel Inert() =>
        new([], new InMemoryCleanupStatsStore(), new NoInfo(), new NoTools(), new NoDownloads(), new InertLocalization());

    public ObservableCollection<CleanupRowViewModel> Rows    { get; } = [];
    public ObservableCollection<CleanupHistoryRow>   History { get; } = [];

    private static readonly HashSet<string> ShaderIds =
        [CleanupTargetIds.NvidiaShader, CleanupTargetIds.AmdShader, CleanupTargetIds.IntelShader, CleanupTargetIds.DirectXShader, CleanupTargetIds.SteamShader];
    private static readonly HashSet<string> AppCacheIds =
        [CleanupTargetIds.ThumbnailCache, CleanupTargetIds.LauncherCaches];
    private static readonly HashSet<string> DumpIds =
        [CleanupTargetIds.CrashDumps, CleanupTargetIds.SystemCrashDumps];

    /// <summary>What the cleanup card lists: grouped rows in place of their individual members.</summary>
    public ObservableCollection<object> DisplayRows { get; } = [];

    /// <summary>The shader caches row and its chooser (null without shader targets).</summary>
    public ShaderGroupViewModel? Shaders { get; }

    /// <summary>App and thumbnail caches group row.</summary>
    public ShaderGroupViewModel? AppCaches { get; }

    /// <summary>Crash dumps group row.</summary>
    public ShaderGroupViewModel? Dumps { get; }

    [ObservableProperty] private ShaderGroupViewModel? _activeGroup;
    [ObservableProperty] private bool _isShadersVisible;

    [RelayCommand] private void OpenShaders()  => OpenGroup(Shaders);
    [RelayCommand] private void OpenGroup(ShaderGroupViewModel? group)
    {
        if (group is null) return;
        ActiveGroup = group;
        IsShadersVisible = true;
    }
    [RelayCommand] private void CloseShaders() => IsShadersVisible = false;

    public event EventHandler? SettingsChanged;
    public event EventHandler<string>? StatusRequested;

    internal Func<bool>     AnyGameRunning { get; set; } = () => false;
    internal Func<DateTime> Now            { get; set; } = () => DateTime.Now;

    [ObservableProperty] private bool   _isActive;
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CleanSelectedCommand))]
    [NotifyCanExecuteChangedFor(nameof(CleanAutoCommand))]
    [NotifyCanExecuteChangedFor(nameof(RescanCommand))]
    private bool _isCleaning;
    [ObservableProperty] private string _powerPlanText     = "";
    [ObservableProperty] private string _pageFileText      = "";
    [ObservableProperty] private string _hagsText            = "";
    [ObservableProperty] private string _recordingText       = "";
    [ObservableProperty] private string _memoryIntegrityText = "";
    [ObservableProperty] private string _vbsText             = "";
    [ObservableProperty] private string _windowedOptText     = "";
    [ObservableProperty] private string _gameModeText        = "";
    [ObservableProperty] private string _powerModeText       = "";
    [ObservableProperty] private SettingTone _powerModeTone;
    [ObservableProperty] private SettingTone _hagsTone;
    [ObservableProperty] private SettingTone _recordingTone;
    [ObservableProperty] private SettingTone _memoryIntegrityTone;
    [ObservableProperty] private SettingTone _vbsTone;
    [ObservableProperty] private SettingTone _windowedOptTone;
    [ObservableProperty] private SettingTone _gameModeTone;
    [ObservableProperty] private string _downloadsSizeText = "";
    [ObservableProperty] private string _cleanButtonText   = "";
    [ObservableProperty] private long   _selectedBytes;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RepairButtonText))]
    private bool _isRepairArmed;
    [ObservableProperty] private bool _isHistoryVisible;
    [ObservableProperty] private bool _isResetArmed;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDownloadsVisible))]
    private DownloadsViewModel? _downloadsDialog;

    public bool IsDownloadsVisible => DownloadsDialog is not null;

    public string RepairButtonText => _loc.GetString(IsRepairArmed ? "Str_Maint_RepairConfirm" : "Str_Maint_Repair");

    // ── Selection (persisted by MainViewModel as CleanupSelection) ───────────

    /// <summary>
    /// Comma-separated ticked ids. With no rows (inert), what Initialize got.
    /// Ids this version has no row for (ticked in a later version) are kept,
    /// so going back and forth between versions does not lose them.
    /// </summary>
    public string? SelectionText => Rows.Count == 0
        ? _rawSelection
        : string.Join(",", Rows.Where(r => r.IsChecked).Select(r => r.Id).Concat(_unknownIds));

    private IReadOnlyList<string> _unknownIds = [];

    public void Initialize(string? selection)
    {
        _rawSelection = selection;
        var ids = selection is null
            ? CleanupTargetIds.DefaultSelection.ToHashSet()
            : selection.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet();
        var known = Rows.Select(r => r.Id).ToHashSet();
        _unknownIds = selection is null ? [] : selection
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(id => !known.Contains(id)).Distinct().ToList();   // in their saved order
        _initializing = true;
        try { foreach (var r in Rows) r.IsChecked = ids.Contains(r.Id); }
        finally { _initializing = false; }
        UpdateSelectedTotal();
    }

    private void OnRowChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(CleanupRowViewModel.IsChecked) or nameof(CleanupRowViewModel.CanClean) or nameof(CleanupRowViewModel.Scan))
            UpdateSelectedTotal();
        if (e.PropertyName == nameof(CleanupRowViewModel.IsChecked) && !_initializing)
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        if (sender is CleanupRowViewModel row && GroupOf(row.Id) is { } group)
            UpdateGroup(group);
    }

    // The group row's text: cleaning → failure → the summed result → scanning →
    // the ticked items' size, or every found item's size when none is ticked.
    private void UpdateGroup(ShaderGroupViewModel? group)
    {
        if (group is null) return;
        var caches = group.Caches;
        string cleaning = _loc.GetString("Str_Maint_Cleaning");
        string scanning = _loc.GetString("Str_Maint_Scanning");
        string readError = _loc.GetString("Str_Maint_ReadError");

        if (caches.Any(c => c.ResultText == cleaning))
            group.DisplayText = cleaning;
        else if (caches.FirstOrDefault(c => c.ResultText.Length > 0 && c.LastResult is null) is { } failed)
            group.DisplayText = failed.ResultText;
        else if (caches.Any(c => c.LastResult is not null))
            group.DisplayText = ResultText(new CleanupResult(
                caches.Sum(c => c.LastResult?.FreedBytes ?? 0), caches.Sum(c => c.LastResult?.Deleted ?? 0), caches.Sum(c => c.LastResult?.Skipped ?? 0)));
        else if (caches.Any(c => c.SizeText == scanning))
            group.DisplayText = scanning;
        else if (caches.All(c => c.Scan is null && c.SizeText.Length == 0))
            group.DisplayText = "";
        else
        {
            var found  = caches.Where(c => c.Scan is { Found: true }).ToList();
            var ticked = found.Where(c => c.IsChecked).ToList();
            group.DisplayText = found.Count > 0 ? SizeText((ticked.Count > 0 ? ticked : found).Sum(c => c.Scan!.Bytes))
                              : caches.Any(c => c.SizeText == readError) ? readError
                              : _loc.GetString("Str_Maint_NotFound");
        }

        var lines = caches.Select(c => $"{c.Name}: {c.DisplayText}");
        string head = group.IsBlocked ? _loc.GetString("Str_Maint_BlockedGame") : _loc.GetString(group.TipKey);
        group.Tip = head + Environment.NewLine + Environment.NewLine + string.Join(Environment.NewLine, lines);
    }

    private void UpdateSelectedTotal()
    {
        SelectedBytes = Rows.Where(r => r.IsChecked && r.CanClean).Sum(r => r.Scan!.Bytes);
        CleanButtonText = string.Format(CultureInfo.CurrentCulture, _loc.GetString("Str_Maint_CleanSelected"), SizeText(SelectedBytes));
        CleanSelectedCommand.NotifyCanExecuteChanged();
    }

    // ── Tab activation and scanning ──────────────────────────────────────────

    partial void OnIsActiveChanged(bool value)
    {
        if (value)
        {
            if (!IsCleaning) _ = RefreshAsync();   // a running clean rescans by itself when done
        }
        else
        {
            _scanCts?.Cancel();
            IsRepairArmed = false;
        }
    }

    // No scan while cleaning (spec §4.6).
    private bool CanRescan() => !IsCleaning;

    [RelayCommand(CanExecute = nameof(CanRescan))] private Task RescanAsync() => RefreshAsync();

    /// <summary>A listed game started or closed: locks or unlocks the rows that wait for it, without a scan.</summary>
    internal void UpdateGameBlock()
    {
        if (IsCleaning) return;   // the clean asks before each row and rescans at its end
        bool gameRunning = AnyGameRunning();
        foreach (var row in Rows)
        {
            bool blocked = gameRunning && row.Target.BlockedWhileGameRuns;
            if (row.IsBlocked == blocked) continue;
            row.IsBlocked = blocked;
            row.Tip = RowTip(row);
        }
    }

    private string RowTip(CleanupRowViewModel row) =>
        _loc.GetString(row.IsBlocked ? "Str_Maint_BlockedGame" : "Str_CleanTip_" + row.Id);

    internal async Task RefreshAsync(bool keepResults = false)
    {
        _scanCts?.Cancel();
        _scanCts?.Dispose();
        var cts = _scanCts = new CancellationTokenSource();
        RefreshInfo();
        RefreshHistory();
        bool gameRunning = AnyGameRunning();
        var work = Rows.Select(r => ScanRowAsync(r, gameRunning, keepResults, cts.Token)).ToList();
        work.Add(ScanDownloadsAsync(cts.Token));
        try { await Task.WhenAll(work); }
        catch (OperationCanceledException) { }
    }

    private async Task ScanRowAsync(CleanupRowViewModel row, bool gameRunning, bool keepResults, CancellationToken ct)
    {
        row.IsBlocked = gameRunning && row.Target.BlockedWhileGameRuns;
        if (!keepResults) { row.ResultText = ""; row.LastResult = null; }
        row.SizeText = _loc.GetString("Str_Maint_Scanning");
        try
        {
            var scan = await row.Target.ScanAsync(ct);
            ct.ThrowIfCancellationRequested();
            row.Scan = scan;
            row.SizeText = scan.Found ? SizeText(scan.Bytes) : _loc.GetString("Str_Maint_NotFound");
        }
        catch (OperationCanceledException)
        {
            // Only the current scan clears the row (the tab was left). A scan a
            // newer one replaced (Rescan pressed twice, the Recycle Bin's shell
            // query ignoring cancellation) must not blank the newer result.
            if (_scanCts is { } current && current.Token == ct) row.SizeText = "";
            throw;
        }
        catch (Exception ex)
        {
            Logger.Warn($"Cleanup scan {row.Id} failed: {ex.Message}");
            row.Scan = null;
            row.SizeText = _loc.GetString("Str_Maint_ReadError");
        }
        row.Tip = RowTip(row);
    }

    private async Task ScanDownloadsAsync(CancellationToken ct)
    {
        try
        {
            var scan = await _downloads.ScanAsync(ct);
            ct.ThrowIfCancellationRequested();
            DownloadsSizeText = scan is { Found: true } ? SizeText(scan.Bytes) : _loc.GetString("Str_Maint_NotFound");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Logger.Warn($"Downloads scan failed: {ex.Message}");
            DownloadsSizeText = _loc.GetString("Str_Maint_ReadError");
        }
    }

    private void RefreshInfo()
    {
        var plan = _info.GetPowerPlan();
        PowerPlanText = plan?.Name ?? _loc.GetString("Str_Maint_PowerUnknown");
        var files = _info.GetPageFiles() ?? [];
        PageFileText = files.Count == 0
            ? _loc.GetString("Str_Maint_PageFileOff")
            : string.Join(" · ", files.Select(f => string.Format(CultureInfo.CurrentCulture, _loc.GetString("Str_Maint_PageFileFormat"),
                  f.Drive, MainViewModel.FormatSize(f.TotalMb),
                  _loc.GetString(f.SystemManaged ? "Str_Maint_SystemManaged" : "Str_Maint_Custom"),
                  MainViewModel.FormatSize(f.InUseMb))));

        // Gaming rows: state + visual tone; the buttons open Windows' own pages.
        string OnOff(bool on) => _loc.GetString(on ? "Str_Maint_On" : "Str_Maint_Off");
        if (_info.GetGamingInfo() is { } gaming)
        {
            HagsText            = gaming.Hags is { } hags ? OnOff(hags) : _loc.GetString("Str_Maint_WindowsDefault");
            HagsTone            = gaming.Hags switch { true => SettingTone.Good, false => SettingTone.Attention, _ => SettingTone.Neutral };

            RecordingText       = OnOff(gaming.BackgroundRecording);
            RecordingTone       = gaming.BackgroundRecording ? SettingTone.Attention : SettingTone.Good;

            MemoryIntegrityText = OnOff(gaming.MemoryIntegrity);
            MemoryIntegrityTone = gaming.MemoryIntegrity ? SettingTone.Attention : SettingTone.Neutral;

            VbsText             = OnOff(gaming.VbsEnabled);
            VbsTone             = gaming.VbsEnabled ? SettingTone.Attention : SettingTone.Neutral;

            WindowedOptText     = gaming.WindowedGameOptimization is { } winOpt ? OnOff(winOpt) : _loc.GetString("Str_Maint_WindowsDefault");
            WindowedOptTone     = gaming.WindowedGameOptimization switch { true => SettingTone.Good, false => SettingTone.Attention, _ => SettingTone.Neutral };

            GameModeText        = OnOff(gaming.GameMode);
            GameModeTone        = gaming.GameMode ? SettingTone.Good : SettingTone.Attention;
        }
        else
        {
            HagsText = RecordingText = MemoryIntegrityText = VbsText = WindowedOptText = GameModeText = _loc.GetString("Str_Maint_PowerUnknown");
            HagsTone = RecordingTone = MemoryIntegrityTone = VbsTone = WindowedOptTone = GameModeTone = SettingTone.Neutral;
        }
        var mode = _info.GetPowerMode();
        PowerModeText = _loc.GetString(mode switch
        {
            PowerMode.BestPerformance     => "Str_Maint_PowerBest",
            PowerMode.Balanced            => "Str_Maint_PowerBalanced",
            PowerMode.BestPowerEfficiency => "Str_Maint_PowerEfficient",
            PowerMode.NotOnThisPlan       => "Str_Maint_PowerNotOnPlan",
            PowerMode.BetterBattery       => "Str_Maint_PowerBetterBattery",
            PowerMode.BetterPerformance   => "Str_Maint_PowerBetterPerf",
            PowerMode.NotAvailable        => "Str_Maint_PowerNotAvailable",
            _                             => "Str_Maint_PowerUnknown",
        });
        PowerModeTone = mode switch
        {
            PowerMode.BestPerformance or PowerMode.BetterPerformance   => SettingTone.Good,
            PowerMode.BestPowerEfficiency or PowerMode.BetterBattery   => SettingTone.Attention,
            _                                                          => SettingTone.Neutral,
        };
    }

    // ── Cleaning ─────────────────────────────────────────────────────────────

    private bool CanCleanSelected() => !IsCleaning && Rows.Any(r => r.IsChecked && r.CanClean);

    [RelayCommand(CanExecute = nameof(CanCleanSelected))]
    private async Task CleanSelectedAsync() =>
        await CleanRowsAsync(Rows.Where(r => r.IsChecked && r.CanClean).ToList(), "Str_Status_CleanDone");

    // Cleans the given rows one after the other, records each in the history,
    // says the total in the status line ("doneKey"), then rescans if the tab is shown.
    private async Task<long> CleanRowsAsync(IReadOnlyList<CleanupRowViewModel> rows, string doneKey)
    {
        _resultCts?.Cancel();   // results of an earlier clean are replaced now
        IsCleaning = true;
        _scanCts?.Cancel();
        var stats = Stats;
        long total = 0;
        bool cleanedAny = false;
        try
        {
            foreach (var row in rows)
            {
                // Asked again here: a game may have been started since the scan.
                if (row.Target.BlockedWhileGameRuns && AnyGameRunning())
                {
                    row.IsBlocked = true;
                    row.Tip = RowTip(row);
                    Logger.Info($"Cleanup {row.Id}: skipped, a game runs");
                    continue;
                }
                cleanedAny = true;
                row.LastResult = null;
                row.ResultText = _loc.GetString("Str_Maint_Cleaning");
                try
                {
                    var result = await row.Target.CleanAsync(CancellationToken.None);
                    total += result.FreedBytes;
                    row.LastResult = result;
                    row.ResultText = ResultText(result);
                    if (result.Deleted > 0 || result.Skipped > 0 || result.FreedBytes > 0)
                        stats.Add(new CleanupRecord(Now(), row.Id, result.FreedBytes, result.Skipped));
                    Logger.Info($"Cleanup {row.Id}: freed {result.FreedBytes / (1024 * 1024)} MB, {result.Deleted} deleted, {result.Skipped} skipped");
                }
                catch (Exception ex)
                {
                    Logger.Warn($"Cleanup {row.Id} failed: {ex.Message}");
                    row.ResultText = string.Format(CultureInfo.CurrentCulture, _loc.GetString("Str_Maint_ResultFailed"), ex.Message);
                }
            }
            _store.Save(stats);
            RefreshHistory();
            StatusRequested?.Invoke(this, cleanedAny
                ? string.Format(CultureInfo.CurrentCulture, _loc.GetString(doneKey), SizeText(total))
                : _loc.GetString("Str_Maint_BlockedGame"));
        }
        finally { IsCleaning = false; }
        // Rescan only while the tab is shown: selecting it again scans anyway,
        // and nothing should run while it is not shown.
        if (IsActive) await RefreshAsync(keepResults: true);
        _ = ClearResultsLaterAsync();
        return total;
    }

    // ── Auto maintenance ─────────────────────────────────────────────────────
    // A dialog with a "safe" section (ticked) and a "review" section (unticked),
    // and the option to run the safe section by itself: the first time the app
    // starts after N calendar days. Nothing runs in the background.

    /// <summary>The "every ..." menu: days between automatic runs.</summary>
    public IReadOnlyList<int> AutoCleanIntervals { get; } = [1, 7, 14, 30];
    private const int AutoCleanDefaultDays = 7;

    public ObservableCollection<AutoItemViewModel> AutoSafeItems   { get; } = [];
    public ObservableCollection<AutoItemViewModel> AutoReviewItems { get; } = [];

    [ObservableProperty] private bool   _isAutoVisible;
    [ObservableProperty] private long   _autoSelectedBytes;
    [ObservableProperty] private string _autoCleanButtonText = "";

    [ObservableProperty] private bool _autoCleanEnabled;
    [ObservableProperty] private int  _autoCleanIntervalDays = AutoCleanDefaultDays;

    /// <summary>The day the interval counts from: the last run, or the day it was switched on (local time).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AutoCleanNextText))]
    private DateTime? _autoCleanLastRun;

    public DateTime? AutoCleanLastRunUtc => AutoCleanLastRun?.ToUniversalTime();

    /// <summary>"Next: 9 Nov 2026, when the app starts" while it is switched on.</summary>
    public string AutoCleanNextText => AutoCleanEnabled && AutoCleanLastRun is { } last
        ? string.Format(CultureInfo.CurrentCulture, _loc.GetString("Str_Auto_Next"),
                        last.Date.AddDays(AutoCleanIntervalDays).ToString("d", CultureInfo.CurrentCulture))
        : "";

    /// <summary>Called by MainViewModel with the saved settings; applying them never saves.</summary>
    public void InitializeAuto(bool enabled, int intervalDays, DateTime? lastRunUtc)
    {
        _initializing = true;
        try
        {
            AutoCleanEnabled      = enabled;
            AutoCleanIntervalDays = AutoCleanIntervals.Contains(intervalDays) ? intervalDays : AutoCleanDefaultDays;
            AutoCleanLastRun      = lastRunUtc is { } utc
                ? (utc.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(utc, DateTimeKind.Utc) : utc).ToLocalTime()
                : null;
        }
        finally { _initializing = false; }
        OnPropertyChanged(nameof(AutoCleanNextText));
    }

    partial void OnAutoCleanEnabledChanged(bool value)
    {
        OnPropertyChanged(nameof(AutoCleanNextText));
        if (_initializing) return;
        // Switching it on starts the interval today: nothing is cleaned until it has passed.
        if (value) AutoCleanLastRun = Now();
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    partial void OnAutoCleanIntervalDaysChanged(int value)
    {
        OnPropertyChanged(nameof(AutoCleanNextText));
        if (_initializing) return;
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Due on the calendar day N days after the last run, not N x 24 hours: "every week" means the same weekday.</summary>
    internal static bool IsAutoDue(bool enabled, int days, DateTime? lastRun, DateTime now) =>
        enabled && lastRun is { } last && now.Date >= last.Date.AddDays(days);

    internal bool IsAutoDueNow => IsAutoDue(AutoCleanEnabled, AutoCleanIntervalDays, AutoCleanLastRun, Now());

    /// <summary>Raised after an unattended run that freed something (bytes freed).</summary>
    public event EventHandler<long>? AutoCleaned;

    /// <summary>
    /// Runs the safe cleanups when they are due, once. Skipped while a game
    /// runs or a clean is already going (it is due again at the next start).
    /// </summary>
    internal async Task<bool> RunAutoIfDueAsync()
    {
        if (IsCleaning || !IsAutoDueNow) return false;
        if (AnyGameRunning())
        {
            Logger.Info("Auto maintenance: a game runs, waiting for the next start");
            return false;
        }

        var rows = CleanupTargetIds.AutoSafe.Select(id => Rows.FirstOrDefault(r => r.Id == id)).OfType<CleanupRowViewModel>().ToList();
        Logger.Info($"Auto maintenance: cleaning {rows.Count} safe item(s)");
        long freed = await CleanRowsAsync(rows, "Str_Status_AutoCleanDone");
        AutoCleanLastRun = Now();
        SettingsChanged?.Invoke(this, EventArgs.Empty);
        if (freed > 0) AutoCleaned?.Invoke(this, freed);
        return true;
    }

    [RelayCommand]
    private async Task OpenAutoAsync()
    {
        AutoSafeItems.Clear();
        AutoReviewItems.Clear();
        foreach (string id in CleanupTargetIds.AutoSafe)
            if (Rows.FirstOrDefault(r => r.Id == id) is { } row) AutoSafeItems.Add(NewAutoItem(row, safe: true));
        foreach (string id in CleanupTargetIds.AutoReview)
            if (Rows.FirstOrDefault(r => r.Id == id) is { } row) AutoReviewItems.Add(NewAutoItem(row, safe: false));
        UpdateAutoTotal();
        IsAutoVisible = true;
        await RefreshAsync(keepResults: true);
    }

    [RelayCommand]
    private void CloseAuto()
    {
        IsAutoVisible = false;
        foreach (var item in AutoSafeItems.Concat(AutoReviewItems)) item.Dispose();
        AutoSafeItems.Clear();
        AutoReviewItems.Clear();
    }

    private AutoItemViewModel NewAutoItem(CleanupRowViewModel row, bool safe) => new(row, isChecked: safe, UpdateAutoTotal);

    private void UpdateAutoTotal()
    {
        var ticked = AutoSafeItems.Concat(AutoReviewItems).Where(i => i.IsChecked && i.CanClean).ToList();
        AutoSelectedBytes = ticked.Sum(i => i.Row.Scan!.Bytes);
        AutoCleanButtonText = string.Format(CultureInfo.CurrentCulture, _loc.GetString("Str_Maint_CleanSelected"), SizeText(AutoSelectedBytes));
        CleanAutoCommand.NotifyCanExecuteChanged();
    }

    private bool CanCleanAuto() => !IsCleaning && AutoSafeItems.Concat(AutoReviewItems).Any(i => i.IsChecked && i.CanClean);

    [RelayCommand(CanExecute = nameof(CanCleanAuto))]
    private async Task CleanAutoAsync() =>
        await CleanRowsAsync(AutoSafeItems.Concat(AutoReviewItems).Where(i => i.IsChecked && i.CanClean).Select(i => i.Row).ToList(),
                             "Str_Status_CleanDone");

    // "6 MB freed" stays a few seconds, then the rows show their new size.
    // A one-shot wait after a clean, not a timer; a newer clean restarts it.
    private static readonly TimeSpan ResultShowTime = TimeSpan.FromSeconds(4);
    private CancellationTokenSource? _resultCts;

    /// <summary>The wait before results are cleared (tests replace it).</summary>
    internal Func<TimeSpan, CancellationToken, Task> ResultDelay { get; set; } = Task.Delay;

    private async Task ClearResultsLaterAsync()
    {
        _resultCts?.Cancel();
        _resultCts?.Dispose();
        var cts = _resultCts = new CancellationTokenSource();
        try { await ResultDelay(ResultShowTime, cts.Token); }
        catch (OperationCanceledException) { return; }
        foreach (var row in Rows)
        {
            row.ResultText = "";
            row.LastResult = null;
        }
    }

    private string ResultText(CleanupResult r)
    {
        string text = string.Format(CultureInfo.CurrentCulture, _loc.GetString("Str_Maint_ResultFreed"), SizeText(r.FreedBytes));
        if (r.Skipped > 0)
            text += " · " + string.Format(CultureInfo.CurrentCulture, _loc.GetString("Str_Maint_ResultSkipped"), r.Skipped);
        return text;
    }

    // ── Windows tools ────────────────────────────────────────────────────────

    [RelayCommand]
    private void OpenTool(SystemTool tool)
    {
        if (tool == SystemTool.RepairSystemFiles && !IsRepairArmed) { IsRepairArmed = true; return; }
        IsRepairArmed = false;
        if (!_tools.Launch(tool))
            StatusRequested?.Invoke(this, string.Format(CultureInfo.CurrentCulture, _loc.GetString("Str_Status_ToolFailed"), tool));
    }

    // ── Downloads dialog ─────────────────────────────────────────────────────

    [RelayCommand]
    private async Task OpenDownloadsAsync()
    {
        var dialog = new DownloadsViewModel(_downloads, _loc, OnDownloadsMoved);
        DownloadsDialog = dialog;
        await dialog.LoadAsync();
    }

    [RelayCommand]
    private void CloseDownloads()
    {
        DownloadsDialog?.Dispose();
        DownloadsDialog = null;
        if (IsActive) _ = RefreshAsync(keepResults: true);
    }

    private void OnDownloadsMoved(long bytes, int moved, int failed)
    {
        if (moved == 0) return;
        Stats.Add(new CleanupRecord(Now(), CleanupTargetIds.Downloads, bytes, failed));
        _store.Save(Stats);
        RefreshHistory();
    }

    // ── History ──────────────────────────────────────────────────────────────

    private CleanupStats Stats => _stats ??= _store.Load();

    [RelayCommand] private void ShowHistory() { RefreshHistory(); IsHistoryVisible = true; }
    [RelayCommand] private void CloseHistory() { IsHistoryVisible = false; IsResetArmed = false; }

    [RelayCommand]
    private void ResetHistory()
    {
        if (!IsResetArmed) { IsResetArmed = true; return; }
        IsResetArmed = false;
        _stats = new CleanupStats();
        _store.Save(_stats);
        RefreshHistory();
        Logger.Info("Cleanup history reset");
    }

    public string StatsTodayFreed => SizeText(Stats.LastDays(1, Now()).FreedBytes);
    public string StatsTodayCount => CountText(Stats.LastDays(1, Now()).Count);
    public string StatsWeekFreed  => SizeText(Stats.LastDays(7, Now()).FreedBytes);
    public string StatsWeekCount  => CountText(Stats.LastDays(7, Now()).Count);
    public string StatsAllFreed   => SizeText(Stats.AllTime.FreedBytes);
    public string StatsAllCount   => CountText(Stats.AllTime.Count);
    public string FreedSoFarText  => string.Format(CultureInfo.CurrentCulture, _loc.GetString("Str_Maint_FreedSoFar"), StatsAllFreed);

    /// <summary>"NVIDIA shader cache 3.4 GB (2) · Temporary files (user) 1.1 GB (5)", targets with cleanups only.</summary>
    public string ByTargetText => string.Join(" · ", Stats.ByTarget
        .Where(kv => kv.Value.Count > 0)
        .OrderByDescending(kv => kv.Value.FreedBytes)
        .Select(kv => $"{TargetName(kv.Key)} {SizeText(kv.Value.FreedBytes)} ({kv.Value.Count})"));

    internal const double TargetBarMaxHeight = 40;

    /// <summary>
    /// All-time chart (like the purge history's week): one bar per item ever
    /// cleaned, the shader caches as one bar, largest first; heights relative
    /// to the largest, which is highlighted.
    /// </summary>
    public IReadOnlyList<TargetBar> TargetBars
    {
        get
        {
            var groups = Stats.ByTarget
                .Where(kv => kv.Value.Count > 0)
                .GroupBy(kv => ShaderIds.Contains(kv.Key) ? "shader" : kv.Key)
                .Select(g => (Key: g.Key, Bytes: g.Sum(kv => kv.Value.FreedBytes), Count: g.Sum(kv => kv.Value.Count)))
                .OrderByDescending(g => g.Bytes)
                .ToList();
            if (groups.Count == 0) return [];
            long max = Math.Max(1, groups[0].Bytes);
            return groups.Select((g, i) => new TargetBar(
                _loc.GetString("Str_CleanShort_" + g.Key),
                // An item that was cleaned never gets a bar too thin to see.
                Math.Max(3, Math.Round(TargetBarMaxHeight * g.Bytes / max)),
                i == 0,
                string.Format(CultureInfo.CurrentCulture, _loc.GetString("Str_MHist_BarTip"),
                    _loc.GetString(g.Key == "shader" ? "Str_Clean_shader-caches" : "Str_Clean_" + g.Key),
                    SizeText(g.Bytes), CountText(g.Count))))
                .ToList();
        }
    }

    private void RefreshHistory()
    {
        History.Clear();
        foreach (var r in Stats.Recent) History.Add(RowFor(r));
        foreach (var p in new[] { nameof(StatsTodayFreed), nameof(StatsTodayCount), nameof(StatsWeekFreed), nameof(StatsWeekCount),
                                  nameof(StatsAllFreed), nameof(StatsAllCount), nameof(FreedSoFarText), nameof(ByTargetText),
                                  nameof(TargetBars) })
            OnPropertyChanged(p);
    }

    private CultureInfo DateCulture => CultureInfo.GetCultureInfo(_loc.CurrentLanguage == Language.Turkish ? "tr-TR" : "en-US");

    private CleanupHistoryRow RowFor(CleanupRecord r)
    {
        string time = r.At.Date == Now().Date ? r.At.ToString("HH:mm", DateCulture) : r.At.ToString("d MMM HH:mm", DateCulture);
        string what = TargetName(r.TargetId);
        if (r.Skipped > 0) what += " · " + string.Format(CultureInfo.CurrentCulture, _loc.GetString("Str_Maint_ResultSkipped"), r.Skipped);
        return new CleanupHistoryRow(r, time, what, SizeText(r.FreedBytes));
    }

    private string CountText(int count) =>
        string.Format(CultureInfo.CurrentCulture, _loc.GetString("Str_MHist_Count"), count);

    private string TargetName(string id) => _loc.GetString("Str_Clean_" + id);

    internal void Relabel()
    {
        foreach (var r in Rows)
        {
            r.Name = TargetName(r.Id);
            r.Tip  = _loc.GetString(r.IsBlocked ? "Str_Maint_BlockedGame" : "Str_CleanTip_" + r.Id);
        }
        foreach (var group in AllGroups())
        {
            group.Name     = _loc.GetString(group.NameKey);
            group.Subtitle = _loc.GetString(group.SubtitleKey);
            UpdateGroup(group);
        }
        UpdateSelectedTotal();
        OnPropertyChanged(nameof(RepairButtonText));
        if (_stats is not null) RefreshHistory();
    }

    // ── Context-menu folder shortcuts ────────────────────────────────────────

    internal Func<string, bool, bool> LaunchLocation { get; set; } = OpenLocationInExplorer;

    internal GamingInfo? ReadGamingInfoForDiagnostics()
    {
        try { return _info.GetGamingInfo(); }
        catch { return null; }
    }

    public IReadOnlyList<CleanupLocationAction> GetLocationActions(CleanupRowViewModel row)
    {
        if (row.Target.ShellFolderUri is { } uri)
            return [new(_loc.GetString("Str_Maint_OpenRecycleBin"), uri, IsShellUri: true)];

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var existing = new List<string>();
        foreach (string raw in row.Target.Roots)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string full;
            try { full = Path.GetFullPath(raw); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { continue; }
            if ((Directory.Exists(full) || File.Exists(full)) && seen.Add(full))
                existing.Add(full);
        }

        if (existing.Count == 0) return [];
        if (existing.Count == 1)
            return [new(_loc.GetString("Str_Maint_OpenFolder"), existing[0], IsShellUri: false)];

        return existing.Select(p => new CleanupLocationAction(ShortPathLabel(p), p, IsShellUri: false)).ToList();
    }

    public static IReadOnlyList<CleanupLocationAction> GetGroupLocationActions(ShaderGroupViewModel group)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<CleanupLocationAction>();
        foreach (var row in group.Caches)
        {
            foreach (string raw in row.Target.Roots)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string full;
                try { full = Path.GetFullPath(raw); }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { continue; }
                if ((Directory.Exists(full) || File.Exists(full)) && seen.Add(full))
                    list.Add(new CleanupLocationAction($"{row.Name}: {ShortPathLabel(full)}", full, IsShellUri: false));
            }
        }
        return list;
    }

    private static string ShortPathLabel(string fullPath)
    {
        string trimmed = Path.TrimEndingDirectorySeparator(fullPath);
        string? parent = Path.GetDirectoryName(trimmed);
        string leaf = Path.GetFileName(trimmed);
        if (string.IsNullOrEmpty(parent)) return fullPath;
        string parentLeaf = Path.GetFileName(parent);
        return string.IsNullOrEmpty(parentLeaf) ? fullPath : Path.Combine(parentLeaf, leaf);
    }

    [RelayCommand]
    private void OpenLocation(CleanupLocationAction? action)
    {
        if (action is null) return;
        LaunchLocation(action.Target, action.IsShellUri);
    }

    public CleanupLocationAction? GetDownloadsLocationAction() =>
        _downloads.FolderPath is { Length: > 0 } path
            ? new CleanupLocationAction(_loc.GetString("Str_Maint_OpenFolder"), path, IsShellUri: false)
            : null;

    internal static bool OpenLocationInExplorer(string target, bool isShellUri)
    {
        try
        {
            string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            if (isShellUri)
            {
                if (!string.Equals(target, "shell:RecycleBinFolder", StringComparison.Ordinal))
                    return false;
                using var p = Process.Start(new ProcessStartInfo(explorer, target) { UseShellExecute = false });
                return p is not null;
            }

            string full = Path.GetFullPath(target);
            if (File.Exists(full))
                return DownloadsViewModel.OpenExplorerSelect(full);
            if (!Directory.Exists(full))
                return false;

            using var proc = Process.Start(new ProcessStartInfo(explorer, $"\"{full}\"") { UseShellExecute = false });
            return proc is not null;
        }
        catch (Exception ex)
        {
            Logger.Warn($"OpenLocationInExplorer failed for '{target}': {ex.Message}");
            return false;
        }
    }

    /// <summary>"845 MB", "1.2 GB", "&lt; 1 MB", "0 MB".</summary>
    internal static string SizeText(long bytes) =>
        bytes > 0 && bytes < 1024 * 1024 ? "< 1 MB" : MainViewModel.FormatSize(bytes / (1024 * 1024));

    /// <summary>App exit (the DI container disposes it): stops a running scan.</summary>
    public void Dispose()
    {
        _scanCts?.Cancel();
        _scanCts?.Dispose();
        _scanCts = null;
        _resultCts?.Cancel();
        _resultCts?.Dispose();
        _resultCts = null;
        DownloadsDialog?.Dispose();
    }

    // ── Inert stand-ins ──────────────────────────────────────────────────────

    private sealed class NoInfo : ISystemInfoService
    {
        public PowerPlanInfo? GetPowerPlan() => null;
        public IReadOnlyList<PageFileInfo> GetPageFiles() => [];
        public GamingInfo GetGamingInfo() => new(null, false, false, true);
        public PowerMode GetPowerMode() => PowerMode.Unknown;
    }

    private sealed class NoTools : ISystemToolLauncher
    {
        public bool Launch(SystemTool tool) => false;
    }

    private sealed class NoDownloads : IDownloadsService
    {
        public string? FolderPath => null;
        public Task<CleanupScan> ScanAsync(CancellationToken ct) => Task.FromResult(CleanupScan.NotFound);
        public Task<IReadOnlyList<DownloadEntry>> ListAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<DownloadEntry>>([]);
        public Task<IReadOnlyList<DownloadEntry>> MoveToRecycleBinAsync(IReadOnlyList<DownloadEntry> entries) => Task.FromResult(entries);
    }

    private sealed class InertLocalization : ILocalizationService
    {
        public Language CurrentLanguage => Language.English;
        public void SetLanguage(Language lang) { }
        public string GetString(string key) => key;
        public event EventHandler? LanguageChanged { add { } remove { } }
    }
}
