using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using StandbyAndTimer.Core.Interfaces;
using StandbyAndTimer.Core.Models;
using StandbyAndTimer.Services;

namespace StandbyAndTimer.ViewModels;

public sealed partial class SettingsViewModel : ObservableObject
{
    // Cached so we don't allocate a fresh options instance on every export.
    private static readonly JsonSerializerOptions ExportJsonOptions =
        new() { WriteIndented = true };

    // Number of log lines surfaced in the in-panel viewer. 100 is enough
    // context to triage a hiccup without making the box itself a scroll-fest;
    // the full log lives on disk and Open Log Folder still surfaces it.
    private const int LogTailLines = 100;

    private readonly IAutoStartService    _autoStartService;
    private readonly ILocalizationService _localization;
    private readonly ISettingsService     _settingsService;
    private readonly IUpdateService       _updateService;
    private readonly IThemeService        _themeService;
    private readonly ILogTailReader       _logTailReader;

    // Monotonically increases on every LoadLogTailAsync entry. After the
    // async read returns, the result is published to RecentLogs only if
    // the captured ticket still matches — this guarantees a slow read
    // that started first can never clobber a faster, newer one. Using a
    // counter (rather than a CancellationTokenSource field) keeps this
    // type Disposable-free, which the SettingsViewModel singleton
    // lifetime makes appropriate.
    private int _logReadTicket;

    private bool _isInitializing;

