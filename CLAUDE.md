# CLAUDE.md

Working notes for this repository: build commands, the architecture and the decisions behind it.

## Project Overview

**StandbyAndTimer** is a Windows-only WPF desktop application targeting **.NET 10** (`net10.0-windows`). It is a system optimization utility that:

- Locks the system timer to **0.5 ms** via `NtSetTimerResolution` to reduce input latency.
- Monitors and automatically purges the Windows **Standby memory list** via `NtSetSystemInformation(80)`.
- Sets **High CPU priority + full CPU affinity** on user-configured game processes.
- Runs in the **system tray** and can optionally launch at Windows startup via Task Scheduler.

Requires **Administrator** privileges (declared in `app.manifest`).

## Build & Run

```powershell
# Restore + build (Debug)
dotnet build StandbyAndTimer/StandbyAndTimer.csproj

# Run (must be run as Administrator for P/Invoke calls to work)
dotnet run --project StandbyAndTimer/StandbyAndTimer.csproj

# Release build
dotnet build StandbyAndTimer/StandbyAndTimer.csproj -c Release

# Unit tests
dotnet test StandbyAndTimer.Tests/StandbyAndTimer.Tests.csproj -c Release

# UI renders + view checks after XAML/style/string changes (PNGs in ui-render-out/)
dotnet run --project tools/UiRender -c Release

# The same in another window size; --only runs a part of it (Dark, Black, Light, White, rest), so
# parts can run at the same time, each with its own output folder as the first argument
dotnet run --project tools/UiRender -c Release -- ui-render-out/large --size Large --only Dark

# Which dialog or list draws a grey keyboard-focus frame (needs the screen; fails on any)
dotnet run --project tools/UiRender -c Release -- --focus

# README screenshots (real screen, English into docs/, Turkish into docs/tr/; leave the mouse alone)
dotnet run --project tools/UiRender -c Release -- --docs

# Redraw the app icon (every size 16-256 px, vector) into StandbyAndTimer/app_icon.ico
dotnet run --project tools/IconGen -c Release -- square StandbyAndTimer/app_icon.ico ui-render-out
```

The solution file uses the `.slnx` format (`StandbyAndTimer.slnx`).

## Architecture

Layered MVVM. **All P/Invoke lives in `Services/Native/NativeMethods.cs`**; nothing else declares `DllImport`. Registry access (HKCU settings, the HKLM GlobalTimer switch) goes through `Microsoft.Win32` in the services.

