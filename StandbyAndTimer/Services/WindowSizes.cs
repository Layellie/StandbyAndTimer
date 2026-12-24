using System.Windows;
using StandbyAndTimer.Core.Models;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace StandbyAndTimer.Services;

/// <summary>
/// The window sizes, in WPF units (1/96 inch), and where the window goes
/// when it changes. The spacing that belongs to each size is in
/// Views/Styles/Size.{Compact,Medium,Large}.xaml.
/// </summary>
internal static class WindowSizes
{
    internal static Size Of(WindowSize size) => size switch
    {
        WindowSize.Large  => new Size(912, 624),
        WindowSize.Medium => new Size(836, 572),
        _                 => new Size(760, 520),
    };

    /// <summary>The size to use on a screen: the wanted one, or the biggest below it that fits next to the taskbar.</summary>
    internal static WindowSize Fitting(WindowSize wanted, Size workArea)
    {
        bool Fits(WindowSize size) => Of(size).Width <= workArea.Width && Of(size).Height <= workArea.Height;

        if (wanted == WindowSize.Large && !Fits(wanted)) wanted = WindowSize.Medium;
        return Fits(wanted) ? wanted : WindowSize.Compact;
    }

    /// <summary>The top left corner after a resize: the same middle, moved only as far as the work area asks for.</summary>
    internal static Point Resized(Rect window, Size newSize, Rect workArea) => new(
        KeepInside(window.X + (window.Width  - newSize.Width)  / 2, newSize.Width,  workArea.Left, workArea.Right),
        KeepInside(window.Y + (window.Height - newSize.Height) / 2, newSize.Height, workArea.Top,  workArea.Bottom));

    // The start wins when there is not enough room, so the title bar stays reachable.
    private static double KeepInside(double position, double length, double start, double end) =>
        Math.Max(start, Math.Min(position, end - length));
}