    [ObservableProperty] private bool     _isOpen;
    [ObservableProperty] private bool     _autoStartEnabled;
    [ObservableProperty] private bool     _updateCheckEnabled = true;
    [ObservableProperty] private bool     _includeBetaUpdates;
    [ObservableProperty] private Language _selectedLanguage = Language.English;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustomThemeSelected))]
    private Theme    _selectedTheme    = Theme.Dark;
    /// <summary>MainWindow follows this one (PropertyChanged) and resizes itself.</summary>
    [ObservableProperty] private WindowSize _selectedWindowSize = WindowSize.Compact;
    [ObservableProperty] private bool     _isCustomThemeVisible;
    [ObservableProperty] private string   _customAccentHex      = CustomThemePalette.DefaultHex;
    [ObservableProperty] private string   _customAccentHexInput = CustomThemePalette.DefaultHex;
    [ObservableProperty] private int      _customAccentR        = 0x25;
    [ObservableProperty] private int      _customAccentG        = 0x63;
    [ObservableProperty] private int      _customAccentB        = 0xEB;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustomThemeDarkBase))]
    private bool _customThemePureBlack = true;
    private bool _syncingCustomColor;

    public bool IsCustomThemeSelected => SelectedTheme == Theme.Custom;
    public bool IsCustomThemeDarkBase => !CustomThemePureBlack;

    public string[] CustomAccentPresets { get; } =
    [
        "#2563EB", "#00D4FF", "#22D399", "#B8F03A",
        "#FACC15", "#FF7A1A", "#FF3B3B", "#E02424",
        "#EC4899", "#A855F7", "#6366F1", "#E2E8F0",
    ];
    [ObservableProperty] private string   _updateStatus = string.Empty;
    [ObservableProperty] private string   _recentLogs   = string.Empty;
    [ObservableProperty] private bool     _notifyOnPurge        = true;
    [ObservableProperty] private bool     _notifyOnTimerToggle  = true;
    [ObservableProperty] private bool     _notifyOnGameDetected = true;
    [ObservableProperty] private bool     _notifyOnAutoClean    = true;
    // Two-press "Reset defaults": the first press arms it (the button asks "Sure?"),
    // the second one resets. Leaving the Settings tab disarms it.
    [ObservableProperty] private bool     _isResetDefaultsArmed;
    [ObservableProperty] private string   _purgeHotkeyText      = "Ctrl+Alt+P";
    [ObservableProperty] private string   _timerHotkeyText      = "Ctrl+Alt+T";
    [ObservableProperty] private string   _autoPurgeHotkeyText  = "Ctrl+Alt+O";

    // "Turn the timer off when idle". One picker: Off, 5 / 10 / 15 min, or
    // Custom, which shows a minutes box. Enabled + minutes are what is
    // stored; the picker is derived from them.
    public const int IdleOffCustom = -1;
    internal const int IdleOffMaxMinutes = 240;
    public int[] IdleOffOptions { get; } = [0, 5, 10, 15, IdleOffCustom];

    [ObservableProperty] private bool _timerIdleOffEnabled;
    [ObservableProperty] private int  _timerIdleOffMinutes = 10;
    [ObservableProperty] private bool _timerOffOnBattery;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdleOffCustom))]
    private int _selectedIdleOffOption;

    public bool IsIdleOffCustom => SelectedIdleOffOption == IdleOffCustom;

    internal static int IdleOffOptionFor(bool enabled, int minutes) =>
        !enabled ? 0 : minutes is 5 or 10 or 15 ? minutes : IdleOffCustom;

    // Hotkey rebinding. RecordingHotkeyId is the id being recorded (one of
    // HotkeyIds) or null; HotkeyError is shown under the Hotkeys group and
    // cleared when a new recording starts.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRecordingPurge), nameof(IsRecordingTimer), nameof(IsRecordingAutoPurge))]
    private string? _recordingHotkeyId;

    [ObservableProperty] private string   _hotkeyError          = string.Empty;

    public const string HotkeyIdPurge     = "purge";
    public const string HotkeyIdTimer     = "timer";
    public const string HotkeyIdAutoPurge = "autopurge";

    private static readonly string[] HotkeyIds = [HotkeyIdPurge, HotkeyIdTimer, HotkeyIdAutoPurge];

    public bool IsRecordingPurge     => RecordingHotkeyId == HotkeyIdPurge;
    public bool IsRecordingTimer     => RecordingHotkeyId == HotkeyIdTimer;
    public bool IsRecordingAutoPurge => RecordingHotkeyId == HotkeyIdAutoPurge;

    private string HotkeyText(string id) => id switch
    {
        HotkeyIdPurge     => PurgeHotkeyText,
        HotkeyIdTimer     => TimerHotkeyText,
        HotkeyIdAutoPurge => AutoPurgeHotkeyText,
        _                 => throw new ArgumentOutOfRangeException(nameof(id), id, null)
    };

    private void SetHotkeyText(string id, string text)
    {
        switch (id)
        {
            case HotkeyIdPurge:     PurgeHotkeyText     = text; break;
            case HotkeyIdTimer:     TimerHotkeyText     = text; break;
            case HotkeyIdAutoPurge: AutoPurgeHotkeyText = text; break;
            default: throw new ArgumentOutOfRangeException(nameof(id), id, null);
        }
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DownloadAndInstallCommand))]
    private bool _updateAvailable;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DownloadAndInstallCommand))]
    [NotifyCanExecuteChangedFor(nameof(CheckUpdateCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelDownloadCommand))]
    private bool _isDownloading;

    private CancellationTokenSource? _downloadCts;
    private UpdateCheckResult?       _pendingUpdateResult;
    private string? _pendingAssetUrl;
    private string? _pendingVersion;
    private string? _pendingSha256;

    // "What's new": the notes of a newer release, in the UI language, shown
    // in a dialog with the choice to install now or later.
    [ObservableProperty] private bool   _isUpdateNotesVisible;
    [ObservableProperty] private string _updateNotesTitle = "";
    [ObservableProperty] private IReadOnlyList<NoteLine> _updateNotesLines = [];

    public event EventHandler? SettingsChanged;

    // Raised after a successful ImportSettings — payload is the freshly loaded
    // AppSettings. MainViewModel subscribes to re-apply values to the running
    // session so the user doesn't have to restart for the import to take effect.
    public event EventHandler<AppSettings>? SettingsImported;

    public Language[] LanguageOptions { get; } = [Language.English, Language.Turkish];
    public WindowSize[] WindowSizeOptions { get; } = [WindowSize.Compact, WindowSize.Medium, WindowSize.Large];
    public Theme[]    ThemeOptions    { get; } =
    [
        Theme.Dark, Theme.Black,
        Theme.Oled, Theme.OledLime, Theme.OledRed, Theme.OledScarlet, Theme.OledOrange, Theme.OledBlue, Theme.OledCyan,
        Theme.Midnight, Theme.Crimson, Theme.Amethyst, Theme.Amber, Theme.Nord,
        Theme.Light, Theme.White, Theme.Custom, Theme.System,
    ];

    // Shown in the Settings panel footer. The release pipeline passes
    // -p:Version=X.Y.Z to dotnet publish so this lines up with the GitHub
    // release tag; dev / CI builds fall back to the csproj baseline. We
    // trim a trailing ".0" so "2.0.5.0" renders as "2.0.5" — matches the
    // way the version is communicated everywhere else (tags, installer).
    public string CurrentVersion { get; } = FormatVersion(
        Assembly.GetExecutingAssembly().GetName().Version);

    private static string FormatVersion(Version? v)
    {
        if (v is null) return "?";
        return v.Revision == 0
            ? FormattableString.Invariant($"{v.Major}.{v.Minor}.{v.Build}")
            : FormattableString.Invariant($"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}");
    }

    // Set by MainViewModel after Initialize so Export/Import can serialize a snapshot.
    // Where an in-app update keeps a copy of the settings; tests set their own.
    internal string BackupDirectory { get; set; } = SettingsBackup.Folder;
    internal Func<AppSettings>? SnapshotProvider { get; set; }

    // Set by App once the hotkey service is attached to the window. App owns
    // the registrations (it knows which command each id fires); the view
    // model only decides WHAT to register. RegisterHotkey returns false when
    // Win32 refuses the combo (taken by another app, unparsable text).
    internal Func<string, string, bool>? RegisterHotkey   { get; set; }
    internal Action<string>?             UnregisterHotkey { get; set; }

    public SettingsViewModel(
        IAutoStartService    autoStartService,
        ILocalizationService localization,
        ISettingsService     settingsService,
        IUpdateService       updateService,
        IThemeService        themeService,
        ILogTailReader       logTailReader)
    {
        _autoStartService = autoStartService;
        _localization     = localization;
        _settingsService  = settingsService;
        _updateService    = updateService;
        _themeService     = themeService;
        _logTailReader    = logTailReader;
    }

    public void Initialize(
        bool autoStartEnabled, Language language, bool updateCheckEnabled, Theme theme,
        bool notifyOnPurge, bool notifyOnTimerToggle, bool notifyOnGameDetected,
        string purgeHotkey, string timerHotkey, string autoPurgeHotkey,
        bool timerIdleOffEnabled = false, int timerIdleOffMinutes = 10, bool timerOffOnBattery = false,
        bool notifyOnAutoClean = true, bool includeBetaUpdates = false,
        string? customAccentHex = null, bool customThemePureBlack = true,
        WindowSize windowSize = WindowSize.Compact)
    {
        using (new InitScope(v => _isInitializing = v))
        {
            TimerOffOnBattery     = timerOffOnBattery;
            TimerIdleOffEnabled   = timerIdleOffEnabled;
            TimerIdleOffMinutes   = Math.Clamp(timerIdleOffMinutes, 1, IdleOffMaxMinutes);
            SelectedIdleOffOption = IdleOffOptionFor(TimerIdleOffEnabled, TimerIdleOffMinutes);
            AutoStartEnabled     = autoStartEnabled;
            SelectedLanguage     = language;
            UpdateCheckEnabled   = updateCheckEnabled;
            IncludeBetaUpdates   = includeBetaUpdates;
            _updateService.IncludePreReleases = includeBetaUpdates;
            SelectedTheme        = theme;
            SelectedWindowSize   = windowSize;
            SyncCustomColorFromHex(CustomThemePalette.NormalizeHex(customAccentHex));
            CustomThemePureBlack = customThemePureBlack;
            CustomThemePalette.Configure(CustomAccentHex, CustomThemePureBlack);
            NotifyOnPurge        = notifyOnPurge;
            NotifyOnTimerToggle  = notifyOnTimerToggle;
            NotifyOnGameDetected = notifyOnGameDetected;
            NotifyOnAutoClean    = notifyOnAutoClean;
            PurgeHotkeyText      = purgeHotkey;
            TimerHotkeyText      = timerHotkey;
            AutoPurgeHotkeyText  = autoPurgeHotkey;
        }
    }

    [RelayCommand]
    private Task RefreshLogsAsync() => LoadLogTailAsync();

    // ── Copy for report ───────────────────────────────────────────────────────
    // Versions, the app's state and the last log lines on the clipboard, for a
    // GitHub issue (DiagnosticsReport). The button says "Copied" for a moment.

    private const int DiagnosticsLogLines = 60;
    internal TimeSpan DiagnosticsCopiedFor { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Set by MainViewModel: the app's state right now.</summary>
    internal Func<DiagnosticsInfo>? DiagnosticsProvider { get; set; }

    /// <summary>Replaced in tests (no clipboard there).</summary>
    internal Action<string> SetClipboardText { get; set; } = Clipboard.SetText;

    [ObservableProperty] private bool _diagnosticsCopied;
    private int _diagnosticsCopyTicket;

    [RelayCommand]
    private async Task CopyDiagnosticsAsync()
    {
        if (DiagnosticsProvider is null) return;
        string text;
        try
        {
            var state = DiagnosticsProvider();
            string tail = await _logTailReader.ReadTailAsync(DiagnosticsLogLines).ConfigureAwait(true);
            text = DiagnosticsReport.Build(state, UpdateService.CurrentVersion(), DiagnosticsReport.WindowsVersion(),
                RuntimeInformation.FrameworkDescription, DiagnosticsReport.IsElevated(), tail);
        }
        catch (Exception ex)
        {
            Logger.Error("CopyDiagnostics: building the report", ex);
            UpdateStatus = _localization.GetString("Str_Settings_ReportFailed");
            return;
        }

        try
        {
            SetClipboardText(text);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or InvalidOperationException)
        {
            // Another program holds the clipboard open; WPF has already retried.
            Logger.Warn($"CopyDiagnostics: clipboard busy: {ex.Message}");
            UpdateStatus = _localization.GetString("Str_Settings_ReportFailed");
            return;
        }

        int ticket = ++_diagnosticsCopyTicket;
        DiagnosticsCopied = true;
        await Task.Delay(DiagnosticsCopiedFor).ConfigureAwait(true);
        if (ticket == _diagnosticsCopyTicket) DiagnosticsCopied = false;   // a newer copy keeps it
    }

    // IsOpen = "the Settings tab is on screen" (bound to the main TabControl).
    // Auto-refresh whenever the tab is shown so the user always sees current
    // logs without an extra click; bumping the ticket on leave ensures any
    // still-in-flight read that returns later won't overwrite RecentLogs.
    partial void OnIsOpenChanged(bool value)
    {
        // The program that held a hotkey may be closed by now: try again, so
        // the warning shown is true.
        if (value && _refusedHotkeys.Count > 0 && RecordingHotkeyId is null) RegisterAll();

        if (value) _ = LoadLogTailAsync();
        else       System.Threading.Interlocked.Increment(ref _logReadTicket);

        // Leaving the Settings tab must never strand the hotkeys suspended.
        if (!value)
        {
            CancelHotkeyRecording();
            IsResetDefaultsArmed = false;
        }
    }

    // ── Reset defaults ────────────────────────────────────────────────────────

    /// <summary>
    /// Everything the user can set goes back to the app's defaults, except what
    /// is not a preference: the game list (with its per-game rules, ignored
    /// games and launch counts), the language, and the machine-specific state
    /// MainViewModel keeps on an import (GlobalTimer*, last auto maintenance).
    /// </summary>
    internal static AppSettings BuildDefaultsKeepingLibrary(AppSettings current) => new()
    {
        Games             = current.Games,
        IgnoredGamePaths  = current.IgnoredGamePaths,
        Language          = current.Language,
        FirstRunCompleted = true,
    };

    [RelayCommand]
    private void ResetDefaults()
    {
        if (!IsResetDefaultsArmed)
        {
            IsResetDefaultsArmed = true;
            return;
        }
        IsResetDefaultsArmed = false;
        if (SnapshotProvider is null) return;

        try
        {
            ApplyImportedSettings(BuildDefaultsKeepingLibrary(SnapshotProvider()));
        }
        catch (Exception ex)
        {
            Logger.Error("ResetDefaults", ex);
            UpdateStatus = _localization.GetString("Str_Settings_ResetFailed");
            return;
        }

        UpdateStatus = _localization.GetString("Str_Settings_ResetDone");
        Logger.Info("Settings reset to defaults");
    }

    // ── Hotkey rebinding ──────────────────────────────────────────────────────

    // All global hotkeys are released while recording: RegisterHotKey
    // swallows the combo before the window sees the key, so pressing a
    // current shortcut would fire its action instead of being recorded.
    [RelayCommand]
    private void StartHotkeyRecording(string? id)
    {
        if (id is null || Array.IndexOf(HotkeyIds, id) < 0) return;
        if (RegisterHotkey is null || UnregisterHotkey is null) return;

        if (RecordingHotkeyId is not null) CancelHotkeyRecording();

        HotkeyError       = string.Empty;
        RecordingHotkeyId = id;
        foreach (string hid in HotkeyIds) UnregisterHotkey(hid);
    }

    /// <summary>Ends a recording without changes and re-registers all hotkeys.</summary>
    public void CancelHotkeyRecording()
    {
        if (RecordingHotkeyId is null) return;
        RecordingHotkeyId = null;
        RegisterAll();
    }

    /// <summary>
    /// Called by the view with the pressed combo (Win32 MOD_* mask + virtual
    /// key). Invalid combos keep recording and show why; a valid one is
    /// registered, persisted and ends the recording. If Win32 refuses it the
    /// previous binding is restored.
    /// </summary>
    public void CompleteHotkeyRecording(uint modifiers, uint virtualKey)
    {
        string? id = RecordingHotkeyId;
        if (id is null || RegisterHotkey is null) return;

        var candidate = new HotkeyBinding(modifiers, virtualKey);
        if (modifiers == 0)
        {
            HotkeyError = _localization.GetString("Str_Settings_HotkeyNeedsModifier");
            return;
        }
        string? text = candidate.Format();
        if (text is null)
        {
            HotkeyError = _localization.GetString("Str_Settings_HotkeyUnsupported");
            return;
        }

        if (HotkeyIds.Any(other => other != id && HotkeyBinding.Parse(HotkeyText(other)) == candidate))
        {
            HotkeyError = _localization.GetString("Str_Settings_HotkeyDuplicate");
            return;
        }

        RecordingHotkeyId = null;
        bool accepted = RegisterHotkey(id, text);
        if (accepted)
        {
            // Property change → OnXHotkeyTextChanged → SettingsChanged →
            // MainViewModel.PersistSettings writes it to the registry.
            SetHotkeyText(id, text);
            Logger.Info($"Hotkey '{id}' rebound to {text}");
        }
        else
        {
            Logger.Warn($"Hotkey '{id}': {text} refused by RegisterHotKey, keeping previous binding");
        }
        RegisterAll();
        // About the combo just pressed, so it goes over what RegisterAll says.
        if (!accepted) HotkeyError = _localization.GetString("Str_Settings_HotkeyTaken");
    }

    /// <summary>
    /// The first registration at start-up, before Initialize has filled the
    /// texts. A hotkey another program holds is named in the Hotkeys group;
    /// it used to be a log line only, and Settings showed the dead hotkey as
    /// if it worked.
    /// </summary>
    internal void RegisterSavedHotkeys(AppSettings saved) => RegisterEach(
    [
        (HotkeyIdPurge,     saved.PurgeHotkey),
        (HotkeyIdTimer,     saved.TimerHotkey),
        (HotkeyIdAutoPurge, saved.AutoPurgeHotkey),
    ]);

    // Re-registers whatever the texts currently hold. Register replaces an
    // existing registration for the same id, so this is safe to call after
    // a successful rebind or an import too.
    private void RegisterAll() => RegisterEach(HotkeyIds.Select(id => (id, HotkeyText(id))));

    // The hotkeys that did not register the last time, as shown to the user.
    private List<string> _refusedHotkeys = [];

    // Registers each one and says which were refused (HotkeyError is empty
    // when all of them work). No registrar attached yet: nothing to do.
    private void RegisterEach(IEnumerable<(string Id, string Text)> hotkeys)
    {
        if (RegisterHotkey is null) return;
        var refused = new List<string>();
        foreach (var (id, text) in hotkeys)
        {
            if (RegisterHotkey(id, text)) continue;
            refused.Add(text);
            Logger.Warn($"Hotkey '{id}': could not register {text}");
        }
        _refusedHotkeys = refused;
        ShowRefusedHotkeys();
    }

    private void ShowRefusedHotkeys()
    {
        // A saved text that is no hotkey at all is refused too, but not
        // because of another program.
        var taken = _refusedHotkeys.Where(t => HotkeyBinding.Parse(t) is not null).ToList();
        HotkeyError =
            taken.Count > 0           ? string.Format(CultureInfo.CurrentCulture, _localization.GetString("Str_Settings_HotkeysTaken"), string.Join(", ", taken))
          : _refusedHotkeys.Count > 0 ? _localization.GetString("Str_Settings_HotkeyUnsupported")
          :                             string.Empty;
    }

    partial void OnPurgeHotkeyTextChanged(string value)
    {
        if (_isInitializing) return;
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    partial void OnTimerHotkeyTextChanged(string value)
    {
        if (_isInitializing) return;
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    partial void OnAutoPurgeHotkeyTextChanged(string value)
    {
        if (_isInitializing) return;
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private async Task LoadLogTailAsync()
    {
        int myTicket = System.Threading.Interlocked.Increment(ref _logReadTicket);

        string tail = await _logTailReader
            .ReadTailAsync(LogTailLines)
            .ConfigureAwait(true);

        // Superseded by a newer LoadLogTailAsync (or by panel close) while
        // we were awaiting the disk read — drop the result silently.
        if (myTicket != System.Threading.Volatile.Read(ref _logReadTicket)) return;

        RecentLogs = string.IsNullOrWhiteSpace(tail)
            ? _localization.GetString("Str_Settings_LogsEmpty")
            : tail;
    }

    partial void OnAutoStartEnabledChanged(bool value)
    {
        if (_isInitializing) return;
        _ = HandleAutoStartAsync(value);
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    partial void OnSelectedLanguageChanged(Language value)
    {
        if (_isInitializing) return;
        _localization.SetLanguage(value);
        if (_refusedHotkeys.Count > 0 && RecordingHotkeyId is null) ShowRefusedHotkeys();
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    partial void OnUpdateCheckEnabledChanged(bool value)
    {
        if (_isInitializing) return;
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    partial void OnIncludeBetaUpdatesChanged(bool value)
    {
        _updateService.IncludePreReleases = value;
        if (_isInitializing) return;
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void ToggleBetaUpdates() => IncludeBetaUpdates = !IncludeBetaUpdates;

    partial void OnNotifyOnPurgeChanged(bool value)
    {
        if (_isInitializing) return;
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    partial void OnNotifyOnTimerToggleChanged(bool value)
    {
        if (_isInitializing) return;
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    partial void OnTimerOffOnBatteryChanged(bool value)
    {
        if (_isInitializing) return;
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    partial void OnNotifyOnGameDetectedChanged(bool value)
    {
        if (_isInitializing) return;
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    partial void OnNotifyOnAutoCleanChanged(bool value)
    {
        if (_isInitializing) return;
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    partial void OnSelectedIdleOffOptionChanged(int value)
    {
        if (_isInitializing) return;
        TimerIdleOffEnabled = value != 0;
        if (value > 0) TimerIdleOffMinutes = value;   // Custom keeps the last minutes
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    // The Custom minutes box. Out of range (0, negative, days) is clamped
    // rather than rejected, so the box always shows what is in effect.
    partial void OnTimerIdleOffMinutesChanged(int value)
    {
        int clamped = Math.Clamp(value, 1, IdleOffMaxMinutes);
        if (clamped != value) { TimerIdleOffMinutes = clamped; return; }
        if (_isInitializing) return;
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    partial void OnSelectedWindowSizeChanged(WindowSize value)
    {
        if (_isInitializing) return;
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>MainWindow: this screen has no room for the chosen size; a smaller one is shown.</summary>
    internal void ReportWindowSizeTooBig() => UpdateStatus = _localization.GetString("Str_Settings_SizeTooBig");

    partial void OnSelectedThemeChanged(Theme value)
    {
        if (_isInitializing) return;
        if (value == Theme.Custom)
        {
            _themeService.SetCustomAccent(CustomAccentHex, CustomThemePureBlack);
            _themeService.SetTheme(value);
            IsCustomThemeVisible = true;
        }
        else
        {
            _themeService.SetTheme(value);
        }
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    // ── Custom theme accent picker ───────────────────────────────────────────

    private void SyncCustomColorFromHex(string normalizedHex)
    {
        _syncingCustomColor = true;
        try
        {
            if (!CustomThemePalette.TryParseHex(normalizedHex, out byte r, out byte g, out byte b))
                (r, g, b) = (0x25, 0x63, 0xEB);
            CustomAccentHex      = normalizedHex;
            CustomAccentHexInput = normalizedHex;
            CustomAccentR        = r;
            CustomAccentG        = g;
            CustomAccentB        = b;
        }
        finally
        {
            _syncingCustomColor = false;
        }
    }

    private void ApplyCustomAccentLive(bool persist)
    {
        _themeService.SetCustomAccent(CustomAccentHex, CustomThemePureBlack);
        if (persist && !_isInitializing)
            SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    partial void OnCustomAccentRChanged(int value) => OnCustomRgbSliderChanged();
    partial void OnCustomAccentGChanged(int value) => OnCustomRgbSliderChanged();
    partial void OnCustomAccentBChanged(int value) => OnCustomRgbSliderChanged();

    private void OnCustomRgbSliderChanged()
    {
        if (_syncingCustomColor || _isInitializing) return;
        byte r = (byte)Math.Clamp(CustomAccentR, 0, 255);
        byte g = (byte)Math.Clamp(CustomAccentG, 0, 255);
        byte b = (byte)Math.Clamp(CustomAccentB, 0, 255);
        SyncCustomColorFromHex(CustomThemePalette.FormatHex(r, g, b));
        ApplyCustomAccentLive(persist: false);
    }

    partial void OnCustomAccentHexInputChanged(string value)
    {
        if (_syncingCustomColor || _isInitializing) return;
        if (!CustomThemePalette.TryParseHex(value, out byte r, out byte g, out byte b)) return;
        string normalized = CustomThemePalette.FormatHex(r, g, b);
        _syncingCustomColor = true;
        try
        {
            CustomAccentHex = normalized;
            CustomAccentR   = r;
            CustomAccentG   = g;
            CustomAccentB   = b;
        }
        finally
        {
            _syncingCustomColor = false;
        }
        ApplyCustomAccentLive(persist: false);
    }

    partial void OnCustomThemePureBlackChanged(bool value)
    {
        if (_isInitializing) return;
        ApplyCustomAccentLive(persist: true);
    }

    [RelayCommand]
    private void OpenCustomTheme()
    {
        if (SelectedTheme != Theme.Custom)
            SelectedTheme = Theme.Custom;
        IsCustomThemeVisible = true;
    }

    [RelayCommand]
    private void CloseCustomTheme()
    {
        SyncCustomColorFromHex(CustomThemePalette.NormalizeHex(CustomAccentHex));
        IsCustomThemeVisible = false;
        if (!_isInitializing)
            SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void PickCustomPreset(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return;
        SyncCustomColorFromHex(CustomThemePalette.NormalizeHex(hex));
        ApplyCustomAccentLive(persist: true);
    }

    [RelayCommand]
    private void SelectCustomBase(string? mode)
    {
        CustomThemePureBlack = !string.Equals(mode, "dark", StringComparison.OrdinalIgnoreCase);
    }

    [RelayCommand]
    private void ResetCustomAccent()
    {
        SyncCustomColorFromHex(CustomThemePalette.DefaultHex);
        CustomThemePureBlack = true;
        ApplyCustomAccentLive(persist: true);
    }

    /// <summary>
    /// Sets the switch to what Windows does at logon. The task can change
    /// without the app: the installer's own tick, the Task Scheduler window.
    /// Only reads the task; a switch clicked meanwhile keeps its new value.
    /// </summary>
    internal async Task SyncAutoStartAsync()
    {
        bool shown = AutoStartEnabled;
        bool? real = await _autoStartService.IsEnabledAsync().ConfigureAwait(true);
        if (real is { } on && AutoStartEnabled == shown) ShowAutoStart(on);
    }

    // Moves the switch without touching the task, and saves it.
    private void ShowAutoStart(bool on)
    {
        if (AutoStartEnabled == on) return;
        using (new InitScope(v => _isInitializing = v)) AutoStartEnabled = on;
        SettingsChanged?.Invoke(this, EventArgs.Empty);
        Logger.Info($"Auto-start switch set to {(on ? "on" : "off")}, as in the Task Scheduler");
    }

    private async Task HandleAutoStartAsync(bool enable)
    {
        string exePath = Environment.ProcessPath
            ?? throw new InvalidOperationException("Could not determine executable path.");

        bool ok = enable
            ? await _autoStartService.EnableAsync(exePath).ConfigureAwait(true)
            : await _autoStartService.DisableAsync().ConfigureAwait(true);

        if (!ok)
        {
            // The switch goes back to what Windows has. Off without a task to
            // remove is what was asked for, not a failure.
            bool? real = await _autoStartService.IsEnabledAsync().ConfigureAwait(true);
            if (real is { } on) ShowAutoStart(on);
            if (real == enable) return;

            // Surface the failure so the user sees the toggle didn't actually
            // take effect. Without this, schtasks errors (UAC denial, sandboxed
            // env, malformed path) were swallowed and the checkbox happily
            // showed ON with no scheduled task behind it.
            UpdateStatus = _localization.GetString(
                enable ? "Str_Settings_AutoStartFailedOn"
                       : "Str_Settings_AutoStartFailedOff");
        }
    }

    // ── Export / Import ───────────────────────────────────────────────────────

    [RelayCommand]
    private void ExportSettings()
    {
        if (SnapshotProvider is null) return;

        var dlg = new SaveFileDialog
        {
            FileName = $"StandbyAndTimer_settings_{DateTime.Now:yyyyMMdd}.json",
            Filter   = "JSON (*.json)|*.json"
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            var snapshot = SnapshotProvider();
            var json = JsonSerializer.Serialize(snapshot, ExportJsonOptions);
            File.WriteAllText(dlg.FileName, json);
            UpdateStatus = _localization.GetString("Str_Settings_ExportOk");
            Logger.Info($"Settings exported to {dlg.FileName}");
        }
        catch (Exception ex)
        {
            Logger.Error("ExportSettings", ex);
            UpdateStatus = ex.Message;
        }
    }

    [RelayCommand]
    private void ImportSettings()
    {
        var dlg = new OpenFileDialog { Filter = "JSON (*.json)|*.json" };
        // The copies made before in-app updates: one click away at the left,
        // and where the dialog starts for someone who never picked a folder.
        if (Directory.Exists(BackupDirectory))
        {
            dlg.DefaultDirectory = BackupDirectory;
            dlg.CustomPlaces.Add(new FileDialogCustomPlace(BackupDirectory));
        }
        if (dlg.ShowDialog() != true) return;

        try
        {
            var json = File.ReadAllText(dlg.FileName);
            var imported = JsonSerializer.Deserialize<AppSettings>(json);
            if (imported is null) throw new InvalidDataException("Empty settings file");

            ApplyImportedSettings(imported);
            Logger.Info($"Settings imported from {dlg.FileName}");
        }
        catch (Exception ex)
        {
            Logger.Error("ImportSettings", ex);
            UpdateStatus = _localization.GetString("Str_Settings_ImportFail") + ": " + ex.Message;
        }
    }

    // Everything after the file was read: merge + persist through MainViewModel
    // (preserving machine-specific state), apply language/theme live, and
    // re-register hotkeys. Split from ImportSettings so it can be exercised
    // without the file dialog.
    internal void ApplyImportedSettings(AppSettings imported)
    {
        Language prevLang      = SelectedLanguage;
        Theme    prevTheme     = SelectedTheme;
        bool     prevAutoStart = AutoStartEnabled;

        if (SettingsImported is not null)
        {
            // MainViewModel preserves machine-specific fields (GlobalTimer*,
            // AutoCleanLastRunUtc), applies/clamps values, and persists the
            // merged snapshot.
            SettingsImported.Invoke(this, imported);
        }
        else
        {
            _settingsService.Save(imported);
            using (new InitScope(v => _isInitializing = v))
            {
                SelectedLanguage = imported.Language;
                SelectedTheme    = imported.Theme;
                SelectedWindowSize = imported.WindowSize;
            }
        }

        // Settings.Initialize ran inside _isInitializing=true, so language and
        // theme must be applied live here instead of waiting for a restart.
        if (SelectedLanguage != prevLang || _localization.CurrentLanguage != SelectedLanguage)
            _localization.SetLanguage(SelectedLanguage);
        _themeService.SetCustomAccent(CustomAccentHex, CustomThemePureBlack);
        if (SelectedTheme != prevTheme || _themeService.CurrentTheme != SelectedTheme)
            _themeService.SetTheme(SelectedTheme);

        // The import set the hotkey texts through Initialize (no change
        // events), so the global registrations still held the old combos.
        RegisterAll();

        UpdateStatus = _localization.GetString("Str_Settings_ImportOk");

        // Initialize runs without change events, so the scheduled task has to
        // be made or removed here, or the switch would say one thing and
        // Windows do the other.
        if (AutoStartEnabled != prevAutoStart) _ = HandleAutoStartAsync(AutoStartEnabled);
    }

    // ── Update check ──────────────────────────────────────────────────────────

    [RelayCommand(CanExecute = nameof(CanCheckUpdate))]
    private async Task CheckUpdateAsync()
    {
        UpdateAvailable      = false;
        _pendingUpdateResult = null;
        _pendingAssetUrl     = null;
        _pendingVersion      = null;
        _pendingSha256       = null;

        _updateService.IncludePreReleases = IncludeBetaUpdates;
        UpdateStatus = _localization.GetString("Str_Settings_UpdateChecking");
        var result = await _updateService.CheckAsync().ConfigureAwait(true);

        if (!result.IsNewer)
        {
            UpdateStatus = _localization.GetString("Str_Settings_UpdateNone");
            return;
        }

        ApplyUpdateResult(result, openNotes: true, openPageIfNoAsset: true);
    }

    /// <summary>
    /// Stores a newer release result (from CheckUpdateAsync or SilentUpdateCheckAsync),
    /// updates status / Download &amp; Install availability, and optionally opens the notes overlay.
    /// </summary>
    internal void ApplyUpdateResult(UpdateCheckResult result, bool openNotes, bool openPageIfNoAsset = false)
    {
        if (!result.IsNewer) return;

        _pendingUpdateResult = result;
        UpdateStatus = string.Format(
            CultureInfo.CurrentCulture,
            _localization.GetString("Str_Settings_UpdateAvailable"),
            result.LatestVersion);

        if (!string.IsNullOrWhiteSpace(result.AssetDownloadUrl))
        {
            _pendingAssetUrl = result.AssetDownloadUrl;
            _pendingVersion  = result.LatestVersion;
            _pendingSha256   = result.ExpectedSha256;
            UpdateAvailable  = true;
            if (openNotes) ShowUpdateNotes(result);
        }
        else if (openPageIfNoAsset && !string.IsNullOrWhiteSpace(result.ReleaseUrl))
        {
            // Release found but no .exe asset attached — fall back to opening the
            // release page so the user can grab the binary manually.
            TryOpenUrl(result.ReleaseUrl);
        }
    }

    /// <summary>Opens the release notes overlay for a previously detected update (e.g. clicking the update tray balloon).</summary>
    internal bool OpenPendingUpdateNotes()
    {
        if (_pendingUpdateResult is not { IsNewer: true } result) return false;
        ShowUpdateNotes(result);
        return IsUpdateNotesVisible;
    }

    [RelayCommand]
    private void OpenUpdateNotes()
    {
        if (!OpenPendingUpdateNotes())
            IsOpen = true;
    }

    private bool CanCheckUpdate() => !IsDownloading;

    private bool CanCancelDownload() => IsDownloading;

    [RelayCommand(CanExecute = nameof(CanCancelDownload))]
    private void CancelDownload()
    {
        try { _downloadCts?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private void ShowUpdateNotes(UpdateCheckResult result)
    {
        var lines = ReleaseNotes.ToLines(ReleaseNotes.Extract(result.ReleaseNotes, SelectedLanguage));
        if (lines.Count == 0) return;

        UpdateNotesTitle = string.Format(CultureInfo.CurrentCulture,
            _localization.GetString("Str_UpdateNotes_Title"), result.LatestVersion);
        UpdateNotesLines     = lines;
        IsUpdateNotesVisible = true;
    }

    [RelayCommand]
    private void CloseUpdateNotes() => IsUpdateNotesVisible = false;

    // The dialog's "Download & Install": closes it and starts the same download.
    [RelayCommand(CanExecute = nameof(CanDownloadAndInstall))]
    private async Task InstallFromNotesAsync()
    {
        IsUpdateNotesVisible = false;
        await DownloadAndInstallAsync().ConfigureAwait(true);
    }

    [RelayCommand(CanExecute = nameof(CanDownloadAndInstall))]
    private async Task DownloadAndInstallAsync()
    {
        if (string.IsNullOrWhiteSpace(_pendingAssetUrl)) return;

        // Nothing to verify against: never run it. The release page stays
        // one click away (Str_Settings_UpdateNoHash says where).
        if (string.IsNullOrWhiteSpace(_pendingSha256))
        {
            UpdateStatus = _localization.GetString("Str_Settings_UpdateNoHash");
            Logger.Warn("Update: release has no SHA-256, in-app install refused");
            return;
        }

        IsDownloading = true;
        var cts = new CancellationTokenSource();
        _downloadCts = cts;
        string? targetPath = null;
        try
        {
            Directory.CreateDirectory(UpdateService.DownloadDirectory);
            targetPath = Path.Combine(
                UpdateService.DownloadDirectory,
                $"{UpdateService.DownloadedInstallerPrefix}{_pendingVersion ?? "latest"}.exe");

            var progress = new Progress<double>(p =>
                UpdateStatus = string.Format(
                    CultureInfo.CurrentCulture,
                    _localization.GetString("Str_Settings_Downloading"),
                    (int)p));

            await _updateService
                .DownloadAsync(_pendingAssetUrl!, targetPath, _pendingSha256!, progress, cts.Token)
                .ConfigureAwait(true);

            if (SnapshotProvider is not null)
                SettingsBackup.Write(SnapshotProvider(), UpdateService.CurrentVersion(), BackupDirectory);

            UpdateStatus = _localization.GetString("Str_Settings_LaunchingInstaller");

            // Verified again from a handle that blocks writes, renames and
            // deletes, and started while it is held: what ran is what was
            // checked.
            using (UpdateService.OpenVerifiedInstaller(targetPath, _pendingSha256!))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName        = targetPath,
                    UseShellExecute = true
                });
            }

            // Give the user a beat to read the status, then exit so the installer
            // can overwrite the running executable.
            await Task.Delay(800).ConfigureAwait(true);
            Application.Current.Shutdown();
        }
        catch (OperationCanceledException)
        {
            if (targetPath is not null)
                try { if (File.Exists(targetPath)) File.Delete(targetPath); } catch { }
            Logger.Info("Update download canceled by user");
            UpdateStatus  = _localization.GetString("Str_Settings_DownloadCanceled");
            IsDownloading = false;
        }
        catch (Exception ex)
        {
            Logger.Error("DownloadAndInstall", ex);
            UpdateStatus = _localization.GetString("Str_Settings_DownloadFailed") + ": " + ex.Message;
            IsDownloading = false;
        }
        finally
        {
            if (ReferenceEquals(_downloadCts, cts)) _downloadCts = null;
            cts.Dispose();
        }
    }

    private bool CanDownloadAndInstall() => UpdateAvailable && !IsDownloading;

    private static void TryOpenUrl(string url)
    {
        try
        {
            if (ReleasePageStartInfo(url) is not { } psi)
            {
                Logger.Warn($"Not opened, not a page of this project: '{url}'");
                return;
            }
            using var p = Process.Start(psi);
        }
        catch (Exception ex)
        {
            Logger.Warn($"Failed to open URL '{url}': {ex.Message}");
        }
    }

    private const string ProjectPagePrefix = "/Layellie/StandbyAndTimer/";

    /// <summary>
    /// How the release page is opened, or null when <paramref name="url"/> is
    /// not an https page of this project on github.com. The address comes
    /// from the network (the releases answer) and this process is elevated:
    /// handed to ShellExecute as it was, the browser started elevated too, and
    /// any other string (a path, a command) would have been run. Now only the
    /// project's own pages pass, and explorer.exe (the running, non-elevated
    /// shell) opens them, the same way the Windows settings pages are opened.
    /// </summary>
    internal static ProcessStartInfo? ReleasePageStartInfo(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || !uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
            || !uri.AbsolutePath.StartsWith(ProjectPagePrefix, StringComparison.OrdinalIgnoreCase)
            || url.Contains('"'))
            return null;

        string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        return new ProcessStartInfo(explorer, $"\"{uri.AbsoluteUri}\"") { UseShellExecute = false };
    }

    [RelayCommand]
    private static void OpenLogFolder()
    {
        try
        {
            var dir = Path.GetDirectoryName(Logger.LogFilePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
                Process.Start(new ProcessStartInfo
                {
                    FileName = dir,
                    UseShellExecute = true
                });
            }
        }
        catch (Exception ex)
        {
            Logger.Warn($"OpenLogFolder failed: {ex.Message}");
        }
    }
}
