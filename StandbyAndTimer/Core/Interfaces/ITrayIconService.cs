using StandbyAndTimer.Core.Models;

namespace StandbyAndTimer.Core.Interfaces;

// Owns the WinForms NotifyIcon + its themed (dark / light) context menu. App.xaml.cs
// hands it the icon, viewmodel, and localization service; the tray service
// handles icon swaps, balloon notifications, and menu label refreshes from
// there on. Keeping this behind an interface means App.xaml.cs no longer
// needs to know anything about WinForms Shell_NotifyIcon plumbing.
public interface ITrayIconService : IDisposable
{
    /// <summary>Invoked when the user picks "Show" from the tray context menu — always surfaces the window.</summary>
    event EventHandler? ShowRequested;

    /// <summary>Invoked when the user picks "Settings" from the tray menu — App surfaces the window on the Settings tab.</summary>
    event EventHandler? SettingsRequested;

    /// <summary>Invoked on a left-click / double-click of the tray icon — App toggles window visibility.</summary>
    event EventHandler? ToggleRequested;

    /// <summary>Invoked when the user picks "Exit" from the tray menu.</summary>
    event EventHandler? ExitRequested;

    /// <summary>Invoked when the user picks "Enable/Disable Timer" from the tray menu.</summary>
    event EventHandler? TimerToggleRequested;

    /// <summary>Quick settings in the menu: flip auto purge, flip deep purge, flip Game Mode, cycle the timer lock.</summary>
    event EventHandler? AutoPurgeToggleRequested;
    event EventHandler? DeepPurgeToggleRequested;
    event EventHandler? GameModeToggleRequested;
    event EventHandler? TimerLockCycleRequested;

    /// <summary>Invoked when the user picks "Purge Standby Now" from the tray menu.</summary>
    event EventHandler? PurgeRequested;

    /// <summary>
    /// The tooltip or the menu is about to be seen (the mouse reached the
    /// icon, the menu opens): App answers with <see cref="Refresh"/>. Nothing
    /// refreshes the tray on a timer.
    /// </summary>
    event EventHandler? RefreshRequested;

    /// <summary>Invoked when the user clicks the currently displayed tray balloon notification.</summary>
    event EventHandler? BalloonClicked;

    /// <summary>Builds the NotifyIcon, attaches the dark menu, and shows it.</summary>
    void Initialize(System.Drawing.Icon baseIcon, System.Drawing.Icon? activeIcon);

    /// <summary>Re-renders the menu labels + tooltip + active/idle icon.</summary>
    void Refresh(TrayState state);

    /// <summary>Re-renders just the menu labels — call when language changes.</summary>
    void RefreshLabels();

    /// <summary>Switches the context menu to the palette of <paramref name="effectiveTheme"/> (never System) — call on start and when the effective theme changes.</summary>
    void ApplyTheme(Theme effectiveTheme);

    /// <summary>Replaces the active (timer-on) tray icon — e.g. tinted to match the active theme.</summary>
    void SetActiveIcon(System.Drawing.Icon? activeIcon);

    /// <summary>Shows a balloon notification. Title and body are pre-localized.</summary>
    void ShowBalloon(string title, string body);
}
