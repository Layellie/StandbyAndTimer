using System.Diagnostics;
using System.IO;
using System.Windows;
using StandbyAndTimer.Services;

namespace StandbyAndTimer.Views;

// Stand-alone window we spin up when an unhandled exception fires. It owns
// its own theme (via the merged Theme.xaml) so it can render even if the
// main window has been disposed by the crash. "Open GitHub issue" copies the
// details and opens the project's bug report form, so a report takes one
// paste instead of remembering to copy a stack trace.
public partial class CrashReporterWindow : Window
{
    private const string GitHubIssuesNewUrl =
        "https://github.com/Layellie/StandbyAndTimer/issues/new";

    private readonly string _details;

    public CrashReporterWindow(string details)
    {
        _details = details;
        InitializeComponent();
        DetailsBox.Text = details;
    }

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        if (TryCopyDetails())
            StatusText.Text = Application.Current.Resources["Str_Crash_Copied"] as string ?? "Copied";
    }

    private void OnOpenIssueClick(object sender, RoutedEventArgs e)
    {
        if (TryCopyDetails())
            StatusText.Text = Application.Current.Resources["Str_Crash_PasteHint"] as string ?? "Copied";
        try
        {
            using var p = Process.Start(IssueStartInfo(UpdateService.CurrentVersion(), DiagnosticsReport.WindowsVersion()));
        }
        catch (Exception ex)
        {
            Logger.Warn($"CrashReporter.OpenIssue: {ex.Message}");
        }
    }

    // Clipboard.SetText can throw if another process holds the clipboard
    // open. Logged, and the dialog stays up: a second crash inside the crash
    // dialog would be worse.
    private bool TryCopyDetails()
    {
        try
        {
            Clipboard.SetText(_details);
            return true;
        }
        catch (Exception ex)
        {
            Logger.Warn($"CrashReporter.Copy: {ex.Message}");
            return false;
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    /// <summary>
    /// The bug report form with the app and Windows version filled in; the
    /// details themselves go through the clipboard. They used to ride in the
    /// address (up to ~8 KB, cut at 6000 characters) handed to ShellExecute
    /// by this elevated process, so the browser could start elevated too.
    /// Now the address is short and explorer.exe (the running, non-elevated
    /// shell) opens it, as with the release page.
    /// </summary>
    internal static ProcessStartInfo IssueStartInfo(string appVersion, string windows)
    {
        string version = appVersion.Split('+')[0];   // no build metadata ("3.0.10+abc123")
        string url = $"{GitHubIssuesNewUrl}?template=bug_report.yml"
                   + $"&title={Uri.EscapeDataString("[crash] ")}"
                   + $"&version={Uri.EscapeDataString("v" + version)}"
                   + $"&os={Uri.EscapeDataString(windows)}";
        string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        return new ProcessStartInfo(explorer, $"\"{url}\"") { UseShellExecute = false };
    }
}
