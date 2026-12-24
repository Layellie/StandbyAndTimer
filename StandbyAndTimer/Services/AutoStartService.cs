using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Security.Principal;
using System.Xml.Linq;
using StandbyAndTimer.Core.Interfaces;
using StandbyAndTimer.Infrastructure;

namespace StandbyAndTimer.Services;

internal sealed class AutoStartService : IAutoStartService
{
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    // What "schtasks /create" leaves at Windows' defaults, and has no switch
    // for. Measured on a task without a priority (default 7): below-normal
    // CPU, low I/O and memory priority 2. With 4: normal, normal, 5, the same
    // as a program started by hand.
    private static readonly (string Name, string Value)[] TaskSettings =
    [
        ("DisallowStartIfOnBatteries", "false"),
        ("StopIfGoingOnBatteries",     "false"),
        ("ExecutionTimeLimit",         "PT0S"),    // none; the default ends the app after 72 hours
        ("Priority",                   "4"),
    ];

    // The definition goes to the Task Scheduler directly (COM). "schtasks
    // /create /xml" reads it from a file, which this elevated app would have
    // to put where any program of the user could change it first.
    private const int TaskValidateOnly = 1, TaskUpdate = 4, TaskCreateOrUpdate = 6;
    private const int LogonInteractiveToken = 3;

    public Task<bool> EnableAsync(string executablePath) => Task.Run(() =>
    {
        try
        {
            using var user = WindowsIdentity.GetCurrent();
            Register(RootFolder(), TaskXml(executablePath, user.User!.Value), TaskCreateOrUpdate);
            return true;
        }
        catch (Exception ex)
        {
            Logger.Warn($"Auto-start task: {ex.GetBaseException().Message}");
            return false;
        }
    });

    public Task<bool?> IsEnabledAsync() => Task.Run<bool?>(() =>
    {
        try
        {
            return IsEnabled(AppConstants.AutoStartTaskName);
        }
        catch (Exception ex)
        {
            Logger.Warn($"Auto-start task state: {ex.GetBaseException().Message}");
            return null;
        }
    });

    /// <summary>False as well when there is no such task. Throws when the Task Scheduler cannot be asked.</summary>
    internal static bool IsEnabled(string taskName) =>
        FindTask(RootFolder(), taskName) is { } task && (bool)Get(task, "Enabled")!;

    public Task UpgradeAsync() => Task.Run(() =>
    {
        try
        {
            object folder = RootFolder();
            if (FindTask(folder, AppConstants.AutoStartTaskName) is not { } task) return;   // auto-start is off
            if (Upgraded((string)Get(task, "Xml")!) is not { } xml) return;
            Register(folder, xml, TaskUpdate);
            Logger.Info("Auto-start task: now runs at normal priority, on battery and without a time limit");
        }
        catch (Exception ex)
        {
            Logger.Warn($"Auto-start task upgrade: {ex.GetBaseException().Message}");
        }
    });

    /// <summary>The task: at logon, elevated, <c>-hidden</c>, like a program started by hand otherwise.</summary>
    internal static string TaskXml(string executablePath, string userSid) =>
        new XElement(Ns + "Task", new XAttribute("version", "1.2"),
            new XElement(Ns + "Triggers", new XElement(Ns + "LogonTrigger")),
            new XElement(Ns + "Principals",
                new XElement(Ns + "Principal", new XAttribute("id", "Author"),
                    new XElement(Ns + "UserId", userSid),
                    new XElement(Ns + "LogonType", "InteractiveToken"),
                    new XElement(Ns + "RunLevel", "HighestAvailable"))),
            new XElement(Ns + "Settings", TaskSettings.Select(s => new XElement(Ns + s.Name, s.Value))),
            new XElement(Ns + "Actions", new XAttribute("Context", "Author"),
                new XElement(Ns + "Exec",
                    new XElement(Ns + "Command", $"\"{executablePath}\""),
                    new XElement(Ns + "Arguments", "-hidden")))).ToString();

    /// <summary>
    /// A task made with schtasks (3.0.13 and older, and the installer) with
    /// the settings above; null when there is nothing to do. Such a task names
    /// no priority. One that does is ours already, or was saved in the Task
    /// Scheduler window, and its settings are then the user's own.
    /// </summary>
    internal static string? Upgraded(string taskXml)
    {
        var root = XDocument.Parse(taskXml).Root!;
        if (root.Element(Ns + "Settings") is not { } settings || settings.Element(Ns + "Priority") is not null)
            return null;
        foreach (var (name, value) in TaskSettings)
            settings.SetElementValue(Ns + name, value);
        return root.ToString();
    }

    /// <summary>Has the Task Scheduler check a definition; nothing is registered. Throws when it refuses.</summary>
    internal static void Validate(string taskXml) => Register(RootFolder(), taskXml, TaskValidateOnly);

    private static object RootFolder()
    {
        object service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)!)!;
        Call(service, "Connect");
        return Call(service, "GetFolder", "\\")!;
    }

    private static object? FindTask(object folder, string taskName)
    {
        try { return Call(folder, "GetTask", taskName); }
        catch (Exception ex) when (ex.GetBaseException() is FileNotFoundException) { return null; }
    }

    private static void Register(object folder, string xml, int flags) =>
        Call(folder, "RegisterTask", AppConstants.AutoStartTaskName, xml, flags, null, null, LogonInteractiveToken, null);

    private static object? Call(object target, string method, params object?[] args) =>
        target.GetType().InvokeMember(method, BindingFlags.InvokeMethod, null, target, args, CultureInfo.InvariantCulture);

    private static object? Get(object target, string property) =>
        target.GetType().InvokeMember(property, BindingFlags.GetProperty, null, target, null, CultureInfo.InvariantCulture);

    public Task<bool> DisableAsync() =>
        RunSchtasksAsync($"/delete /tn \"{AppConstants.AutoStartTaskName}\" /f");

    // Returns true if schtasks ran to completion with exit code 0. Errors
    // (process couldn't start, timeout, non-zero exit, sandboxed environment)
    // all surface as `false` so the caller can show the user a failure status
    // — previously the result was swallowed and a failed AutoStart toggle
    // would silently leave the UI checkbox ON with no scheduled task behind it.
    internal static Task<bool> RunSchtasksAsync(string args) => Task.Run(() =>
    {
        try
        {
            // Full path: this process is elevated, and a bare name is also
            // looked up in the current directory (Setup.iss uses {sys} too).
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), args)
            {
                WindowStyle    = ProcessWindowStyle.Hidden,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            string? failure = p is null ? "did not start"
                : !p.WaitForExit(5_000) ? "no answer within 5 s"
                : p.ExitCode != 0 ? $"exit code {p.ExitCode}"
                : null;
            if (failure is not null) Logger.Warn($"schtasks ({args}): {failure}");
            return failure is null;
        }
        catch (Exception ex)
        {
            Logger.Warn($"schtasks ({args}): {ex.Message}");
            return false;
        }
    });
}
