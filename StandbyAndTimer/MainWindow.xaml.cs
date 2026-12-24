using System.ComponentModel;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using StandbyAndTimer.Core.Models;
using StandbyAndTimer.Services;
using StandbyAndTimer.Services.Native;
using StandbyAndTimer.ViewModels;

namespace StandbyAndTimer;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;

    private bool _forceClose;

    // Tray state. The window used to stay Visible off-screen at Opacity 0 so
    // Windows 11 would not ignore the timer request of a hidden window. The
    // process opts out of that throttling (App.DisablePowerThrottling), and
    // measured with the window really hidden the system stayed at 0.5 ms
    // while a game held 1 ms; a visible window kept rendering (bindings tick
    // every second) and held its GPU resources for nothing.
    private bool   _offscreen;
    private double _savedLeft = double.NaN;
    private double _savedTop  = double.NaN;

    /// <param name="size">The saved size: the view model has not loaded the settings yet at start-up.</param>
    public MainWindow(MainViewModel viewModel, WindowSize size = WindowSize.Compact)
    {
        InitializeComponent();
        _wantedSize = size;
        ApplyWindowSize();
        DataContext = viewModel;
        _vm = viewModel;
        _vm.Settings.PropertyChanged += OnSettingsPropertyChanged;
    }

    private bool _closed;

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _vm.Settings.PropertyChanged -= OnSettingsPropertyChanged;
        base.OnClosed(e);
    }

    // ── Window size (Settings → Appearance) ──────────────────────────────────

    // App.xaml: 0 styles, 1 palette (ThemeService), 2 strings (LocalizationService).
    private const int SizeSlot = 3;
    private WindowSize  _wantedSize;
    private WindowSize? _shownSize;

    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SettingsViewModel.SelectedWindowSize)) return;
        _wantedSize = _vm.Settings.SelectedWindowSize;
        ApplyWindowSize();
        if (_shownSize != _wantedSize) _vm.Settings.ReportWindowSizeTooBig();
    }

    /// <summary>
    /// Gives the window the wanted size and the spacing that goes with it, or
    /// a smaller one where the screen has no room for it. A window that is already
    /// placed grows around its middle and stays inside the work area.
    /// </summary>
    private void ApplyWindowSize()
    {
        Rect area = CurrentWorkArea();
        WindowSize size = WindowSizes.Fitting(_wantedSize, area.Size);
        if (size == _shownSize) return;
        _shownSize = size;

        // Compact is what App.xaml starts with: nothing to load then.
        var slots = Application.Current.Resources.MergedDictionaries;
        string file = $"Views/Styles/Size.{size}.xaml";
        if (slots[SizeSlot].Source?.OriginalString.EndsWith(file, StringComparison.OrdinalIgnoreCase) != true)
            slots[SizeSlot] = new ResourceDictionary { Source = new Uri($"/StandbyAndTimer;component/{file}", UriKind.Relative) };

        var newSize = WindowSizes.Of(size);
        if (!double.IsNaN(Width) && !double.IsNaN(Left) && !double.IsNaN(Top))
        {
            var corner = WindowSizes.Resized(new Rect(Left, Top, Width, Height), newSize, area);
            Left = corner.X;
            Top  = corner.Y;
        }
        Width  = newSize.Width;
        Height = newSize.Height;
    }

    /// <summary>The work area (screen without the taskbar) the window is on, in WPF units.</summary>
    private Rect CurrentWorkArea()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var info = new NativeMethods.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.MONITORINFO>() };
        if (hwnd == IntPtr.Zero ||
            !NativeMethods.GetMonitorInfo(NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST), ref info))
            return SystemParameters.WorkArea;   // not placed yet: the primary screen

        var dpi = VisualTreeHelper.GetDpi(this);
        var work = info.rcWork;
        return new Rect(work.Left / dpi.DpiScaleX, work.Top / dpi.DpiScaleY,
                        (work.Right - work.Left) / dpi.DpiScaleX, (work.Bottom - work.Top) / dpi.DpiScaleY);
    }

    // ── Dark title bar (DWM) ──────────────────────────────────────────────────

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        ApplyDarkTitleBar(hwnd);
        if (!AllowsTransparency)
        {
            ApplyBorderColor(hwnd);
            ApplyRoundedCorners(hwnd);
        }
    }

    // WindowStyle=None windows get square corners by default. Ask DWM for
    // the standard Windows 11 rounding. Cosmetic only: Windows 10 does not
    // know attribute 33 and just returns an error code, leaving the corners
    // square.
    private static void ApplyRoundedCorners(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        int pref = NativeMethods.DWMWCP_ROUND;
        _ = NativeMethods.DwmSetWindowAttribute(
            hwnd, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int));
    }

    // Windows 11 draws a 1 px border of its own on the outermost ring of the
    // window, dark grey by default: a dark outline around a light theme. Give
    // it the theme's border colour, at start-up and when the theme changes.
    // Cosmetic only (Windows 10 refuses the attribute and keeps its border).
    // Skipped for AllowsTransparency windows, whose outer XAML Border draws
    // the themed rounded rim directly.
    internal static void ApplyBorderColor(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        if (HwndSource.FromHwnd(hwnd)?.RootVisual is Window { AllowsTransparency: true }) return;
        if (Application.Current?.Resources["BorderColor"] is not SolidColorBrush brush) return;
        int colorRef = ColorRef(brush.Color);
        _ = NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_BORDER_COLOR, ref colorRef, sizeof(int));
    }

    /// <summary>A COLORREF is 0x00BBGGRR.</summary>
    internal static int ColorRef(System.Windows.Media.Color c) => c.R | (c.G << 8) | (c.B << 16);

    internal static void ApplyDarkTitleBar(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        int dark = (Application.Current?.Resources["DwmDarkMode"] as int?) ?? 1;
        // Cosmetic-only; if the OS happens to refuse the attribute (older
        // Win10 builds, RDP, etc.) we simply get a default title bar.
        _ = NativeMethods.DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
    }

    // ── Close → "run in background / exit" overlay ───────────────────────────

    public event EventHandler? MinimizedToTrayOnClose;

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_forceClose) return;
        e.Cancel = true;
        if (_vm.SystemSettings.CloseToTrayDirectly)
        {
            // Later, not now: when the app exits (tray menu, update, sign-out)
            // WPF raises Closing too and then closes the window anyway, and
            // that asked for the "still running in the background" balloon.
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_closed) return;
                HideOffscreen();
                MinimizedToTrayOnClose?.Invoke(this, EventArgs.Empty);
            }));
            return;
        }
        CloseDialog.Show();
    }

    private void OnCloseDialogMinimize(object? sender, EventArgs e) => HideOffscreen();

    private void OnCloseDialogExit(object? sender, EventArgs e)
    {
        _forceClose = true;
        Application.Current.Shutdown();
    }

    // ── Off-screen "tray" mode ────────────────────────────────────────────────

    /// <summary>True while the window is hidden in the tray.</summary>
    internal bool IsOffscreen => _offscreen;

    /// <summary>
    /// HWND of this window's HwndSource. Becomes non-zero after Show() forces
    /// SourceInitialized. HotkeyService attaches here so WM_HOTKEY messages
    /// route through our WndProc.
    /// </summary>
    internal IntPtr WindowHandle =>
        new System.Windows.Interop.WindowInteropHelper(this).Handle;

    internal void HideOffscreen()
    {
        if (_offscreen) return;
        _offscreen = true;

        // Minimised, Left/Top are not where the window was: RestoreBounds is.
        if (IsVisible && RestoreBounds is { IsEmpty: false } place)
        {
            _savedLeft = place.Left;
            _savedTop  = place.Top;
        }

        WindowState   = WindowState.Normal;
        ShowInTaskbar = false;
        // The HWND must exist even if the window was never shown (start-up
        // with -hidden): hotkeys and the single-instance signal attach to it.
        new WindowInteropHelper(this).EnsureHandle();
        Hide();
        SetRenderMode(RenderMode.SoftwareOnly);   // let WPF drop its GPU resources while hidden
        // Once the hide has been processed: give the memory the window no
        // longer needs back to Windows (games can use that RAM).
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(TrimWorkingSet));
    }

    /// <summary>True once the window has been opened.</summary>
    internal bool HasBeenShown => Volatile.Read(ref _showGeneration) > 0;

    /// <summary>
    /// After a hidden start: shows the window once, cloaked (nothing on
    /// screen, no taskbar button, no focus), and hides it again, so the first
    /// open from the tray is not the one that loads and lays everything out.
    /// Show and Hide run in one go on the UI thread: the user's own open
    /// cannot land between them. In a real log that first open took
    /// 834-1084 ms and later ones 13-18 ms. Measured with the files already in
    /// Windows' cache, three runs each: first open 114 -> 32 ms, private memory in the
    /// tray 51 -> 57 MB, which is what it was anyway after the first open.
    /// </summary>
    internal void WarmUp()
    {
        if (!_offscreen || HasBeenShown) return;
        var hwnd = new WindowInteropHelper(this).EnsureHandle();
        int on = 1, off = 0;
        if (NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_CLOAK, ref on, sizeof(int)) != 0)
            return;   // it would be seen

        var clock = System.Diagnostics.Stopwatch.StartNew();
        ShowActivated = false;
        try
        {
            Show();
            Hide();
        }
        finally
        {
            ShowActivated = true;
            _ = NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_CLOAK, ref off, sizeof(int));
        }
        Services.Logger.Info($"Window prepared in the tray in {clock.ElapsedMilliseconds} ms");
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(TrimWorkingSet));
    }

    internal void ShowFromOffscreen()
    {
        PlaceFromTray();
        _offscreen = false;
        // A drive may have been plugged in (or pulled) since the list was last seen.
        _ = _vm.RefreshMissingGamesAsync();
        _ = _vm.CheckOtherToolsAsync();   // ISLC & co. (once per session each)

        Opacity       = 1;
        ShowInTaskbar = true;
        ApplyWindowSize();   // the resolution may have changed while hidden

        // The window comes back in software rendering (HideOffscreen left it
        // there) and takes the GPU once it is on screen: see UseGpu.
        if (!IsVisible) ShowCloaked(onScreen: UseGpu);
        else            UseGpu();
        Activate();
    }

    /// <summary>Where it was before it went to the tray, or the middle of the screen. A window that is open stays where it is.</summary>
    private void PlaceFromTray()
    {
        if (!_offscreen) return;
        if (!double.IsNaN(_savedLeft))
        {
            Left = _savedLeft;
            Top  = _savedTop;
        }
        else
        {
            var area = SystemParameters.WorkArea;
            Left = area.Left + (area.Width  - Width)  / 2;
            Top  = area.Top  + (area.Height - Height) / 2;
        }
    }

    /// <summary>
    /// Switches rendering to the GPU, after the window is on screen. The
    /// first frame of every show is drawn in software: setting up Direct3D
    /// before the show kept the window back (measured, open from tray:
    /// 266 ms with the GPU first, 166 ms with the first frame in software;
    /// a 760x520 window of text and boxes draws in a few milliseconds
    /// either way). While it is shown the window is rendered by the GPU as
    /// before; hidden, it gives the GPU back (HideOffscreen).
    /// </summary>
    internal void UseGpu()
    {
        if (_offscreen) return;   // hidden again meanwhile
        if (RenderOptions.ProcessRenderMode == RenderMode.SoftwareOnly)
            RenderOptions.ProcessRenderMode = RenderMode.Default;
        SetRenderMode(RenderMode.Default);
    }

    // ── Show without an empty frame ──────────────────────────────────────────
    // Between Show() and the first frame reaching the screen, DWM shows the
    // bare window: an empty dark grey box, measured 80-140 ms on a direct
    // start and 130-160 ms when opening from the tray (the switch back from
    // software to GPU rendering). Cloak the window until DWM really has its
    // content. WPF's own signals don't fit: its "rendered" events come about
    // 100 ms before the content is on screen, and the UI thread stays busy
    // for ~200 ms inside Show() while the render thread already presents.
    // So a background thread watches what DWM holds for the window (plain
    // Win32 calls, no WPF objects) and uncloaks once the content is in.
    // PrintWindow still waits for the UI thread, so the window appears when
    // Show() is done, ~25 ms after the content could first be on screen
    // (measured); the start-up work moved out of the way (window icon, tray)
    // more than makes up for that on a direct start.

    private const int UncloakPollMs     = 4;
    private const int UncloakFallbackMs = 1000;
    private int _showGeneration;

    // Captures what DWM holds for the window into one reused bitmap and
    // looks at the left and right gutters at mid-height (window background,
    // outside every card): the theme AppBg there means the content is in.
    // Any failure counts as "in", so this check never keeps the window hidden.
    private sealed class ContentProbe(IntPtr hwnd, System.Windows.Media.Color appBg) : IDisposable
    {
        private System.Drawing.Bitmap? _bmp;

        public bool ContentOnScreen()
        {
            if (!NativeMethods.GetWindowRect(hwnd, out var r)) return true;
            int w = r.Right - r.Left, h = r.Bottom - r.Top;
            if (w <= 16 || h <= 16) return true;
            if (_bmp is null || _bmp.Width != w || _bmp.Height != h)
            {
                _bmp?.Dispose();
                _bmp = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            }
            using (var g = System.Drawing.Graphics.FromImage(_bmp))
            {
                IntPtr hdc = g.GetHdc();
                try { if (!NativeMethods.PrintWindow(hwnd, hdc, NativeMethods.PW_RENDERFULLCONTENT)) return true; }
                finally { g.ReleaseHdc(hdc); }
            }
            return Near(_bmp.GetPixel(6, h / 2)) && Near(_bmp.GetPixel(w - 7, h / 2));
        }

        private bool Near(System.Drawing.Color c) =>
            Math.Abs(c.R - appBg.R) <= 3 && Math.Abs(c.G - appBg.G) <= 3 && Math.Abs(c.B - appBg.B) <= 3;

        public void Dispose() => _bmp?.Dispose();
    }

    /// <param name="onScreen">Runs on the UI thread once the window is visible.</param>
    internal void ShowCloaked(Action? onScreen = null)
    {
        var hwnd = new WindowInteropHelper(this).EnsureHandle();
        var appBg = (TryFindResource("AppBg") as SolidColorBrush)?.Color;
        int on = 1;
        if (appBg is null || NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_CLOAK, ref on, sizeof(int)) != 0)
        {
            Show();   // no colour to check, or DWM refused (RDP, old build): plain show, as before
            if (onScreen is not null) Dispatcher.BeginInvoke(DispatcherPriority.Background, onScreen);
            return;
        }

        // A newer show (hide + show again quickly) owns the cloak from then on.
        int generation = Interlocked.Increment(ref _showGeneration);
        var color = appBg.Value;
        var watcher = new Thread(() =>
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            int checks = 0;
            bool inPlace = false;
            using (var probe = new ContentProbe(hwnd, color))
            {
                while (clock.ElapsedMilliseconds < UncloakFallbackMs && Volatile.Read(ref _showGeneration) == generation)
                {
                    Thread.Sleep(UncloakPollMs);
                    checks++;
                    try { inPlace = probe.ContentOnScreen(); }
                    catch { inPlace = true; }
                    if (inPlace) break;
                }
            }
            // A newer show owns the cloak now; onScreen still runs (it may set up the tray).
            if (Volatile.Read(ref _showGeneration) == generation)
            {
                int off = 0;
                _ = NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_CLOAK, ref off, sizeof(int));
                Services.Logger.Info($"Window shown after {clock.ElapsedMilliseconds} ms " +
                                     $"({(inPlace ? "content on screen" : "1 s fallback")}, {checks} checks)");
            }
            if (onScreen is not null) Dispatcher.BeginInvoke(DispatcherPriority.Background, onScreen);
        }) { IsBackground = true, Name = "UncloakWatcher" };
        watcher.Start();
        Show();
    }

    private void SetRenderMode(RenderMode mode)
    {
        if (HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.CompositionTarget is { } target)
            target.RenderMode = mode;
    }

    // Once the window is in the tray: one compacting collection that hands the
    // managed heap's free space back to Windows, then the working-set trim.
    // Showing the window grows what the heap keeps committed (16.5 MB, from
    // 4-5 MB) and it stayed committed while the app sat in the tray. Measured
    // 75 s after reaching the tray, same build with and without, two runs:
    // private memory after a visible start 70-72 -> 59 MB, after an open from
    // the tray 70-71 -> 59-61 MB, after a hidden start 61-62 -> 58 MB. The
    // collection takes 7-16 ms, once per hide, at idle priority. The GPU was
    // not the cause: switching the whole process to software here changed
    // nothing.
    private void TrimWorkingSet()
    {
        if (!_offscreen) return;   // shown again meanwhile
        System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        if (!NativeMethods.SetProcessWorkingSetSize(NativeMethods.GetCurrentProcess(), -1, -1))
            Services.Logger.Warn($"Working set trim failed: {System.Runtime.InteropServices.Marshal.GetLastWin32Error()}");
    }
    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        if (WindowState == WindowState.Minimized)
            Dispatcher.BeginInvoke(new Action(HideOffscreen));
    }

    // ── Outer corner clip + Title bar window controls ────────────────────────

    private void OnRootGridSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width <= 0 || e.NewSize.Height <= 0) return;
        var clip = new RectangleGeometry(new Rect(0, 0, e.NewSize.Width, e.NewSize.Height), 15, 15);
        clip.Freeze();
        RootGrid.Clip = clip;
    }

    private void OnTitleBarDrag(object? sender, EventArgs e)
    {
        try { DragMove(); }
        catch (InvalidOperationException) { /* mouse button already released */ }
    }

    private void OnTitleBarMinimize(object? sender, EventArgs e) => WindowState = WindowState.Minimized;

    private void OnTitleBarClose(object? sender, EventArgs e) => Close();

    // ── Game list drag-and-drop (forwarded from cards:GameModeCard) ──────────

    private void OnGameDropped(object? sender, string path) => _vm.AddGameFromPath(path);

    private void OnGameLaunchRequested(object? sender, Core.Models.GameEntry game) => _vm.LaunchGame(game);

    private void OnGameReordered(object? sender, Views.Cards.GameReorderRequest request) =>
        _vm.ReorderGame(request.Source, request.Target, request.InsertAfter);
}
