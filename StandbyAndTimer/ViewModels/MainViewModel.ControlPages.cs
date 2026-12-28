using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using StandbyAndTimer.Core.Models;
using StandbyAndTimer.Services;

namespace StandbyAndTimer.ViewModels;

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    // The pages another program shows of this app (ControlPage): what the
    // window offers, as rows with a kind, a value and an action. A row is
    // described once, with its action next to it, so a page cannot offer what
    // a request may not do, or the other way round. On the UI thread.
    //
    // Left out on purpose: the looks of this app's own window (theme, size),
    // the guide and the wizard.

    private const string MemoryPage = "memory", TimerPage = "timer", GamesPage = "games",
                         MaintenancePage = "maintenance", AppPage = "app";
    private const string PurgeHistoryPage = "purgeHistory", CleanHistoryPage = "cleanHistory", DownloadsPage = "downloads",
                         OpenProgramsPage = "openPrograms", InstalledPage = "installedGames", IgnoredPage = "ignored";
    private const string GamePagePrefix = "game:";

    /// <summary>Longer lists are cut; a client draws every row.</summary>
    internal const int ControlListMax = 100;
    private const int LimitMbMax = 1_048_576;   // 1 TB
    private const int IdleMinutesMax = 1440;

    /// <summary>
    /// A client asks again every few seconds while it shows a page. After this
    /// long without a request the page is opened anew: fresh sizes and lists,
    /// and no ticks left from another time.
    /// </summary>
    internal const long ControlPageKeptMs = 60_000;

    private string? _controlPageId;
    private long    _controlPageSeenMs;
    private InstalledGamesViewModel? _controlPicker;      // own ones: the window's dialogs stay closed
    private DownloadsViewModel?      _controlDownloads;

    /// <summary>For what blocks (a file dialog): runs after the answer is on its way. Tests replace it.</summary>
    internal Action<Action> RunAfterAnswer { get; set; } =
        action => Application.Current?.Dispatcher.InvokeAsync(action, System.Windows.Threading.DispatcherPriority.Background);

    private string T(string key) => _localization.GetString(key);
    private string T(string key, params object[] values) => string.Format(CultureInfo.CurrentCulture, T(key), values);

    // ── Showing a page, pressing a row ──────────────────────────────────────

    internal ControlPage ShowControlPage(string id, bool fromAdmin, string? message = null)
    {
        long now = NowMs();
        bool leftAlone = now - _controlPageSeenMs > ControlPageKeptMs;
        _controlPageSeenMs = now;
        if (id != _controlPageId || leftAlone)
        {
            LeaveControlPage(leftAlone ? "" : id);
            _controlPageId = id;
            EnterControlPage(id);
        }
        // Sizes are only read while the tab counts as shown (also when the
        // window's own tab was left meanwhile).
        if (id == MaintenancePage && !Maintenance.IsActive) Maintenance.IsActive = true;
        return BuildControlPage(id, fromAdmin, message);
    }

    internal async Task<ControlPage> ActOnControlPageAsync(ControlRequest request)
    {
        var row = ShowControlPage(request.Page!, request.FromAdmin).Sections
            .SelectMany(s => s.Rows).FirstOrDefault(r => r.Id == request.Item);
        // Gone, switched off or out of range since the client drew it: it gets
        // the page as it is now.
        if (row is not { Run: { } run, Enabled: true } || !row.Accepts(request.Value))
            return BuildControlPage(_controlPageId!, request.FromAdmin, null);

        Logger.Info($"Control page {request.Page}: {request.Item}");
        string status = StatusMessage, update = Settings.UpdateStatus;
        await run(request.Value ?? "").ConfigureAwait(true);
        string? message = Settings.UpdateStatus != update ? Settings.UpdateStatus
                        : StatusMessage != status         ? StatusMessage
                        : null;
        return ShowControlPage(_controlPageId!, request.FromAdmin, message);
    }

    private void EnterControlPage(string id)
    {
        switch (id)
        {
            case GamesPage:
                InBackground(RefreshMissingGamesAsync(), id);
                break;
            case OpenProgramsPage:
                _controlPicker = new InstalledGamesViewModel(ListOpenPrograms, IsExeListed, _localization,
                    chosen => { OnOpenProgramsChosen(chosen); GoToControlPage(GamesPage); }, openPrograms: true);
                InBackground(_controlPicker.LoadAsync(), id);
                break;
            case InstalledPage:
                _controlPicker = new InstalledGamesViewModel(ScanInstalledGames,
                    c => IsGameAlreadyListed(c.ExecutablePath, c.InstallDirectory, includeIgnored: true), _localization,
                    chosen => { OnInstalledGamesChosen(chosen); GoToControlPage(GamesPage); });
                InBackground(_controlPicker.LoadAsync(), id);
                break;
            case DownloadsPage:
                _controlDownloads = Maintenance.NewDownloads();
                InBackground(_controlDownloads.LoadAsync(), id);
                break;
        }
    }

    private void LeaveControlPage(string next)
    {
        _controlPicker?.Dispose();
        _controlPicker = null;
        _controlDownloads?.Dispose();
        _controlDownloads = null;
        if (_controlPageId == MaintenancePage && next != MaintenancePage && SelectedTab != MaintenanceTab)
            Maintenance.IsActive = false;
    }

    // An action that ends on another page ("Remove", "Add selected").
    private void GoToControlPage(string id)
    {
        LeaveControlPage(id);
        _controlPageId = id;
    }

    // Takes longer than a client waits for an answer: the page says "busy".
    private static void InBackground(Task work, string what) => _ = LogFailureAsync(work, what);

    private static async Task LogFailureAsync(Task work, string what)
    {
        try { await work.ConfigureAwait(true); }
        catch (Exception ex) when (ex is not OperationCanceledException) { Logger.Error($"Control page: {what}", ex); }
    }

    // ── Building ────────────────────────────────────────────────────────────

    private sealed class Rows
    {
        internal List<(string Title, string? Note, List<ControlRow> Rows)> Sections { get; } = [];

        internal void Section(string title, string? note = null) => Sections.Add((title, note, []));
        internal void Add(ControlRow row) => Sections[^1].Rows.Add(row);

        internal void Toggle(string id, string label, bool on, Action<bool> set, string? note = null,
                             string? detail = null, bool enabled = true, bool admin = false) =>
            Add(new(id, ControlRowKind.Toggle, label)
            {
                Value = on ? "true" : "false", Note = note, Detail = detail, Enabled = enabled, Admin = admin,
                Run = Now(v => set(v == "true")),
            });

        internal void Choice(string id, string label, string value, IReadOnlyList<ControlOption> options,
                             Func<string, Task> set, string? note = null) =>
            Add(new(id, ControlRowKind.Choice, label) { Value = value, Options = options, Note = note, Run = set });

        internal void Number(string id, string label, int value, int min, int max, Action<int> set,
                             string? note = null, bool enabled = true) =>
            Add(new(id, ControlRowKind.Number, label.TrimEnd(':', ' '))
            {
                Value = value.ToString(CultureInfo.InvariantCulture), Min = min, Max = max, Note = note, Enabled = enabled,
                Run = Now(v => set(int.Parse(v, CultureInfo.InvariantCulture))),
            });

        internal void Button(string id, string label, string button, Func<Task> press, string? note = null,
                             string? detail = null, string? tone = null, string? confirm = null,
                             bool enabled = true, bool admin = false) =>
            Add(new(id, ControlRowKind.Button, label)
            {
                Button = button, Note = note, Detail = detail, Tone = tone, Confirm = confirm,
                Enabled = enabled, Admin = admin, Run = _ => press(),
            });

        internal void Link(string target, string label, string? detail = null, string? note = null) =>
            Add(new(target, ControlRowKind.Link, label) { Target = target, Detail = detail, Note = note });

        internal void Info(string id, string label, string? detail = null, string? note = null, string? tone = null) =>
            Add(new(id, ControlRowKind.Info, label) { Detail = detail, Note = note, Tone = tone });

        internal static Func<string, Task> Now(Action<string> act) => v => { act(v); return Task.CompletedTask; };
    }

    private static Task Done(Action act) { act(); return Task.CompletedTask; }

    private ControlPage BuildControlPage(string id, bool fromAdmin, string? message)
    {
        var rows = new Rows();
        string? parent = null;
        string title;
        bool busy = false;
        switch (id)
        {
            case TimerPage:        title = T("Str_Control_Timer"); busy = IsTimerVerifying; AddTimerRows(rows); break;
            case GamesPage:        title = T("Str_Control_Games"); AddGamesRows(rows); break;
            case MaintenancePage:  title = T("Str_Tab_Maintenance"); busy = AddMaintenanceRows(rows); break;
            case AppPage:          title = T("Str_Control_App"); busy = AddAppRows(rows); break;
            case PurgeHistoryPage: title = T("Str_History_Title"); parent = MemoryPage; AddPurgeHistoryRows(rows); break;
            case CleanHistoryPage: title = T("Str_MHist_Title"); parent = MaintenancePage; AddCleanHistoryRows(rows); break;
            case DownloadsPage when _controlDownloads is { } downloads:
                title = T("Str_Dl_Title"); parent = MaintenancePage;
                busy = downloads.IsLoading || downloads.IsMoving;
                AddDownloadsRows(rows, downloads);
                break;
            case OpenProgramsPage or InstalledPage when _controlPicker is { } picker:
                title = picker.Title; parent = GamesPage; busy = picker.IsLoading;
                AddPickerRows(rows, picker);
                break;
            case IgnoredPage: title = T("Str_Ignored_Title"); parent = GamesPage; AddIgnoredRows(rows); break;
            default:
                if (id.StartsWith(GamePagePrefix, StringComparison.Ordinal))
                {
                    if (Games.FirstOrDefault(g => GamePageId(g) == id) is { } game)
                    {
                        title = game.DisplayName; parent = GamesPage;
                        AddGameRows(rows, game);
                        break;
                    }
                    // Removed meanwhile, in the window.
                    return ShowControlPage(GamesPage, fromAdmin, message);
                }
                id = _controlPageId = MemoryPage;
                title = T("Str_Control_Memory");
                AddMemoryRows(rows);
                break;
        }

        ControlRow Seen(ControlRow r) => r with { Enabled = r.Enabled && (fromAdmin || !r.Admin), Admin = r.Admin && !fromAdmin };
        return new ControlPage(id, title, parent, busy, message,
            [
                new(MemoryPage, T("Str_Control_Memory")), new(TimerPage, T("Str_Control_Timer")),
                new(GamesPage, T("Str_Control_Games")), new(MaintenancePage, T("Str_Tab_Maintenance")),
                new(AppPage, T("Str_Control_App")),
            ],
            rows.Sections.Where(s => s.Rows.Count > 0)
                .Select(s => new ControlSection(s.Title, s.Note, s.Rows.Select(Seen).ToList())).ToList());
    }

    // A path never leaves the app or comes in: rows and pages use this instead.
    private static string PathId(string path) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant())), 0, 8);

    private static string GamePageId(GameEntry game) => GamePagePrefix + PathId(game.ExecutablePath);

    // ── Memory ──────────────────────────────────────────────────────────────

    private void AddMemoryRows(Rows rows)
    {
        rows.Section(T("Str_Card_PurgeTitle"));
        rows.Button("purge", T("Str_Purge_Button"), T("Str_Control_Clean"), async () => await PurgeForControlAsync(),
            note: $"{ClearableLabel}: {FormatSize(ClearableMb)}");
        rows.Choice("kind", T("Str_Control_PurgeKind"), SelectedPurgeKind.ToString(),
            [
                new(nameof(PurgeKind.Light), T("Str_PurgeKind_Light")),
                new(nameof(PurgeKind.Normal), T("Str_PurgeKind_Normal")),
                new(nameof(PurgeKind.Deep), T("Str_PurgeKind_Deep")),
            ],
            Rows.Now(v =>
            {
                LightPurge = v == nameof(PurgeKind.Light);
                DeepPurge  = v == nameof(PurgeKind.Deep);
            }),
            note: SelectedPurgeKind switch
            {
                PurgeKind.Light => T("Str_Purge_LightDesc"),
                PurgeKind.Deep  => T("Str_Purge_DeepDesc"),
                _               => null,
            });

        rows.Section(T("Str_Control_AutoSection"));
        rows.Toggle("auto", T("Str_Control_AutoPurge"), AutoPurgeEnabled,
            on => { if (AutoPurgeEnabled != on) ToggleAutoPurge(); });
        rows.Choice("unit", T("Str_Control_Unit"), AutoPurgeUsePercent ? "%" : "MB",
            [new("MB", "MB"), new("%", "%")], Rows.Now(v => AutoPurgeUsePercent = v == "%"));
        int max = AutoPurgeUsePercent ? 100 : LimitMbMax;
        rows.Number("standbyLimit", StandbyLimitLabel, StandbyThresholdInput, 0, max, v => StandbyThresholdInput = v, StandbyThresholdTip);
        rows.Number("freeLimit", FreeLimitLabel, FreeThresholdInput, 0, max, v => FreeThresholdInput = v, FreeThresholdTip);
        rows.Button("recommended", T("Str_Control_Recommended"), T("Str_Control_Apply"),
            () => Done(ApplyRecommendedThresholds), note: T("Str_Purge_RecommendTip"));
        rows.Toggle("idleOnly", T("Str_Purge_IdleOnlyLabel"), AutoPurgeIdleOnly, on => AutoPurgeIdleOnly = on);
        rows.Number("idleMinutes", T("Str_Purge_IdleMinutesLabel"), IdleThresholdMinutes, 1, IdleMinutesMax,
            v => IdleThresholdMinutes = v, enabled: AutoPurgeIdleOnly);
        rows.Toggle("onlyInGames", T("Str_Purge_OnlyInGamesLabel"), AutoPurgeOnlyInGames, on => AutoPurgeOnlyInGames = on,
            note: T("Str_Purge_OnlyInGamesTip"));
        rows.Toggle("cooldown", T("Str_System_SmartCooldown"), SystemSettings.AutoPurgeCooldownEnabled,
            on => SystemSettings.AutoPurgeCooldownEnabled = on, note: T("Str_System_SmartCooldownDesc"));
        rows.Number("cooldownSeconds", T("Str_System_SmartCooldownSecTip"), SystemSettings.AutoPurgeCooldownSeconds,
            SystemViewModel.CooldownMinSeconds, SystemViewModel.CooldownMaxSeconds,
            v => SystemSettings.AutoPurgeCooldownSeconds = v, enabled: SystemSettings.AutoPurgeCooldownEnabled);

        rows.Section(T("Str_Control_HistorySection"));
        rows.Link(PurgeHistoryPage, T("Str_History_Title"), StatsAllFreed);
    }

    private void AddPurgeHistoryRows(Rows rows)
    {
        rows.Section(T("Str_Control_TotalSection"), StatsSince);
        rows.Info("today", T("Str_History_Today"), StatsTodayFreed, StatsTodayCount);
        rows.Info("week", T("Str_History_Week"), StatsWeekFreed, StatsWeekCount);
        rows.Info("all", T("Str_History_AllTime"), StatsAllFreed, StatsAllCount);
        rows.Info("byKind", StatsByKind);

        rows.Section(T("Str_History_Recent"));
        for (int i = 0; i < PurgeHistory.Count; i++)
            rows.Info($"recent{i}", PurgeHistory[i].What, PurgeHistory[i].Freed, PurgeHistory[i].Time);
        if (PurgeHistory.Count == 0) rows.Info("empty", T("Str_History_Empty"));
        rows.Button("reset", T("Str_History_Reset"), T("Str_Rename_Reset"), () => Done(() =>
        {
            IsResetArmed = true;   // the client has asked twice
            ResetPurgeHistory();
        }), confirm: T("Str_History_ResetConfirm"));
    }

    // ── Timer ───────────────────────────────────────────────────────────────

    private void AddTimerRows(Rows rows)
    {
        rows.Section(T("Str_Card_TimerTitle"));
        double ms = TimerActive ? ActualTimerMs : _timerService.QueryCurrentMs();
        rows.Add(new("timer", ControlRowKind.Toggle, T("Str_Control_Timer"))
        {
            Value = TimerActive ? "true" : "false",
            Detail = ms.ToString("0.00", CultureInfo.CurrentCulture) + " ms",
            Run = v => SetTimerAsync(v == "true"),
        });
        rows.Choice("target", T("Str_Control_TimerTarget"), IsTimerTargetOneMs ? "1.0" : "0.5",
            [
                new("0.5", 0.5.ToString("0.0", CultureInfo.CurrentCulture) + " ms"),
                new("1.0", 1.0.ToString("0.0", CultureInfo.CurrentCulture) + " ms"),
            ], v => SetTimerTargetAsync(v));
        rows.Choice("lock", T("Str_Control_TimerLock"), TimerLock.ToString(),
            [
                new(nameof(TimerLockMode.Unlocked), T("Str_Control_Unlocked")),
                new(nameof(TimerLockMode.Locked), T("Str_Control_Locked")),
                new(nameof(TimerLockMode.InGame), T("Str_Control_InGame")),
            ],
            v => SetTimerLockAsync(Enum.Parse<TimerLockMode>(v)),
            note: T(TimerLock switch
            {
                TimerLockMode.Locked => "Str_Control_LockedNote",
                TimerLockMode.InGame => "Str_Control_InGameNote",
                _                    => "Str_Control_UnlockedNote",
            }));

        rows.Section(T("Str_Control_PowerSection"));
        rows.Choice("idleOff", T("Str_Settings_TimerIdleOff"),
            Settings.SelectedIdleOffOption.ToString(CultureInfo.InvariantCulture),
            Settings.IdleOffOptions.Select(o => new ControlOption(o.ToString(CultureInfo.InvariantCulture),
                o == 0                                 ? T("Str_IdleOff_Off")
                : o == SettingsViewModel.IdleOffCustom ? T("Str_IdleOff_Custom")
                :                                        T("Str_IdleOff_Minutes", o))).ToList(),
            Rows.Now(v => Settings.SelectedIdleOffOption = int.Parse(v, CultureInfo.InvariantCulture)),
            note: T("Str_Settings_TimerIdleOffDesc"));
        if (Settings.IsIdleOffCustom)
            rows.Number("idleOffMinutes", T("Str_IdleOff_CustomTip"), Settings.TimerIdleOffMinutes, 1,
                SettingsViewModel.IdleOffMaxMinutes, v => Settings.TimerIdleOffMinutes = v);
        rows.Toggle("batteryOff", T("Str_Settings_TimerOffOnBattery"), Settings.TimerOffOnBattery, on => Settings.TimerOffOnBattery = on);

        rows.Section(T("Str_Control_GamesReach"));
        rows.Toggle("global", T("Str_System_GlobalTimer"), SystemSettings.GlobalTimerEnabled,
            on => SystemSettings.GlobalTimerEnabled = on,
            note: SystemSettings.GlobalTimerUnsupported ? T("Str_System_Unsupported")
                : SystemSettings.WriteFailed            ? T("Str_System_WriteFailed")
                : SystemSettings.RestartPending         ? T("Str_System_RestartPending")
                :                                         T("Str_System_GlobalTimerDesc2"),
            enabled: SystemSettings.GlobalTimerSupported, admin: true);

        rows.Section(T("Str_Control_VerifySection"));
        rows.Button("verify", T("Str_Timer_Verify"), T("Str_Control_Measure"),
            () => Done(() => InBackground(RunTimerVerifyAsync(), "timer check")),
            note: T("Str_Timer_VerifyTip"), enabled: !IsTimerVerifying);
        if (IsTimerVerifying) rows.Info("verdict", TimerVerifyVerdictText);
        else if (TimerVerifyResult is not null)
        {
            rows.Info("average", T("Str_TimerVerify_AvgSleep"), TimerVerifyAvgText);
            rows.Info("minMax", T("Str_TimerVerify_MinMax"), TimerVerifyMinMaxText);
            rows.Info("delta", T("Str_TimerVerify_Delta"), TimerVerifyDeltaText);
            rows.Info("verdict", TimerVerifyVerdictText, tone: TimerVerifyTone switch
            {
                "Good" => "good", "Attention" => "attention", _ => null,
            });
        }
    }

    // ── Games ───────────────────────────────────────────────────────────────

    private void AddGamesRows(Rows rows)
    {
        rows.Section(T("Str_Game_Mode"));
        rows.Toggle("gameMode", T("Str_Maint_GameMode"), GameModeEnabled, on => GameModeEnabled = on);
        if (CanUndoRemove)
            rows.Button("undo", UndoRemoveText, T("Str_Ignored_Restore"), () => Done(UndoRemoveGame));

        rows.Section(T("Str_Control_AddSection"));
        rows.Link(OpenProgramsPage, T("Str_Control_AddOpen"), note: T("Str_Open_Subtitle"));
        rows.Link(InstalledPage, T("Str_Control_AddInstalled"), note: T("Str_Scan_Subtitle"));
        rows.Button("addFile", T("Str_Control_AddFile"), T("Str_Maint_Choose"),
            () => Done(() => RunAfterAnswer(AddGame)), note: T("Str_Control_FileDialogNote"));
        if (HasIgnoredGames)
            rows.Link(IgnoredPage, T("Str_Ignored_Title"), IgnoredGamesCount.ToString(CultureInfo.CurrentCulture));

        rows.Section(T("Str_Control_ListSection"));
        rows.Toggle("autoSort", T("Str_Game_MenuAutoSort"), AutoSortGamesByMostPlayed, on => AutoSortGamesByMostPlayed = on);
        foreach (var game in Games.Take(ControlListMax))
        {
            string? state = game.IsRunning ? T("Str_Control_Running") : game.IsMissing ? T("Str_Control_Missing") : null;
            string? count = game.HasLaunchCount ? $"{T("Str_Game_LaunchCountLabel")} {game.LaunchCount}" : null;
            rows.Add(new(GamePageId(game), ControlRowKind.Link, game.DisplayName)
            {
                Target = GamePageId(game), Detail = state, Tone = game.IsRunning ? "good" : game.IsMissing ? "attention" : null,
                Note = game.BoostRefused ? T("Str_Control_BoostRefused") : count,
            });
        }
        if (Games.Count == 0) rows.Info("empty", T("Str_Control_NoGames"));
        AddCutNote(rows, Games.Count);
    }

    private void AddCutNote(Rows rows, int count)
    {
        if (count > ControlListMax) rows.Info("more", T("Str_Control_More", count - ControlListMax));
    }

    private void AddGameRows(Rows rows, GameEntry game)
    {
        rows.Section(T("Str_Control_GameSection"), Path.GetFileName(game.ExecutablePath));
        rows.Button("launch", T("Str_Game_MenuLaunch"), T("Str_Control_Start"), () => Done(() => LaunchGame(game)),
            detail: game.IsRunning ? T("Str_Control_Running") : null, tone: "good", enabled: !game.IsRunning);
        rows.Button("folder", T("Str_Game_MenuOpenFolder"), T("Str_Maint_Open"), () => Done(() => OpenGameFolder(game)));
        rows.Add(new("name", ControlRowKind.Text, T("Str_Control_Name"))
        {
            Value = game.DisplayName, Run = Rows.Now(v => RenameGame(game, v)),
        });
        if (game.HasCustomDisplayName)
            rows.Button("resetName", T("Str_Control_ResetName"), T("Str_Rename_Reset"), () => Done(() => RenameGame(game, null)),
                note: game.DefaultDisplayName);

        rows.Section(T("Str_Control_RulesSection"));
        rows.Choice("priority", T("Str_Game_PriorityLabel"), game.Priority.ToString(),
            GamePriorities.Select(p => new ControlOption(p.ToString(), T("Str_GamePriority_" + p))).ToList(),
            Rows.Now(v => SetGameRule(game, g => g.Priority = Enum.Parse<GamePriority>(v))),
            note: game.BoostRefused ? T("Str_Game_BoostRefusedTip") : null);
        rows.Toggle("timer", T("Str_Game_TimerLabel"), game.TimerInGame, on => SetGameRule(game, g => g.TimerInGame = on),
            note: T("Str_Control_GameTimerNote"));
        rows.Toggle("autoPurge", T("Str_Game_AutoPurgeLabel"), game.AllowAutoPurge, on => SetGameRule(game, g => g.AllowAutoPurge = on),
            note: T("Str_Game_AutoPurgeTip"));
        rows.Choice("purgeOnce", T("Str_Game_PurgeOnceLabel"), PurgeOnceOf(game).ToString(),
            PurgeOnceOptions.Select(p => new ControlOption(p.ToString(), T("Str_PurgeOnce_" + p))).ToList(),
            Rows.Now(v => SetGameRule(game, g => SetPurgeOnce(g, Enum.Parse<PurgeOnceOption>(v)))));

        rows.Section(T("Str_Control_ListSection"));
        int place = Games.IndexOf(game);
        if (place > 0)
            rows.Button("up", T("Str_Control_MoveUp"), T("Str_Control_Move"), () => Done(() => ReorderGame(game, Games[place - 1])));
        if (place < Games.Count - 1)
            rows.Button("down", T("Str_Control_MoveDown"), T("Str_Control_Move"),
                () => Done(() => ReorderGame(game, Games[place + 1], insertAfter: true)));
        rows.Button("remove", T("Str_Game_MenuRemove"), T("Str_Control_Remove"), () => Done(() =>
        {
            RemoveSpecificGame(game);
            GoToControlPage(GamesPage);   // with "undo" on it
        }));
    }

    private void AddPickerRows(Rows rows, InstalledGamesViewModel picker)
    {
        rows.Section(picker.Title, picker.Subtitle);
        if (picker.Message.Length > 0) rows.Info("message", picker.Message);
        foreach (var item in picker.Items.Take(ControlListMax))
            rows.Toggle(PathId(item.ExecutablePath), item.Name, item.IsChecked, on => item.IsChecked = on,
                note: Path.GetFileName(item.ExecutablePath), detail: item.Source);
        AddCutNote(rows, picker.Items.Count);
        if (picker.Items.Count == 0) return;

        rows.Section(T("Str_Control_SelectionSection"));
        rows.Button("all", T("Str_Dl_All"), T("Str_Control_Select"), () => Done(() => picker.SelectAllCommand.Execute(null)));
        rows.Button("none", T("Str_Dl_None"), T("Str_Control_Select"), () => Done(() => picker.SelectNoneCommand.Execute(null)));
        rows.Button("add", T("Str_Scan_AddSelected"), T("Str_Control_Add"), () => Done(() => picker.AddSelectedCommand.Execute(null)),
            note: picker.SelectedText, enabled: picker.AddSelectedCommand.CanExecute(null));
    }

    private void AddIgnoredRows(Rows rows)
    {
        SyncIgnoredGamesView();
        rows.Section(T("Str_Ignored_Title"), T("Str_Ignored_Subtitle"));
        foreach (var item in IgnoredGames.Take(ControlListMax))
            rows.Button(PathId(item.ExecutablePath), item.DisplayName, T("Str_Ignored_Restore"),
                () => Done(() => RestoreIgnoredGame(item.ExecutablePath)));
        AddCutNote(rows, IgnoredGames.Count);
        if (IgnoredGames.Count == 0) rows.Info("empty", T("Str_Ignored_Empty"));
        else rows.Button("clear", T("Str_Ignored_ClearAll"), T("Str_Control_Clean"), () => Done(ClearIgnoredGames),
                confirm: T("Str_History_ResetConfirm"));
    }

    // ── Maintenance ─────────────────────────────────────────────────────────

    /// <summary>True while sizes are read or something is cleaned.</summary>
    private bool AddMaintenanceRows(Rows rows)
    {
        var m = Maintenance;
        string scanning = T("Str_Maint_Scanning");

        void Items(string title, string? note, Func<string, bool> belongs, bool tips)
        {
            rows.Section(title, note);
            foreach (var r in m.Rows.Where(r => belongs(r.Id)))
                rows.Toggle("clean." + r.Id, r.Name, r.IsChecked, on => r.IsChecked = on,
                    note: r.IsBlocked ? T("Str_Maint_BlockedGame") : tips ? r.Tip : null,
                    detail: r.DisplayText, enabled: r.CanClean && !m.IsCleaning);
        }
        Items(T("Str_Auto_SafeTitle"), T("Str_Auto_SafeHint"), CleanupTargetIds.AutoSafe.Contains, tips: false);
        Items(T("Str_Control_ShaderSection"), T("Str_Control_ShaderNote"),
            id => !CleanupTargetIds.AutoSafe.Contains(id) && !CleanupTargetIds.AutoReview.Contains(id), tips: false);
        Items(T("Str_Auto_ReviewTitle"), T("Str_Auto_ReviewHint"), CleanupTargetIds.AutoReview.Contains, tips: true);

        rows.Section(T("Str_Maint_CleanupSection"));
        // Some of the "review" items cannot be brought back.
        bool review = m.Rows.Any(r => r.IsChecked && r.CanClean && CleanupTargetIds.AutoReview.Contains(r.Id));
        rows.Button("cleanSelected", m.CleanButtonText, T("Str_Control_Clean"),
            () => Done(() => InBackground(m.CleanSelectedCommand.ExecuteAsync(null), "clean")),
            detail: m.IsCleaning ? T("Str_Maint_Cleaning") : null,
            confirm: review ? T("Str_History_ResetConfirm") : null,
            enabled: m.CleanSelectedCommand.CanExecute(null), admin: true);
        rows.Button("rescan", T("Str_Control_Sizes"), T("Str_Maint_Rescan"),
            () => Done(() => InBackground(m.RescanCommand.ExecuteAsync(null), "rescan")), enabled: !m.IsCleaning);
        rows.Link(DownloadsPage, T("Str_Dl_Title"), m.DownloadsSizeText, T("Str_Maint_DownloadsHint"));
        rows.Link(CleanHistoryPage, T("Str_MHist_Title"), m.StatsAllFreed);

        rows.Section(T("Str_Control_AutoMaintenance"));
        rows.Toggle("autoClean", T("Str_Auto_Enable"), m.AutoCleanEnabled, on => m.AutoCleanEnabled = on,
            note: m.AutoCleanNextText.Length > 0 ? m.AutoCleanNextText : null, admin: true);
        rows.Choice("autoCleanDays", T("Str_Control_HowOften"), m.AutoCleanIntervalDays.ToString(CultureInfo.InvariantCulture),
            m.AutoCleanIntervals.Select(d => new ControlOption(d.ToString(CultureInfo.InvariantCulture),
                T("Str_Auto_Every_" + d.ToString(CultureInfo.InvariantCulture)))).ToList(),
            Rows.Now(v => m.AutoCleanIntervalDays = int.Parse(v, CultureInfo.InvariantCulture)));

        rows.Section(T("Str_Maint_WindowsSection"));
        void Tool(SystemTool tool, string label, string button, string? detail = null,
                  SettingTone tone = SettingTone.Neutral, string? id = null, string? confirm = null, string? note = null) =>
            rows.Button(id ?? "tool." + tool, T(label), T(button), () => Done(() =>
            {
                m.IsRepairArmed = tool == SystemTool.RepairSystemFiles;   // the client has asked twice
                m.OpenToolCommand.Execute(tool);
            }), note: note, detail: detail,
            tone: tone switch { SettingTone.Good => "good", SettingTone.Attention => "attention", _ => null },
            confirm: confirm, admin: true);
        Tool(SystemTool.PowerOptions,     "Str_Maint_PowerPlan",       "Str_Maint_Change", m.PowerPlanText);
        Tool(SystemTool.PowerSettings,    "Str_Maint_PowerMode",       "Str_Maint_Open", m.PowerModeText, m.PowerModeTone);
        Tool(SystemTool.GameModeSettings, "Str_Maint_GameMode",        "Str_Maint_Open", m.GameModeText, m.GameModeTone);
        Tool(SystemTool.GraphicsSettings, "Str_Maint_Hags",            "Str_Maint_Open", m.HagsText, m.HagsTone);
        Tool(SystemTool.GraphicsSettings, "Str_Maint_WindowedOpt",     "Str_Maint_Open", m.WindowedOptText, m.WindowedOptTone, "windowedOpt");
        Tool(SystemTool.CaptureSettings,  "Str_Maint_Recording",       "Str_Maint_Open", m.RecordingText, m.RecordingTone);
        Tool(SystemTool.CoreIsolation,    "Str_Maint_MemoryIntegrity", "Str_Maint_Open", m.MemoryIntegrityText, m.MemoryIntegrityTone);
        Tool(SystemTool.CoreIsolation,    "Str_Maint_Vbs",             "Str_Maint_Open", m.VbsText, m.VbsTone, "vbs");
        Tool(SystemTool.VirtualMemory,    "Str_Maint_VirtualMemory",   "Str_Maint_Adjust", note: m.PageFileText);

        rows.Section(T("Str_Control_ToolsSection"));
        Tool(SystemTool.OptimizeDrives,    "Str_Maint_OptimizeDrives", "Str_Maint_Open");
        Tool(SystemTool.DiskCleanup,       "Str_Maint_DiskCleanup",    "Str_Maint_Open");
        Tool(SystemTool.RepairSystemFiles, "Str_Maint_Repair",         "Str_Control_Start",
            confirm: T("Str_Maint_RepairConfirm"), note: T("Str_Maint_RepairTip"));

        return m.IsCleaning || m.Rows.Any(r => r.SizeText == scanning);
    }

    private void AddCleanHistoryRows(Rows rows)
    {
        var m = Maintenance;
        rows.Section(T("Str_Control_TotalSection"));
        rows.Info("today", T("Str_History_Today"), m.StatsTodayFreed, m.StatsTodayCount);
        rows.Info("week", T("Str_History_Week"), m.StatsWeekFreed, m.StatsWeekCount);
        rows.Info("all", T("Str_History_AllTime"), m.StatsAllFreed, m.StatsAllCount);
        if (m.ByTargetText.Length > 0) rows.Info("byTarget", T("Str_MHist_ByItem"), note: m.ByTargetText);

        rows.Section(T("Str_MHist_Recent"));
        for (int i = 0; i < m.History.Count; i++)
            rows.Info($"recent{i}", m.History[i].What, m.History[i].Freed, m.History[i].Time);
        if (m.History.Count == 0) rows.Info("empty", T("Str_MHist_Empty"));
        rows.Button("reset", T("Str_History_Reset"), T("Str_Rename_Reset"), () => Done(() =>
        {
            m.IsResetArmed = true;
            m.ResetHistoryCommand.Execute(null);
        }), confirm: T("Str_History_ResetConfirm"));
    }

    private void AddDownloadsRows(Rows rows, DownloadsViewModel d)
    {
        rows.Section(T("Str_Control_SelectionSection"), T("Str_Dl_Subtitle"));
        if (d.Message.Length > 0) rows.Info("message", d.Message);
        if (d.Items.Count > 0)
        {
            rows.Button("none", T("Str_Dl_None"), T("Str_Control_Select"), () => Done(() => d.SelectNoneCommand.Execute(null)));
            // Only while the whole list is on the page: nothing goes to the
            // Recycle Bin that the client did not show.
            if (d.Items.Count <= ControlListMax)
            {
                rows.Button("all", T("Str_Dl_All"), T("Str_Control_Select"), () => Done(() => d.SelectAllCommand.Execute(null)));
                rows.Button("installers", T("Str_Dl_Installers"), T("Str_Control_Select"), () => Done(() => d.SelectInstallersCommand.Execute(null)),
                    note: T("Str_Dl_InstallersTip"));
                rows.Button("old", T("Str_Dl_Old"), T("Str_Control_Select"), () => Done(() => d.SelectOldCommand.Execute(null)),
                    note: T("Str_Dl_OldTip"));
            }
            rows.Button("move", T("Str_Dl_Move"), T("Str_Control_Move"),
                () => Done(() => InBackground(d.MoveCommand.ExecuteAsync(null), "downloads")),
                note: d.SelectedText, enabled: d.MoveCommand.CanExecute(null), admin: true);
        }

        rows.Section(T("Str_Dl_Title"));
        foreach (var item in d.Items.Take(ControlListMax))
            rows.Toggle(PathId(item.Entry.Path), item.Name, item.IsChecked, on => item.IsChecked = on,
                note: item.DateText, detail: item.SizeText, enabled: !d.IsMoving);
        AddCutNote(rows, d.Items.Count);
    }

    // ── The app itself ──────────────────────────────────────────────────────

    /// <summary>True while an update is looked for or downloaded.</summary>
    private bool AddAppRows(Rows rows)
    {
        var s = Settings;
        rows.Section(T("Str_Settings_StartupSection"));
        rows.Toggle("autoStart", T("Str_Settings_LaunchOnStartup"), s.AutoStartEnabled, on => s.AutoStartEnabled = on,
            note: T("Str_Settings_LaunchOnStartupDesc"), admin: true);
        rows.Toggle("closeToTray", T("Str_System_CloseToTray"), SystemSettings.CloseToTrayDirectly,
            on => SystemSettings.CloseToTrayDirectly = on);
        rows.Choice("language", T("Str_Settings_Language"), s.SelectedLanguage.ToString(),
            [new(nameof(Language.English), T("Str_Lang_English")), new(nameof(Language.Turkish), T("Str_Lang_Turkish"))],
            Rows.Now(v => s.SelectedLanguage = Enum.Parse<Language>(v)));

        rows.Section(T("Str_Settings_NotificationsSection"));
        rows.Toggle("notifyPurge", T("Str_Settings_NotifyOnPurge"), s.NotifyOnPurge, on => s.NotifyOnPurge = on);
        rows.Toggle("notifyTimer", T("Str_Settings_NotifyOnTimer"), s.NotifyOnTimerToggle, on => s.NotifyOnTimerToggle = on);
        rows.Toggle("notifyGame", T("Str_Settings_NotifyOnGame"), s.NotifyOnGameDetected, on => s.NotifyOnGameDetected = on);
        rows.Toggle("notifyAutoClean", T("Str_Settings_NotifyOnAutoClean"), s.NotifyOnAutoClean, on => s.NotifyOnAutoClean = on);

        rows.Section(T("Str_Settings_HotkeysSection"), s.HotkeyError.Length > 0 ? s.HotkeyError : null);
        void Hotkey(string id, string label, string value) => rows.Add(new("hotkey." + id, ControlRowKind.Hotkey, T(label))
        {
            Value = value, Run = Rows.Now(v => SetHotkeyFromControl(id, v)),
        });
        Hotkey(SettingsViewModel.HotkeyIdPurge, "Str_Settings_HotkeyPurge", s.PurgeHotkeyText);
        Hotkey(SettingsViewModel.HotkeyIdTimer, "Str_Settings_HotkeyTimer", s.TimerHotkeyText);
        Hotkey(SettingsViewModel.HotkeyIdAutoPurge, "Str_Settings_HotkeyAutoPurge", s.AutoPurgeHotkeyText);

        rows.Section(T("Str_Control_UpdateSection"));
        bool checking = s.CheckUpdateCommand.IsRunning;
        rows.Button("checkUpdate", T("Str_Settings_CheckUpdate"), T("Str_Control_Check"),
            () => Done(() => InBackground(s.CheckUpdateCommand.ExecuteAsync(null), "update check")),
            note: s.UpdateStatus.Length > 0 ? s.UpdateStatus : null, detail: s.CurrentVersion,
            enabled: !checking && s.CheckUpdateCommand.CanExecute(null));
        if (s.IsDownloading)
            rows.Button("cancelUpdate", T("Str_Settings_DownloadInstall"), T("Str_Settings_CancelDownload"),
                () => Done(() => s.CancelDownloadCommand.Execute(null)));
        else if (s.UpdateAvailable)
        {
            foreach (var (line, i) in s.UpdateNotesLines.Select((l, i) => (l, i)).Take(ControlListMax))
                rows.Info($"note{i}", line.Text);
            rows.Button("installUpdate", T("Str_Settings_DownloadInstall"), T("Str_Control_Start"),
                () => Done(() => InBackground(s.DownloadAndInstallCommand.ExecuteAsync(null), "update")),
                confirm: T("Str_History_ResetConfirm"), enabled: s.DownloadAndInstallCommand.CanExecute(null), admin: true);
        }
        rows.Toggle("updateOnStart", T("Str_Settings_CheckUpdateOnStartup"), s.UpdateCheckEnabled, on => s.UpdateCheckEnabled = on);
        rows.Toggle("beta", T("Str_Settings_BetaChannel"), s.IncludeBetaUpdates, on => s.IncludeBetaUpdates = on,
            note: T("Str_Settings_BetaChannelTip"));

        rows.Section(T("Str_Settings_BackupSection"));
        rows.Button("export", T("Str_Settings_Export"), T("Str_Maint_Choose"),
            () => Done(() => RunAfterAnswer(() => s.ExportSettingsCommand.Execute(null))), note: T("Str_Control_FileDialogNote"));
        rows.Button("import", T("Str_Settings_Import"), T("Str_Maint_Choose"),
            () => Done(() => RunAfterAnswer(() => s.ImportSettingsCommand.Execute(null))), note: T("Str_Control_FileDialogNote"));
        rows.Button("report", T("Str_Settings_ReportCopy"), T("Str_Control_Copy"),
            () => Done(() => InBackground(s.CopyDiagnosticsCommand.ExecuteAsync(null), "report")),
            detail: s.DiagnosticsCopied ? T("Str_Settings_ReportCopied") : null, tone: "good");
        rows.Button("logs", T("Str_Settings_OpenLog"), T("Str_Maint_Open"), () => Done(() => s.OpenLogFolderCommand.Execute(null)));
        rows.Button("resetDefaults", T("Str_Settings_ResetDefaults"), T("Str_Rename_Reset"), () => Done(() =>
        {
            s.IsResetDefaultsArmed = true;
            s.ResetDefaultsCommand.Execute(null);
        }), note: T("Str_Control_ResetNote"), confirm: T("Str_Settings_ResetConfirm"));

        return checking || s.IsDownloading;
    }

    // Start, finish and, if the combo was refused, end the recording in one
    // go: it releases every hotkey, and a client that goes away in the middle
    // would leave them released.
    private void SetHotkeyFromControl(string id, string text)
    {
        var binding = HotkeyBinding.Parse(text) ?? new HotkeyBinding(0, 0);
        Settings.StartHotkeyRecordingCommand.Execute(id);
        Settings.CompleteHotkeyRecording(binding.Modifiers, binding.VirtualKey);
        string error = Settings.HotkeyError;
        Settings.CancelHotkeyRecording();
        if (error.Length > 0) Settings.HotkeyError = error;
    }
}