```
Core/                       ← contracts, no platform code
  Interfaces/               ← one interface per service (ITimerResolutionService, IStandbyPurgeService,
                              IMemoryMonitorService, IProcessOptimizationService, IGameDetectionService,
                              ISettingsService, IUpdateService, IThemeService, ILocalizationService,
                              IHotkeyService, ITrayIconService, IIdleMonitor, IGlobalTimerSetting, ...)
  Models/                   ← AppSettings, GameEntry, MemorySnapshot (record), Theme, WindowSize, TimerLockMode, ...

Services/                   ← implementations; the only layer that touches Win32
  Native/NativeMethods.cs   ← every DllImport (ntdll, kernel32, user32, avrt, advapi32)
  TimerResolutionService    ← NtSetTimerResolution + 50 ms watchdog thread (MMCSS) that re-asserts it
  MemoryMonitorService      ← 1 s PeriodicTimer loop: snapshot, running listed games, idle time,
                              auto purge, game boost; a failing tick is logged, the loop goes on
  StandbyPurgeService       ← NtSetSystemInformation(80), full or light (low-priority) purge
  ProcessOptimizationService← High or Above normal priority / all cores / EcoQoS opt-out for running boost games
  GameDetectionService      ← 3 s poll: fullscreen foreground exe → auto-added game
  OpenPrograms              ← programs with a window open now, for ADD; asked when the dialog opens
  SettingsBackup            ← copy of the settings before an in-app update ({data folder}\backups, last
                              three versions, the Export format)
  OtherTools                ← programs doing the app's jobs (ISLC, timer tools); named once per
                              session on the status line when the window is shown, never polled
  SettingsService           ← HKCU\SOFTWARE\StandbyAndTimer R/W; never saves after a failed load
  AutoStartService          ← the logon task, registered through the Task Scheduler's COM interface
                              (normal priority, also on battery, no time limit); a task made with
                              schtasks (3.0.13 and older, the installer) is upgraded at start-up
  GlobalTimerSetting        ← HKLM ...\kernel\GlobalTimerResolutionRequests (Windows 11, read at boot)
  ControlPipeServer         ← named pipe for another program of the same user (YanPanel): state, the tray
                              menu's switches and the settings as pages of rows (ControlPage); one line of JSON
                              each way (ControlProtocol). MainViewModel.ControlPages.cs describes each row with its
                              action: a new setting in the window needs a row there. Rows that delete files, write
                              HKLM or start something elevated are Admin: the client's own token is checked
  UpdateService             ← GitHub releases/latest, SHA-256 verified download to {app}\updates
  Tray/                     ← WinForms NotifyIcon + themed ContextMenuStrip (TrayMenuPalette)
  ThemeService / LocalizationService ← swap ResourceDictionary slot 1 (palette) / slot 2 (strings)
  WindowSizes               ← Compact 760x520 / Medium 836x572 / Large 912x624, which one fits the
                              screen, where a resized window goes; MainWindow swaps slot 3
  Maintenance/              ← Maintenance tab: ICleanupTarget rows (folder targets, Recycle Bin),
                              SafeFolderCleaner (the only code that deletes files: never follows
                              links, skips files in use), Downloads, power plan / page files,
                              Windows tool launcher, cleanup-history.json

Infrastructure/AppBootstrapper.cs ← Microsoft.Extensions.DependencyInjection, all singletons

ViewModels/
  MainViewModel             ← status page; owns persistence. One class in four files:
                              MainViewModel.cs (state, settings, the once-a-second tick),
                              .Timer.cs (TIMER button, lock, idle / battery pauses),
                              .Games.cs (running games, per-game rules, add / remove / launch),
                              .Purge.cs (clearable, purge button, purge history)
  SettingsViewModel         ← Settings tab (also export / import, updates, hotkey rebinding,
                              "Copy for report": DiagnosticsReport, user folder removed from paths)
  SystemViewModel           ← System settings panel behind the Administrator badge (settings that
                              change Windows) + the one-time GlobalTimer question
  MaintenanceViewModel      ← Maintenance tab: scans only while the tab is shown, clean selected,
                              history, Windows tools; DownloadsViewModel lives while its dialog is open

Views/
  Styles/Theme.xaml         ← control styles; Palette.{Dark,Black,Light,White}.xaml hold the colours;
                              Size.{Compact,Medium,Large}.xaml the spacing of each window size
  Strings/Strings.{en-US,tr-TR}.xaml ← every UI string, both languages
  Cards/, Overlays/         ← status-page cards, title bar, modal dialogs (About guide, wizard,
                              System settings, close confirmation)

App.xaml.cs                 ← single instance, DI, tray, hotkeys, notifications, startup cleanup
```

## Key Design Decisions

