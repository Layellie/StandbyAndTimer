using CommunityToolkit.Mvvm.ComponentModel;
using StandbyAndTimer.Core.Models;
using StandbyAndTimer.Services;

namespace StandbyAndTimer.ViewModels;

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    // Requests of another program (ControlPipeServer), on the UI thread: the
    // same code as the buttons, so the window, the tray and the saved settings
    // follow.

    /// <summary>The state (or the page) after the request, or null when Windows refused it.</summary>
    internal async Task<ControlAnswer?> HandleControlAsync(ControlRequest request)
    {
        switch (request.Command)
        {
            case ControlCommand.Page:
                return new ControlAnswer(null, ShowControlPage(request.Page!, request.FromAdmin));
            case ControlCommand.Act:
                return new ControlAnswer(null, await ActOnControlPageAsync(request).ConfigureAwait(true));
            case ControlCommand.Purge:
                if (!await PurgeForControlAsync().ConfigureAwait(true)) return null;
                break;
            case ControlCommand.Timer:
                await SetTimerAsync(request.On == true).ConfigureAwait(true);
                break;
            case ControlCommand.AutoPurge when AutoPurgeEnabled != request.On:
                ToggleAutoPurge();
                break;
            case ControlCommand.GameMode:
                GameModeEnabled = request.On == true;
                break;
        }
        return new ControlAnswer(BuildControlStatus());
    }

    private async Task<bool> PurgeForControlAsync()
    {
        StatusMessage = _localization.GetString("Str_Status_Purging");
        if (await _purgeService.PurgeAsync(PurgeTrigger.Manual).ConfigureAwait(true))
            return true;   // RecordPurge, queued before this line runs, has said how much was freed
        StatusMessage = _localization.GetString("Str_Status_PurgeFail");
        return false;
    }

    private async Task SetTimerAsync(bool on)
    {
        if (TimerActive != on)
        {
            await ToggleTimerResolutionAsync().ConfigureAwait(true);
        }
        else if (!on && (_timerPausedForIdle || _timerPausedForBattery))
        {
            // Off only for now: without this it would come back by itself.
            _timerPausedForIdle    = false;
            _timerPausedForBattery = false;
            PersistSettings();
        }
    }

    private ControlStatus BuildControlStatus() => new(
        ControlVersion,
        new ControlTimer(TimerActive, TimerActive ? ActualTimerMs : _timerService.QueryCurrentMs(), TimerLock.ToString()),
        AutoPurgeEnabled, GameModeEnabled, RunningGameNames, SelectedPurgeKind.ToString(),
        LoadedPurgeStats.Recent.FirstOrDefault() is { } last
            ? new ControlPurge(last.At, last.Kind.ToString(), last.Trigger.ToString(), last.FreedMb)
            : null);

    private static readonly string ControlVersion =
        typeof(MainViewModel).Assembly.GetName().Version?.ToString(3) ?? "";
}
