using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using StandbyAndTimer.Core.Models;

namespace StandbyAndTimer.Services;

/// <summary>What the "Copy for report" text says about the app's state right now.</summary>
internal sealed record DiagnosticsInfo
{
    public bool          TimerOn            { get; init; }
    public double        ActualTimerMs      { get; init; }
    public TimerLockMode TimerLock          { get; init; }
    public int           TimerTargetUnits   { get; init; } = 5000;
    public bool          GlobalTimerOn      { get; init; }
    public bool          GlobalTimerRestart { get; init; }
    public bool          AutoPurge          { get; init; }
    public bool          AutoPurgeIdleOnly  { get; init; }
    public bool          AutoPurgeInGames    { get; init; }
    public bool          AutoPurgeUsePercent { get; init; }
    public int           StandbyLimitMb      { get; init; }
    public int           FreeLimitMb         { get; init; }
    public int           StandbyLimitPercent { get; init; }
    public int           FreeLimitPercent    { get; init; }
    public bool          LightPurge         { get; init; }
    public bool          DeepPurge          { get; init; }
    public long          TotalRamMb         { get; init; }
    public long          FreeRamMb          { get; init; }
    public long          StandbyRamMb       { get; init; }
    public bool          GameMode           { get; init; }
    public IReadOnlyList<GameEntry> Games   { get; init; } = [];
    public string        Language           { get; init; } = "";
    public string        Theme              { get; init; } = "";
    public string        WindowSize         { get; init; } = "";
    public bool          IncludeBetaUpdates { get; init; }
    public GamingInfo?   GamingHealth       { get; init; }
}

/// <summary>
/// The text behind Settings -> Recent logs -> "Copy for report": app and
/// Windows version, the app's state and the last log lines, for a bug report
/// the user pastes into a GitHub issue. Games are named by their exe only and
/// the user folder in any path becomes <c>\Users\&lt;user&gt;</c>, so the
/// text carries neither the account name nor the folder layout.
/// </summary>
internal static partial class DiagnosticsReport
{
    // "C:\Users\samet\..." -> "C:\Users\<user>\...", any drive, any case.
    [GeneratedRegex(@"(?<=\\Users\\)[^\\/\r\n""';]+", RegexOptions.IgnoreCase)]
    private static partial Regex UserFolder();

    internal static string Redact(string text) => UserFolder().Replace(text, "<user>");

    internal static string Build(DiagnosticsInfo s, string appVersion, string windows, string runtime,
                                 bool elevated, string logTail)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.AppendLine(inv, $"StandbyAndTimer {appVersion}");
        sb.AppendLine(windows);
        sb.AppendLine(inv, $"{runtime}, administrator: {YesNo(elevated)}");
        sb.AppendLine(inv, $"Language / theme / window: {s.Language} / {s.Theme} / {s.WindowSize}");
        sb.AppendLine(inv, $"Update channel: {(s.IncludeBetaUpdates ? "beta" : "stable")}");
        sb.AppendLine();

        string targetMs = (Math.Clamp(s.TimerTargetUnits, 5000, 10_000) / 10_000.0).ToString("F1", inv);
        sb.AppendLine(inv, $"Timer: {OnOff(s.TimerOn)}, system timer now {s.ActualTimerMs.ToString("F3", inv)} ms, lock: {s.TimerLock}, target: {targetMs} ms");
        sb.AppendLine(inv, $"Timer for all games (GlobalTimerResolutionRequests): {OnOff(s.GlobalTimerOn)}{(s.GlobalTimerRestart ? ", waiting for a restart" : "")}");
        if (s.GamingHealth is { } gh)
        {
            sb.AppendLine(inv, $"Gaming settings: HAGS={Tri(gh.Hags)}, DirectFlip={Tri(gh.WindowedGameOptimization)}, VBS={Tri(gh.VbsEnabled)}, MemoryIntegrity={Tri(gh.MemoryIntegrity)}, BackgroundRecording={Tri(gh.BackgroundRecording)}, GameMode={Tri(gh.GameMode)}");
        }

        string mode = s.DeepPurge ? "deep" : s.LightPurge ? "light" : "normal";
        string when = s.AutoPurgeIdleOnly ? ", only when idle" : s.AutoPurgeInGames ? ", only while a game runs" : "";
        string limits = s.AutoPurgeUsePercent
            ? $"standby at least {s.StandbyLimitPercent}%, free below {s.FreeLimitPercent}%"
            : $"standby at least {s.StandbyLimitMb} MB, free below {s.FreeLimitMb} MB";
        sb.AppendLine(inv, $"Auto purge: {OnOff(s.AutoPurge)}, {limits}{when}, {mode} purge");
        sb.AppendLine(inv, $"Memory: {s.TotalRamMb} MB total, {s.FreeRamMb} MB free, {s.StandbyRamMb} MB standby");

        sb.AppendLine(inv, $"Game mode: {OnOff(s.GameMode)}, {s.Games.Count} game(s) listed");
        foreach (var g in s.Games)
        {
            var notes = new List<string>();
            if (g.Priority != GamePriority.High) notes.Add(g.Priority.ToString());
            if (g.AutoAdded)    notes.Add("auto");
            if (g.IsMissing)    notes.Add("missing");
            if (g.BoostRefused) notes.Add("refused the priority");
            if (!g.TimerInGame) notes.Add("no timer");
            sb.AppendLine(inv, $"  {Path.GetFileName(g.ExecutablePath)}{(notes.Count > 0 ? " (" + string.Join(", ", notes) + ")" : "")}");
        }

        sb.AppendLine();
        sb.AppendLine("Last log lines:");
        sb.Append(string.IsNullOrWhiteSpace(logTail) ? "(none)" + Environment.NewLine : logTail);
        return Redact(sb.ToString());
    }

    private static string OnOff(bool v) => v ? "on" : "off";
    private static string YesNo(bool v) => v ? "yes" : "no";
    private static string Tri(bool? v)  => v is null ? "n/a" : OnOff(v.Value);

    /// <summary>"Windows 11 Home 24H2 (build 26100.4061), X64": ProductName says Windows 10 on 11, so the build decides.</summary>
    internal static string WindowsVersion()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            string build   = key?.GetValue("CurrentBuild") as string ?? Environment.OSVersion.Version.Build.ToString(CultureInfo.InvariantCulture);
            string edition = key?.GetValue("EditionID") as string ?? "";
            string display = key?.GetValue("DisplayVersion") as string ?? "";
            string ubr     = key?.GetValue("UBR") is int u ? "." + u.ToString(CultureInfo.InvariantCulture) : "";
            string name    = int.TryParse(build, out int b) && b >= 22000 ? "Windows 11" : "Windows 10";
            return $"{name} {edition} {display} (build {build}{ubr}), {RuntimeInformation.OSArchitecture}".Replace("  ", " ", StringComparison.Ordinal);
        }
        catch (Exception ex)
        {
            Logger.Warn($"DiagnosticsReport: Windows version not read: {ex.Message}");
            return Environment.OSVersion.VersionString;
        }
    }

    internal static bool IsElevated()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }
}
