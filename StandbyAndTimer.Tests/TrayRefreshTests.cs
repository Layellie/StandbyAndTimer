using System.Reflection;
using System.Runtime.InteropServices;
using StandbyAndTimer.Services.Maintenance;
using StandbyAndTimer.Services.Tray;

namespace StandbyAndTimer.Tests;

// The tooltip and the menu labels used to be rebuilt every 3 seconds for as
// long as the app ran. Now they are rebuilt when someone is about to look:
// the mouse reaches the icon, or the menu opens.
public class TrayRefreshTests
{
    [Fact]
    public void The_mouse_reaching_the_icon_asks_for_a_refresh_once_not_for_every_move()
    {
        var tray = new TrayIconService(new FakeLocalization());
        int asked = 0;
        tray.RefreshRequested += (_, _) => asked++;

        tray.OnHover(nowMs: 10_000);
        tray.OnHover(nowMs: 10_010);
        tray.OnHover(nowMs: 10_900);
        Assert.Equal(1, asked);

        tray.OnHover(nowMs: 11_000);   // a second later: the numbers may have moved
        Assert.Equal(2, asked);
    }

    // A menu text takes "&" as "the next letter is the shortcut key".
    [Fact]
    public Task A_game_name_keeps_its_ampersand_in_the_menu() => StaTask.Run(() =>
    {
        var tray = new TrayIconService(new FakeLocalization());
        tray.Initialize(System.Drawing.SystemIcons.Application, activeIcon: null);
        try
        {
            tray.Refresh(new Core.Models.TrayState(true, 0, ActiveGames: ["Ratchet & Clank"]));
            var item = (System.Windows.Forms.ToolStripMenuItem)typeof(TrayIconService)
                .GetField("_activeGameMenuItem", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(tray)!;
            Assert.Contains("Ratchet && Clank", item.Text);
        }
        finally { tray.Dispose(); }
        return true;
    });

    [Fact]
    public void The_very_first_move_asks_even_right_after_start()
    {
        var tray = new TrayIconService(new FakeLocalization());
        int asked = 0;
        tray.RefreshRequested += (_, _) => asked++;

        tray.OnHover(nowMs: 0);

        Assert.Equal(1, asked);
    }

    // What Explorer sends for a double click: down, up, double, up. The icon
    // answered both the click and the double click, so the window opened and
    // hid again.
    [Theory]
    [InlineData(1, new[] { WmLButtonDown, WmLButtonUp })]
    [InlineData(1, new[] { WmLButtonDown, WmLButtonUp, WmLButtonDblClk, WmLButtonUp })]
    public Task A_click_or_a_double_click_toggles_the_window_once(int expected, int[] messages) => StaTask.Run(() =>
    {
        var tray = new TrayIconService(new FakeLocalization());
        int toggles = 0;
        tray.ToggleRequested += (_, _) => toggles++;
        tray.Initialize(System.Drawing.SystemIcons.Application, activeIcon: null);
        try
        {
            IntPtr hwnd = IconWindow(tray);
            foreach (int m in messages) SendMessage(hwnd, WmTrayMouse, 1, m);
        }
        finally { tray.Dispose(); }

        Assert.Equal(expected, toggles);
        return true;
    });

    private const int WmLButtonDown = 0x201, WmLButtonUp = 0x202, WmLButtonDblClk = 0x203;
    private const int WmTrayMouse   = 0x400 + 1024;   // WinForms' NotifyIcon callback message

    // The hidden window NotifyIcon gets the taskbar's mouse messages on.
    private static IntPtr IconWindow(TrayIconService tray)
    {
        const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
        object icon = typeof(TrayIconService).GetField("_notifyIcon", Private)!.GetValue(tray)!;
        var window = icon.GetType().GetFields(Private).Select(f => f.GetValue(icon)).OfType<System.Windows.Forms.NativeWindow>().Single();
        return window.Handle;
    }

    [DllImport("user32.dll")]
    private static extern nint SendMessage(nint hwnd, int msg, nint wParam, nint lParam);
}
