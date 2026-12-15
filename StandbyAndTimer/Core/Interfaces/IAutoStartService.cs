namespace StandbyAndTimer.Core.Interfaces;

public interface IAutoStartService
{
    /// <summary>Registers the executable in Task Scheduler to run at logon with highest privileges. Returns true on success.</summary>
    Task<bool> EnableAsync(string executablePath);

    /// <summary>Whether Windows starts the app at logon: the task exists and is switched on. Null when that could not be read.</summary>
    Task<bool?> IsEnabledAsync();

    /// <summary>Gives a task made by an older version (or the installer) the settings a new one gets. Does nothing without a task.</summary>
    Task UpgradeAsync();

    /// <summary>Removes the scheduled task if it exists. Returns true on success.</summary>
    Task<bool> DisableAsync();
}
