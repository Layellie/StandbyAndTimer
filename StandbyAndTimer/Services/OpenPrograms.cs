using System.IO;
using StandbyAndTimer.Services.Native;

namespace StandbyAndTimer.Services;

/// <summary>
/// The programs with a window open right now, for ADD: a game can be ticked
/// instead of finding its .exe. Looked up when the dialog opens, never on a timer.
/// </summary>
internal static class OpenPrograms
{
    /// <summary>Candidate: window title, exe path, and the exe's file name as the source.</summary>
    internal static Task<IReadOnlyList<InstalledGameCandidate>> ListAsync(CancellationToken ct) => Task.Run(() =>
        Pick(TopLevelWindows(), Environment.GetFolderPath(Environment.SpecialFolder.Windows)), ct);

    /// <summary>
    /// One entry per exe, in window order (the one used last comes first).
    /// Left out: Windows' own programs, the names detection ignores (browsers,
    /// chat, players, this app), and processes that do not tell their path.
    /// </summary>
    internal static IReadOnlyList<InstalledGameCandidate> Pick(
        IEnumerable<(string? Path, string Title)> windows, string windowsDirectory)
    {
        string windowsPrefix = windowsDirectory.TrimEnd('\\') + "\\";
        var seen  = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var found = new List<InstalledGameCandidate>();
        foreach (var (path, title) in windows)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrWhiteSpace(title)
                || path.StartsWith(windowsPrefix, StringComparison.OrdinalIgnoreCase)
                || GameDetectionService.IsIgnoredProcess(Path.GetFileNameWithoutExtension(path))
                || !seen.Add(path))
                continue;
            found.Add(new InstalledGameCandidate(title.Trim(), path, Path.GetFileName(path)));
        }
        return found;
    }

    // What the taskbar shows, roughly: visible, titled, no tool window, no
    // dialog of another window, not cloaked (suspended Store apps).
    private static List<(string? Path, string Title)> TopLevelWindows()
    {
        var windows = new List<(string?, string)>();
        var paths   = new Dictionary<uint, string?>();
        var title   = new char[256];
        NativeMethods.EnumWindows((hwnd, lParam) =>
        {
            if (!NativeMethods.IsWindowVisible(hwnd)
                || NativeMethods.GetWindow(hwnd, NativeMethods.GW_OWNER) != IntPtr.Zero
                || (NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE) & NativeMethods.WS_EX_TOOLWINDOW) != 0
                || (NativeMethods.DwmGetWindowAttribute(hwnd, NativeMethods.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0))
                return true;
            int length = NativeMethods.GetWindowText(hwnd, title, title.Length);
            if (length <= 0) return true;

            _ = NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
            if (!paths.TryGetValue(pid, out string? path))
                paths[pid] = path = GameDetectionService.ImagePath(pid);
            windows.Add((path, new string(title, 0, length)));
            return true;
        }, IntPtr.Zero);
        return windows;
    }
}