- Settings persist to the registry after each user action (TextBoxes debounced) and in `OnExit`. `InitScope` sets the `_isInitializing` guard so applying loaded settings never saves.
- **User settings must survive updates.** New settings default to the old behaviour; existing registry value names and stored enum names are never renamed (new enum members go at the end). `SettingsServiceTests` include a value-for-value 2.4.0 key that must load and save back unchanged; extend it when the format changes.
- Machine-specific state (System settings) is not taken from a settings import.
- `PerformanceCounter`s are created lazily on the monitor thread (their constructor blocked start-up for seconds on the UI thread).
- Game processes are matched by exe name; only PIDs are kept, `Process` objects are disposed at once.
- What runs while the app sits in the tray is kept to three things: the 1 s monitor loop, the 3 s fullscreen poll, and the 50 ms timer watchdog (only while the timer is on). The tray tooltip and menu are refreshed when the mouse reaches the icon or the menu opens, not on a timer. The monitor's per-second work allocates next to nothing (`RunningGames.Take(only)`, `MemoryLists.TryReadTotals`); keep it that way.
- A listed game counts as closed only after it has been gone for 30 s (`MainViewModel.GameExitGraceMs`): some games restart their own exe while they launch, and that is one launch (count, notification, purge, IN GAME timer, idle and battery rules). The row and the tray show the real state at once.
- The process list comes from the short query of Windows 11 24H2+ (`SystemBasicProcessInformation`, names and PIDs only), checked against the app's own PID on first use, with the full `SystemProcessInformation` class as the fallback on older Windows.
- The app's own process stays at Normal priority; only the timer watchdog thread is raised (MMCSS). `TieredPGO` and concurrent GC are off in the csproj (measured in the tray; the comment there has the numbers).
- The app is elevated, so: a game's path is read with `PROCESS_QUERY_LIMITED_INFORMATION` (never `Process.MainModule`); a process that refuses the boost is tried once; `SafeFolderCleaner` holds each folder open while walking it and refuses a root below a link inside the profile / ProgramData; nothing from the network is handed to `ShellExecute` (pages open through `explorer.exe`, by full path).
- The app is published as a **folder** (exe + DLLs, `PublishProfile=win-x64`), not as a single-file bundle (it was one up to 3.0.8). A bundle is processed by the host before any code runs (measured: visible start-up 1266 ms as a bundle, 624 ms as a folder) and it unpacks its native DLLs to `%TEMP%\.net`, a user-writable folder this elevated app then loaded them from. Inno Setup packs the folder into one setup exe; `[InstallDelete]` removes the previous version's DLLs. Only the en and tr .NET resource folders are published (`SatelliteResourceLanguages`): 271 files instead of 475.
- Rendering: a hidden start (`-hidden`, Windows start-up) runs in software so Direct3D is never set up while the app only sits in the tray. Every show from the tray draws its first frame in software and takes the GPU once the window is on screen (`MainWindow.UseGpu`, called by `ShowCloaked`); setting the GPU up before the show kept the window back (measured, open from tray: 277 ms -> 175 ms). A visible start keeps the GPU from the beginning (software first gave nothing there). Hidden again, the window gives the GPU back (`HideOffscreen`).
- Only the status page is built with the window. The Maintenance and Settings tabs are built while selected (`ContentTemplate`), and every dialog is built when opened and dropped when closed (a `ContentControl` whose `DataTrigger` sets `Content` + template only while the flag is true). A new dialog follows the same pattern; UiRender fails if the guide is built while closed. The purge history file is read the same way, on first use (its dialog or a purge): read in the constructor, its first JSON read cost ~40 ms of start-up.
- A hidden start prepares the window once, 30 s after start-up and never over a fullscreen game (`IGameDetectionService.GameInFront`, asked every 30 s until it is done; not "while a listed game runs", which a listed overlay or launcher that always runs put off for good; `MainWindow.WarmUp`: a cloaked show and hide, no focus, no taskbar button), so the first open from the tray does not load and lay out everything (measured 114 -> 32 ms with a warm file cache; about a second in a real log before). It costs about 5 MB of tray memory until the first open, which used to cost the same.
- The unattended auto maintenance follows the same rule: looked at once at start-up, it waits in 30 s steps while `GameInFront` is true and then cleans (`MainViewModel.RunAutoMaintenanceAsync`).
- Hiding to the tray ends with one compacting, aggressive GC and the working-set trim (`MainWindow.TrimWorkingSet`, 7-16 ms once per hide): the heap's committed memory goes 16.5 -> 5 MB and tray private memory after a show about 71 -> 59 MB (measured; the comment there has the numbers).
- The pages have a fixed layout without a ScrollViewer in three window sizes (Settings → Appearance; Compact is the default and the size of every version before the setting existed). Spacing that differs per size is a `Size…` key used with `DynamicResource`, defined in all three `Size.*.xaml` files (a test checks it). Where the screen has no room for the chosen size, the biggest one that fits is shown and the setting stays. Run UiRender in all three sizes after any XAML change; it fails on anything clipped or outside its card.

## NuGet Packages

| Package | Purpose |
|---|---|
| `CommunityToolkit.Mvvm 8.x` | Source-generated `[ObservableProperty]` / `[RelayCommand]` |
| `Microsoft.Extensions.DependencyInjection 10.x` | DI container (no hosting overhead) |

The tray uses WinForms' `NotifyIcon` (`UseWindowsForms`, aliased as `WinForms` in the one file that needs it); there is no tray package.

## Platform Notes

- Everything needs Administrator (`app.manifest`); without elevation the native calls fail silently.
- Since Windows 10 2004 a timer resolution request reaches only processes that request one themselves; games that never ask stay at 15.6 ms unless GlobalTimerResolutionRequests is on (Windows 11, takes effect after a restart). Windows 11 can also ignore requests of hidden windows: the app opts itself and boosted games out of that throttling.
- An active timer keeps Windows from sleeping (`SetThreadExecutionState`); "Turn the timer off when idle" exists for that.
- Release flow: `.github/workflows/release.yml` publishes a release when a new `<Version>` reaches `main` (`X.Y.Z-betaN` as a pre-release; beta first, then the final). The same pull request adds `docs/release-notes/vX.Y.Z.md` with the two "what's new" sections; the workflow builds the installer, adds the `### Verification` section and the `.sha256` asset. A push that keeps the version publishes nothing. `build-installer.ps1` still builds the same installer locally. The release body is also the in-app "what's new" text (`ReleaseNotes`): an English `## What's New in vX` section, a Turkish `## Yenilikler (vX)` section (English is shown when it is missing), then `### Verification` with the installer name and SHA256 (never shown).
