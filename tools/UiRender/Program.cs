using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using StandbyAndTimer;
using StandbyAndTimer.Core.Interfaces;
using StandbyAndTimer.Core.Models;
using StandbyAndTimer.Services;
using StandbyAndTimer.ViewModels;
using WinForms = System.Windows.Forms;

// No-op stand-in for every service interface: void → nothing, value types →
// default, Task → completed, Task<T> → completed default. Nothing touches
// the registry, the system timer, the standby list or processes.
public class NullProxy : DispatchProxy
{
    protected override object? Invoke(MethodInfo? m, object?[]? args)
    {
        var rt = m!.ReturnType;
        if (rt == typeof(void)) return null;
        if (rt == typeof(Task)) return Task.CompletedTask;
        if (rt.IsGenericType && rt.GetGenericTypeDefinition() == typeof(Task<>))
        {
            var arg = rt.GetGenericArguments()[0];
            var def = arg.IsValueType ? Activator.CreateInstance(arg) : null;
            return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(arg).Invoke(null, [def]);
        }
        return rt.IsValueType ? Activator.CreateInstance(rt) : null;
    }
}

// Timer stand-in: records Activate/Deactivate, never calls NtSetTimerResolution.
public sealed class FakeTimer : ITimerResolutionService
{
    public int Activations, Deactivations;
    public bool IsActive { get; private set; }
    public uint TargetUnits { get; set; } = 5000;
    public event EventHandler<double>? ResolutionMeasured { add { } remove { } }
    public double Activate() { Activations++; IsActive = true; return TargetUnits / 10_000.0; }
    public Task<double> ActivateAsync(CancellationToken ct = default) => Task.FromResult(Activate());
    public void Deactivate() { Deactivations++; IsActive = false; }
    public double QueryCurrentMs() => IsActive ? TargetUnits / 10_000.0 : 15.625;   // Windows' own value with the app's timer off
    public void Dispose() { }
}

// Settings stand-in that returns a given snapshot from Load.
public sealed class FixedSettings(AppSettings toLoad, List<AppSettings> saved) : ISettingsService
{
    public AppSettings Load() => toLoad;
    public void Save(AppSettings settings) => saved.Add(settings);
}

// Records every Save (in memory only — never touches the registry).
public sealed class RecordingSettings(List<AppSettings> saved) : ISettingsService
{
    public AppSettings Load() => new();
    public void Save(AppSettings settings) => saved.Add(settings);
}

public sealed class FakeLoc : ILocalizationService
{
    public Language CurrentLanguage { get; set; } = Language.English;
    public void SetLanguage(Language lang) => CurrentLanguage = lang;
    public string GetString(string key) => Application.Current.Resources[key] as string ?? key;
    public event EventHandler? LanguageChanged { add { } remove { } }
}

// Windows 11 that already has the switch on, changed after the last boot:
// the System settings panel renders its "restart pending" state. Writes
// are accepted and go nowhere.
public sealed class FakeGlobalTimer : IGlobalTimerSetting
{
    public bool IsSupported => true;
    public bool IsEnabled { get; private set; } = true;
    public bool TrySetEnabled(bool enabled) { IsEnabled = enabled; return true; }
    public DateTime LastBootUtc => DateTime.UtcNow.AddHours(-1);
}

// Maintenance rows with fixed sizes: one not found, one blocked by a game.
public sealed class FakeCleanupTarget(string id, CleanupScan scan, bool blocked = false) : ICleanupTarget
{
    public string Id => id;
    public bool BlockedWhileGameRuns => blocked;
    public Task<CleanupScan> ScanAsync(CancellationToken ct) => Task.FromResult(scan);
    public Task<CleanupResult> CleanAsync(CancellationToken ct) => Task.FromResult(new CleanupResult(scan.Bytes, scan.Files, 2));
}

public sealed class FakeSystemInfo : ISystemInfoService
{
    public PowerPlanInfo? GetPowerPlan() => new(Guid.Empty, "Ultimate Performance");
    public IReadOnlyList<PageFileInfo> GetPageFiles() => [new("C:", 4096, 1210, true)];
    public GamingInfo GetGamingInfo() => new(true, true, true, true, VbsEnabled: true, WindowedGameOptimization: true);
    public PowerMode GetPowerMode() => PowerMode.BestPowerEfficiency;   // the longest label
}

// InMemoryCleanupStatsStore is internal to the app; UiRender cannot see internals.
public sealed class MemCleanupStore : ICleanupStatsStore
{
    private CleanupStats _stats = new();
    public CleanupStats Load() => _stats;
    public void Save(CleanupStats stats) => _stats = stats;
}

public sealed class FakeDownloads : IDownloadsService
{
    private static readonly DownloadEntry[] Entries =
    [
        new(@"C:\Users\x\Downloads\Win11_24H2.iso", "Win11_24H2.iso", false, 5_800L << 20, new DateTime(2026, 9, 3)),
        new(@"C:\Users\x\Downloads\SteamSetup.exe", "SteamSetup.exe", false, 2L << 20, new DateTime(2026, 10, 1)),
        new(@"C:\Users\x\Downloads\screenshots", "screenshots", true, 640L << 20, new DateTime(2026, 10, 12)),
        new(@"C:\Users\x\Downloads\driver_566.36.exe", "driver_566.36.exe", false, 712L << 20, new DateTime(2026, 8, 20)),
    ];
    public string? FolderPath => @"C:\Users\x\Downloads";
    public Task<CleanupScan> ScanAsync(CancellationToken ct) => Task.FromResult(new CleanupScan(true, Entries.Sum(e => e.Bytes), Entries.Length));
    public Task<IReadOnlyList<DownloadEntry>> ListAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<DownloadEntry>>(Entries);
    public Task<IReadOnlyList<DownloadEntry>> MoveToRecycleBinAsync(IReadOnlyList<DownloadEntry> entries) => Task.FromResult<IReadOnlyList<DownloadEntry>>([]);
}

public static class Program
{
    static T Null<T>() where T : class => DispatchProxy.Create<T, NullProxy>();
    static Uri Pack(string rel) => new($"pack://application:,,,/StandbyAndTimer;component/{rel}");
    static readonly List<string> Report = [];
    static void Log(string s) { Report.Add(s); Console.WriteLine(s); }

    static void SetField(object o, string name, object? value)
    {
        var f = o.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new MissingFieldException(o.GetType().Name, name);
        f.SetValue(o, value);
    }

    /// <summary>
    /// A copy of the screen shot whose four corners are cut to the window's
    /// rounded shape (anti-aliased, transparent outside), so the README images
    /// do not show the desktop behind the window. The cut lies 1.5 px inside the
    /// arc: right on it sits Windows' own anti-aliased rim, a light grey line.
    /// Straight edges are left alone.
    /// </summary>
    internal static System.Drawing.Bitmap RoundWindowCorners(System.Drawing.Bitmap shot, double radius)
    {
        var result = new System.Drawing.Bitmap(shot.Width, shot.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = System.Drawing.Graphics.FromImage(result))
            g.DrawImage(shot, 0, 0, shot.Width, shot.Height);

        double cut = radius - 1.5;
        int n = (int)Math.Ceiling(radius);
        for (int py = 0; py < n; py++)
            for (int px = 0; px < n; px++)
            {
                // Distance of the pixel centre from the arc's centre (radius, radius) in the top-left corner.
                double dx = radius - (px + 0.5), dy = radius - (py + 0.5);
                if (dx <= 0 || dy <= 0) continue;                       // not in the corner square
                double coverage = Math.Clamp(cut - Math.Sqrt(dx * dx + dy * dy) + 0.5, 0, 1);
                if (coverage >= 1) continue;
                foreach (var (x, y) in new[] { (px, py), (shot.Width - 1 - px, py), (px, shot.Height - 1 - py), (shot.Width - 1 - px, shot.Height - 1 - py) })
                {
                    var c = result.GetPixel(x, y);
                    result.SetPixel(x, y, System.Drawing.Color.FromArgb((int)Math.Round(c.A * coverage), c.R, c.G, c.B));
                }
            }
        return result;
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);

    // Keeps a window off the screen although Windows counts it as visible:
    // these renders also run while somebody plays or works.
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    static void Cloak(IntPtr hwnd)
    {
        int on = 1;
        System.Runtime.InteropServices.Marshal.ThrowExceptionForHR(DwmSetWindowAttribute(hwnd, 13 /* DWMWA_CLOAK */, ref on, sizeof(int)));
    }

    static void Pump()
    {
        for (int i = 0; i < 3; i++)
            Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ContextIdle, () => { });
    }

    // Lays out every visible text tooltip on this page and checks the text
    // against the tooltip's background. Never opened: an open one appears at
    // the mouse, on top of whatever the user is doing (a game). The app-wide TextBlock style once drew near-white text on
    // the light system tooltip (an empty white box in the dark themes).
    static int CheckToolTips(FrameworkElement root, string where)
    {
        static double Lum(Color c)
        {
            static double Ch(byte v) { double x = v / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
            return 0.2126 * Ch(c.R) + 0.7152 * Ch(c.G) + 0.0722 * Ch(c.B);
        }
        var owners = Walk(root).OfType<FrameworkElement>()
            .Where(f => f.IsVisible && f.ToolTip is string s && s.Length > 0).ToList();
        int bad = 0;
        double worst = double.MaxValue;
        foreach (var owner in owners)
        {
            var tip = new ToolTip();
            tip.BeginInit();
            tip.Content = owner.ToolTip;
            tip.EndInit();   // takes the app's ToolTip style, as opening does
            tip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            tip.Arrange(new Rect(tip.DesiredSize));
            var text = Walk(tip).OfType<TextBlock>().FirstOrDefault();
            var fg = (text?.Foreground as SolidColorBrush)?.Color;
            var bg = (tip.Background as SolidColorBrush)?.Color;
            if (fg is null || bg is null) { bad++; Log($"  FAIL [{where}] tooltip \"{owner.ToolTip}\": no text or background"); continue; }
            double l1 = Lum(fg.Value), l2 = Lum(bg.Value);
            double ratio = (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);
            worst = Math.Min(worst, ratio);
            if (ratio < 4.5) { bad++; Log($"  FAIL [{where}] tooltip \"{owner.ToolTip}\": contrast {ratio:0.0} ({fg} on {bg})"); }
        }
        Pump();
        Log($"  {(bad == 0 ? "OK  " : "FAIL")} [{where}] {owners.Count} tooltip(s) readable" + (owners.Count > 0 ? $", lowest contrast {worst:0.0}" : ""));
        return bad > 0 ? 1 : 0;
    }

    static IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        yield return root;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var d in Walk(VisualTreeHelper.GetChild(root, i))) yield return d;
    }

    static string Describe(FrameworkElement fe)
    {
        var parts = new List<string>();
        for (DependencyObject? d = fe; d is not null && parts.Count < 4; d = VisualTreeHelper.GetParent(d))
            if (d is UserControl uc) { parts.Add(uc.GetType().Name); break; }
        return $"{fe.GetType().Name}{(string.IsNullOrEmpty(fe.Name) ? "" : "#" + fe.Name)} in {string.Join("/", parts)}";
    }

    // Text that does not fit its box (NoWrap → clipped; "…"-trimming is set
    // on purpose and not counted), panels whose content wants more height
    // than they got, and anything drawn outside its card. Returns the count,
    // which goes into the exit code.
    static int CheckLayout(FrameworkElement root, string tag)
    {
        int issues = 0;
        double dpi = VisualTreeHelper.GetDpi(root).PixelsPerDip;
        foreach (var d in Walk(root))
        {
            if (d is TextBlock tb && tb.IsVisible && !string.IsNullOrEmpty(tb.Text)
                && tb.TextWrapping == TextWrapping.NoWrap && tb.TextTrimming == TextTrimming.None
                && tb.ActualWidth > 0)
            {
                var ft = new FormattedText(tb.Text, CultureInfo.CurrentUICulture, tb.FlowDirection,
                    new Typeface(tb.FontFamily, tb.FontStyle, tb.FontWeight, tb.FontStretch),
                    tb.FontSize, Brushes.Black, dpi);
                double need = ft.WidthIncludingTrailingWhitespace + tb.Padding.Left + tb.Padding.Right;
                if (need > tb.ActualWidth + 0.5)
                {
                    issues++;
                    Log($"  FAIL [{tag}] TEXT DOES NOT FIT ({need:F0} > {tb.ActualWidth:F0} px): \"{tb.Text}\" — {Describe(tb)}");
                }
            }
            // Element rendered wider/taller than the slot its parent gave it:
            // WPF keeps the desired size and clips (or overdraws siblings),
            // so ActualWidth alone never shows the overflow.
            if (d is FrameworkElement fe && fe.IsVisible && fe.ActualWidth > 0
                && VisualTreeHelper.GetParent(fe) is UIElement parent
                && !IsInsideScrollContent(fe))
            {
                var slot = System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(fe);
                if (!slot.IsEmpty && slot.Width > 0)
                {
                    var m = fe.Margin;
                    double availW = slot.Width - m.Left - m.Right;
                    double availH = slot.Height - m.Top - m.Bottom;
                    if (fe.ActualWidth > availW + 0.5 || fe.ActualHeight > availH + 0.5)
                    {
                        issues++;
                        string what = fe is TextBlock t ? $" \"{t.Text}\"" : "";
                        Log($"  FAIL [{tag}] EXCEEDS SLOT ({fe.ActualWidth:F0}x{fe.ActualHeight:F0} in {availW:F0}x{availH:F0}){what} — {Describe(fe)}");
                    }
                }
            }
            if (d is Panel p && p.IsVisible && p.ActualHeight > 0)
            {
                double want = p.DesiredSize.Height - p.Margin.Top - p.Margin.Bottom;
                if (want > p.ActualHeight + 0.5 && p is not VirtualizingPanel)
                {
                    issues++;
                    Log($"  FAIL [{tag}] PANEL CLIPPED VERTICALLY (wants {want:F0}, has {p.ActualHeight:F0} px) — {Describe(p)}");
                }
            }
        }
        issues += CheckInsideCards(root, tag);
        issues += CheckNames(root, tag);
        if (issues == 0) Log($"  [{tag}] layout OK: no clipped text or panels, nothing outside its card");
        return issues;
    }

    // What a screen reader says for a control. The label beside a switch or a
    // box is a separate text, so the control itself needs the name; a text
    // box would otherwise be announced by its value. A button counts as named
    // by its own text, except a hotkey button, whose text is only the keys.
    static int CheckNames(FrameworkElement root, string tag)
    {
        int issues = 0;
        foreach (var c in Walk(root).OfType<Control>())
        {
            if (!c.IsVisible || c.TemplatedParent is ComboBox or Slider) continue;
            bool ownText = c is ContentControl { Content: string text } && text.Any(ch => char.IsLetterOrDigit(ch) || ch == '%')
                        && c is not Button { Command: not null, CommandParameter: "purge" or "timer" or "autopurge" };
            bool named = ownText || System.Windows.Automation.AutomationProperties.GetName(c).Length > 0;
            if (named || c is not (CheckBox or TextBox or ComboBox or Slider or Button)) continue;
            issues++;
            Log($"  FAIL [{tag}] NO SCREEN READER NAME — {Describe(c)}, tooltip \"{c.ToolTip}\"");
        }
        return issues;
    }

    // A panel squeezed by its row keeps arranging children at their full
    // size, and WPF clips DesiredSize to the space offered, so the checks
    // above cannot see it (the Hotkeys card cut off at the window bottom
    // passed them). Instead: every visible element must lie within the
    // nearest bordered ancestor (a card / dialog) on screen.
    static int CheckInsideCards(FrameworkElement root, string tag)
    {
        int issues = 0;
        foreach (var fe in Walk(root).OfType<FrameworkElement>())
        {
            if (!fe.IsVisible || fe.ActualHeight <= 0 || fe.ActualWidth <= 0 || IsInsideScrollContent(fe)) continue;
            Border? card = null;
            for (var a = VisualTreeHelper.GetParent(fe); a is not null; a = VisualTreeHelper.GetParent(a))
                if (a is Border { BorderThickness.Top: > 0 } b && b.ActualHeight > 0) { card = b; break; }
            if (card is null) continue;

            var tl = fe.TranslatePoint(new Point(0, 0), card);
            bool outside = tl.Y + fe.ActualHeight > card.ActualHeight + 0.5 || tl.X + fe.ActualWidth > card.ActualWidth + 0.5
                        || tl.Y < -0.5 || tl.X < -0.5;
            if (!outside) continue;
            issues++;
            Log($"  FAIL [{tag}] OUTSIDE CARD ({tl.X:F0},{tl.Y:F0} {fe.ActualWidth:F0}x{fe.ActualHeight:F0} in card {card.ActualWidth:F0}x{card.ActualHeight:F0}) — {Describe(fe)}");
            break;   // the first one names the problem; its children would repeat it
        }
        return issues;
    }

    // Vertical centre of the visible ink of an element, in relativeTo's
    // coordinates; null when blank. relativeTo is rendered at 4x on its
    // background (AppBg) and the element's rectangle is scanned for pixels
    // that differ from it, so a quarter-pixel offset shows.
    static double? InkCentreY(FrameworkElement el, FrameworkElement relativeTo)
    {
        const double k = 4;
        int w = (int)Math.Ceiling(relativeTo.ActualWidth * k), h = (int)Math.Ceiling(relativeTo.ActualHeight * k);
        var bgBrush = (SolidColorBrush)Application.Current.Resources["AppBg"];
        var area = new Rect(0, 0, relativeTo.ActualWidth, relativeTo.ActualHeight);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(bgBrush, null, area);
            dc.DrawRectangle(new VisualBrush(relativeTo) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, area);
        }
        var bmp = new RenderTargetBitmap(w, h, 96 * k, 96 * k, PixelFormats.Pbgra32);
        bmp.Render(dv);
        var px = new byte[w * h * 4];
        bmp.CopyPixels(px, w * 4, 0);

        var o = el.TranslatePoint(new Point(0, 0), relativeTo);
        int x0 = (int)(o.X * k), x1 = Math.Min(w, (int)((o.X + el.ActualWidth) * k));
        int y0 = (int)(o.Y * k), y1 = Math.Min(h, (int)((o.Y + el.ActualHeight) * k));
        var bg = bgBrush.Color;
        int top = -1, bottom = -1;
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
            {
                int i = (y * w + x) * 4;   // BGRA
                int d = Math.Abs(px[i] - bg.B) + Math.Abs(px[i + 1] - bg.G) + Math.Abs(px[i + 2] - bg.R);
                if (d > 60) { if (top < 0) top = y; bottom = y; break; }
            }
        return top < 0 ? null : (top + bottom + 1) / 2.0 / k;
    }

    // Content of a ScrollViewer is allowed to be larger than its viewport.
    static bool IsInsideScrollContent(DependencyObject d)
    {
        for (var p = VisualTreeHelper.GetParent(d); p is not null; p = VisualTreeHelper.GetParent(p))
            if (p is ScrollContentPresenter) return true;
        return false;
    }

    // 4x render (384 dpi) of one element, for pixel-level inspection.
    static void SaveZoomed(FrameworkElement fe, string path, double k = 4)
    {
        // RenderTargetBitmap draws a nested element at its offset inside the
        // parent; go through a VisualBrush so it lands at (0,0). Paint the
        // page background underneath, as the real window does.
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var r = new Rect(0, 0, fe.ActualWidth, fe.ActualHeight);
            dc.DrawRectangle((Brush)Application.Current.Resources["AppBg"], null, r);
            dc.DrawRectangle(new VisualBrush(fe) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, r);
        }
        var bmp = new RenderTargetBitmap((int)Math.Ceiling(fe.ActualWidth * k), (int)Math.Ceiling(fe.ActualHeight * k), 96 * k, 96 * k, PixelFormats.Pbgra32);
        bmp.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    // The tab highlight slides for 200 ms after a tab change and modals fade in
    // over 120 ms: render the settled page, not a mid-transition frame.
    static void SettleAnimations(FrameworkElement fe)
    {
        for (int i = 0; i < 40 && (
                 Walk(fe).OfType<FrameworkElement>().Any(e => e.RenderTransform is TranslateTransform t && t.HasAnimatedProperties)
              || Walk(fe).OfType<ContentControl>().Any(c => c.HasContent && c.Opacity < 0.999)); i++)
        {
            Pump();
            System.Threading.Thread.Sleep(16);
        }
    }

    static void Save(FrameworkElement fe, string path)
    {
        SettleAnimations(fe);
        var bmp = new RenderTargetBitmap((int)Math.Ceiling(fe.ActualWidth), (int)Math.Ceiling(fe.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bmp.Render(fe);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        enc.Save(fs);
        Log($"  saved {Path.GetFileName(path)} ({bmp.PixelWidth}x{bmp.PixelHeight})");
    }

    [STAThread]
    public static int Main(string[] args)
    {
        string outDir = args.Length > 0 && !args[0].StartsWith("--") ? args[0] : "ui-render-out";
        Directory.CreateDirectory(outDir);
        // The views drive real view models: their log lines (hotkeys rebound,
        // games added...) go next to the renders, not into the user's app log.
        Environment.SetEnvironmentVariable("STANDBYANDTIMER_LOG_DIR", Path.GetFullPath(Path.Combine(outDir, "log")));
        int failures = 0;

        // Root-relative pack URIs ("/app_icon.ico") resolve against the
        // resource assembly, which would otherwise be this renderer.
        // The public setter is one-shot and already locked to the entry
        // assembly, so swap the backing field (dev tool only).
        var raField = typeof(Application).GetField("_resourceAssembly", BindingFlags.Static | BindingFlags.NonPublic)
                      ?? throw new MissingFieldException("Application", "_resourceAssembly");
        raField.SetValue(null, typeof(MainWindow).Assembly);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var md = app.Resources.MergedDictionaries;
        md.Add(new ResourceDictionary { Source = Pack("Views/Styles/Theme.xaml") });
        md.Add(new ResourceDictionary { Source = Pack("Views/Styles/Palette.Dark.xaml") });
        md.Add(new ResourceDictionary { Source = Pack("Views/Strings/Strings.en-US.xaml") });
        md.Add(new ResourceDictionary { Source = Pack("Views/Styles/Size.Compact.xaml") });
        // --size Medium / Large: every page and dialog in that window size (Settings → Appearance).
        var size = args.SkipWhile(a => a != "--size").Skip(1).Select(Enum.Parse<WindowSize>).FirstOrDefault();
        Size windowSize = SizeOf(size);
        static Size SizeOf(WindowSize s) => s switch { WindowSize.Large => new(912, 624), WindowSize.Medium => new(836, 572), _ => new(760, 520) };
        // --only Dark,Black: just these themes, "rest" for the accent themes. Parts can run at the same time, each with its own folder.
        string[]? only = args.SkipWhile(a => a != "--only").Skip(1).FirstOrDefault()?.Split(',');
        bool Wanted(string part) => only is null || only.Contains(part);

        var loc = new FakeLoc();
        var settingsVm = new SettingsViewModel(Null<IAutoStartService>(), loc, Null<ISettingsService>(),
                                               Null<IUpdateService>(), Null<IThemeService>(), Null<ILogTailReader>());
        SetField(settingsVm, "_selectedWindowSize", size);
        var systemVm = new SystemViewModel(new FakeGlobalTimer());
        systemVm.Initialize(promptAnswered: true, setByApp: true, changedUtc: DateTime.UtcNow, bootValue: false,
                            cooldownEnabled: true, cooldownSeconds: 60);
        var maintenance = new MaintenanceViewModel(
        [
            new FakeCleanupTarget("nvidia-shader", new CleanupScan(true, 1_200L << 20, 3400), blocked: true),
            new FakeCleanupTarget("amd-shader", CleanupScan.NotFound, blocked: true),
            new FakeCleanupTarget("intel-shader", new CleanupScan(true, 180L << 20, 420), blocked: true),
            new FakeCleanupTarget("directx-shader", new CleanupScan(true, 320L << 20, 900), blocked: true),
            new FakeCleanupTarget("steam-shader", new CleanupScan(true, 2_400L << 20, 5200), blocked: true),
            new FakeCleanupTarget("thumbnail-cache", new CleanupScan(true, 95L << 20, 42)),
            new FakeCleanupTarget("launcher-caches", new CleanupScan(true, 620L << 20, 1800)),
            new FakeCleanupTarget("driver-leftovers", new CleanupScan(true, 1_100L << 20, 700)),
            new FakeCleanupTarget("user-temp", new CleanupScan(true, 845L << 20, 1200)),
            new FakeCleanupTarget("windows-temp", new CleanupScan(true, 120L << 20, 300)),
            new FakeCleanupTarget("windows-update", new CleanupScan(true, 2_300L << 20, 40)),
            new FakeCleanupTarget("delivery-optimization", new CleanupScan(true, 1_300L << 20, 30)),
            new FakeCleanupTarget("crash-dumps", new CleanupScan(true, 410L << 20, 12)),
            new FakeCleanupTarget("system-crash-dumps", new CleanupScan(true, 2_100L << 20, 4)),
            new FakeCleanupTarget("windows-logs", new CleanupScan(true, 640L << 20, 90)),
            new FakeCleanupTarget("windows-old", new CleanupScan(true, 18_500L << 20, 98_000)),
            new FakeCleanupTarget("recycle-bin", new CleanupScan(true, 310L << 20, 25)),
        ], new MemCleanupStore(), new FakeSystemInfo(), Null<ISystemToolLauncher>(), new FakeDownloads(), loc);
        var vm = new MainViewModel(Null<ITimerResolutionService>(), Null<IStandbyPurgeService>(),
                                   Null<IMemoryMonitorService>(), Null<ISettingsService>(), loc,
                                   Null<IGameDetectionService>(), settingsVm, systemVm, maintenance: maintenance);
        // UiRender has no InternalsVisibleTo (only StandbyAndTimer.Tests does), so the
        // internal members are reached by reflection, as the purge history sample already is.
        const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        typeof(MainViewModel).GetProperty("ScanInstalledGames", Any)!.SetValue(vm,
            (Func<CancellationToken, Task<IReadOnlyList<InstalledGameCandidate>>>)(_ => Task.FromResult<IReadOnlyList<InstalledGameCandidate>>(
            [
                new("Counter-Strike 2", @"C:\Windows\System32\notepad.exe", "Steam"),
                new("Cyberpunk 2077", @"C:\Games\Cyberpunk 2077\bin\x64\Cyberpunk2077.exe", "Steam"),
                new("Alan Wake 2", @"C:\Games\AlanWake2\AlanWake2.exe", "Epic"),
            ])));
        typeof(MainViewModel).GetProperty("ListOpenPrograms", Any)!.SetValue(vm,
            (Func<CancellationToken, Task<IReadOnlyList<InstalledGameCandidate>>>)(_ => Task.FromResult<IReadOnlyList<InstalledGameCandidate>>(
            [
                new("Hades II", @"C:\Windows\System32\notepad.exe", "Hades2.exe"),
                new("A window title that is long enough to be cut off in the list of open programs here", @"C:\Games\Long\Long.exe", "AVeryLongExecutableName-Win64-Shipping.exe"),
                new("notes.txt", @"C:\Tools\Editor.exe", "Editor.exe"),
            ])));
        maintenance.Initialize(null);
        typeof(MaintenanceViewModel).GetProperty("AnyGameRunning", Any)!.SetValue(maintenance, (Func<bool>)(() => true));   // NVIDIA row: blocked
        typeof(MaintenanceViewModel).GetProperty("Now", Any)!.SetValue(maintenance, (Func<DateTime>)(() => new DateTime(2026, 10, 16, 22, 0, 0)));
        var cleanupStats = (CleanupStats)typeof(MaintenanceViewModel).GetProperty("Stats", Any)!.GetValue(maintenance)!;
        foreach (var (at, id, mb, skipped) in new[] {
            (new DateTime(2026, 10, 9, 18, 0, 0), "windows-update", 2_100L, 0),
            (new DateTime(2026, 10, 16, 20, 5, 0), "user-temp", 812L, 14),
            (new DateTime(2026, 10, 16, 21, 40, 0), "nvidia-shader", 1_150L, 0) })
            cleanupStats.Add(new CleanupRecord(at, id, mb << 20, skipped));
        // RefreshAsync is internal: one helper for the renders below.
        void RefreshMaintenance() =>
            ((Task)typeof(MaintenanceViewModel).GetMethod("RefreshAsync", Any)!.Invoke(maintenance, [false])!).GetAwaiter().GetResult();

        // Sample data written straight to the backing fields: no OnXChanged
        // partials run, so nothing tries to persist.
        SetField(vm, "_totalRamMb", 16087L);
        SetField(vm, "_freeRamMb", 753L);
        SetField(vm, "_standbyRamMb", 2867L);
        // Purge history sample (oldest first; RecordPurge puts each on top),
        // spread over days so the totals and the date column show.
        typeof(MainViewModel).GetProperty("Now", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(vm, (Func<DateTime>)(() => new DateTime(2026, 10, 14, 22, 0, 0)));
        foreach (var (at, kind, trigger, mb) in new[] {
            (new DateTime(2026, 10, 2, 18, 30, 0),  PurgeKind.Normal, PurgeTrigger.Auto,      2210L),
            (new DateTime(2026, 10, 11, 23, 4, 12), PurgeKind.Deep,   PurgeTrigger.Manual,    3550L),
            (new DateTime(2026, 10, 14, 19, 2, 31), PurgeKind.Light,  PurgeTrigger.Manual,      12L),
            (new DateTime(2026, 10, 14, 20, 15, 48), PurgeKind.Normal, PurgeTrigger.Auto,     1843L),
            (new DateTime(2026, 10, 14, 21, 42, 5), PurgeKind.Deep,   PurgeTrigger.GameStart, 3124L) })
            typeof(MainViewModel).GetMethod("RecordPurge", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(vm, [new PurgeResult(at, kind, trigger, mb)]);
        SetField(vm, "_purgeCount", 3);
        SetField(vm, "_clearableMb", 2867L);
        SetField(vm, "_standbyLimitMb", 60);
        SetField(vm, "_freeLimitMb", 60);
        SetField(vm, "_standbyLimitPercent", 15);
        SetField(vm, "_freeLimitPercent", 8);
        SetField(vm, "_autoPurgeEnabled", false);
        SetField(vm, "_actualTimerMs", 0.5);
        SetField(vm, "_timerActive", true);
        SetField(vm, "_gameModeEnabled", true);
        vm.Games.Add(new GameEntry { DisplayName = "cs2.exe",      ExecutablePath = @"C:\Windows\System32\notepad.exe", IsRunning = true });
        vm.Games.Add(new GameEntry { DisplayName = "VALORANT", ExecutablePath = @"C:\Windows\explorer.exe", AutoAdded = true, BoostPriority = false });
        vm.Games.Add(new GameEntry { DisplayName = "EldenRingNightreignWithAVeryLongName", ExecutablePath = @"C:\Windows\regedit.exe", AutoAdded = true });
        SetField(settingsVm, "_autoStartEnabled", true);

        // Multi-line strings must keep their line breaks after XAML loading.
        foreach (var lang in new[] { "en-US", "tr-TR" })
        {
            md[2] = new ResourceDictionary { Source = Pack($"Views/Strings/Strings.{lang}.xaml") };
            vm.GetType().GetMethod("RelabelPurgeHistory", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(vm, null);   // history rows in this language
            foreach (var key in new[] { "Str_Wizard_Body", "Str_Tray_TooltipFormat" })
            {
                string v = loc.GetString(key);
                bool ok = v.Contains('\n');
                if (!ok) failures++;
                Log($"  {(ok ? "OK  " : "FAIL")} [{lang}] {key} keeps line breaks ({v.Count(ch => ch == '\n')} LF)");
            }
        }
        md[2] = new ResourceDictionary { Source = Pack("Views/Strings/Strings.en-US.xaml") };

        // ── Hotkey rebinding: logic checks with fake register/unregister ──
        // No real RegisterHotKey: the delegates only record calls. A combo in
        // `taken` is refused, like one owned by another application.
        var regLog = new List<string>();
        var taken  = new HashSet<string> { "Ctrl+Alt+K" };
        void SetInternal(string prop, object value) =>
            typeof(SettingsViewModel).GetProperty(prop, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(settingsVm, value);
        SetInternal("RegisterHotkey", new Func<string, string, bool>((id, text) => { regLog.Add($"reg {id}={text}"); return !taken.Contains(text); }));
        SetInternal("UnregisterHotkey", new Action<string>(id => regLog.Add($"unreg {id}")));
        int settingsChanged = 0;
        settingsVm.SettingsChanged += (_, _) => settingsChanged++;
        void Check(bool ok, string what) { if (!ok) failures++; Log($"  {(ok ? "OK  " : "FAIL")} hotkey: {what}"); }
        const uint CTRL = 2, ALT = 1, SHIFT = 4;
        {
            Log("== hotkey logic");
            // Format / Parse round trip
            foreach (var s in new[] { "Ctrl+Alt+P", "Shift+F9", "Ctrl+Shift+Win+0", "Alt+F24" })
                Check(HotkeyBinding.Parse(s)!.Format() == s, $"round trip {s} -> {HotkeyBinding.Parse(s)!.Format()}");
            Check(new HotkeyBinding(0, 'P').Format() is null, "no modifier formats to null");
            Check(new HotkeyBinding(CTRL, 0x09).Format() is null, "Tab (0x09) formats to null");

            settingsVm.StartHotkeyRecordingCommand.Execute("purge");
            Check(settingsVm.IsRecordingPurge && regLog.SequenceEqual(new[] { "unreg purge", "unreg timer", "unreg autopurge" }), $"start suspends all three [{string.Join(", ", regLog)}]");
            regLog.Clear();

            settingsVm.CompleteHotkeyRecording(0, 'P');
            Check(settingsVm.IsRecordingPurge && settingsVm.HotkeyError == loc.GetString("Str_Settings_HotkeyNeedsModifier"), "no modifier -> error, still recording");
            settingsVm.CompleteHotkeyRecording(CTRL | ALT, 0x09);
            Check(settingsVm.IsRecordingPurge && settingsVm.HotkeyError == loc.GetString("Str_Settings_HotkeyUnsupported"), "unsupported key -> error, still recording");
            settingsVm.CompleteHotkeyRecording(CTRL | ALT, 'T');
            Check(settingsVm.IsRecordingPurge && settingsVm.HotkeyError == loc.GetString("Str_Settings_HotkeyDuplicate"), "duplicate of timer -> error, still recording");
            Check(regLog.Count == 0 && settingsChanged == 0, "rejected combos register/persist nothing");

            settingsVm.CompleteHotkeyRecording(CTRL | SHIFT, 0x74); // Ctrl+Shift+F5
            Check(!settingsVm.IsRecordingPurge && settingsVm.PurgeHotkeyText == "Ctrl+Shift+F5" && settingsVm.HotkeyError == "", $"rebind purge -> {settingsVm.PurgeHotkeyText}");
            Check(settingsChanged == 1, $"rebind raises SettingsChanged once (got {settingsChanged})");
            Check(regLog.Contains("reg purge=Ctrl+Shift+F5") && regLog.Contains("reg timer=Ctrl+Alt+T"), $"both re-registered [{string.Join(", ", regLog)}]");
            regLog.Clear(); settingsChanged = 0;

            settingsVm.StartHotkeyRecordingCommand.Execute("timer");
            settingsVm.CompleteHotkeyRecording(CTRL | ALT, 'K');   // refused by "another app"
            Check(settingsVm.TimerHotkeyText == "Ctrl+Alt+T" && settingsVm.HotkeyError == loc.GetString("Str_Settings_HotkeyTaken") && settingsChanged == 0,
                  $"refused combo keeps Ctrl+Alt+T, shows error, no persist");
            Check(regLog.IndexOf("reg timer=Ctrl+Alt+T") > regLog.IndexOf("reg timer=Ctrl+Alt+K"), $"previous timer binding restored after the refusal [{string.Join(", ", regLog)}]");
            regLog.Clear();

            settingsVm.IsOpen = true;
            settingsVm.StartHotkeyRecordingCommand.Execute("timer");
            settingsVm.IsOpen = false;                              // leave the Settings tab
            Check(settingsVm.RecordingHotkeyId is null && regLog.Contains("reg purge=Ctrl+Shift+F5") && regLog.Contains("reg timer=Ctrl+Alt+T"),
                  $"leaving tab cancels + re-registers [{string.Join(", ", regLog)}]");

            // Third hotkey: duplicate detection covers it, and rebinding it works.
            settingsVm.StartHotkeyRecordingCommand.Execute("autopurge");
            Check(settingsVm.IsRecordingAutoPurge, "autopurge recording starts");
            settingsVm.CompleteHotkeyRecording(CTRL | SHIFT, 0x74);   // = purge's Ctrl+Shift+F5
            Check(settingsVm.IsRecordingAutoPurge && settingsVm.HotkeyError == loc.GetString("Str_Settings_HotkeyDuplicate"), "autopurge: purge's combo rejected as duplicate");
            regLog.Clear();
            settingsVm.CompleteHotkeyRecording(CTRL | ALT, 'U');
            Check(settingsVm.AutoPurgeHotkeyText == "Ctrl+Alt+U" && regLog.Contains("reg autopurge=Ctrl+Alt+U"), $"autopurge rebound -> {settingsVm.AutoPurgeHotkeyText}");
            SetField(settingsVm, "_autoPurgeHotkeyText", "Ctrl+Alt+O");

            // The hotkey's command really flips AUTO PURGE (and back).
            bool before = vm.AutoPurgeEnabled;
            vm.ToggleAutoPurgeCommand.Execute(null);
            Check(vm.AutoPurgeEnabled == !before && vm.StatusMessage == loc.GetString(before ? "Str_Status_AutoPurgeOff" : "Str_Status_AutoPurgeOn"),
                  $"ToggleAutoPurge flips {before} -> {vm.AutoPurgeEnabled}, status \"{vm.StatusMessage}\"");
            vm.ToggleAutoPurgeCommand.Execute(null);
            Check(vm.AutoPurgeEnabled == before, "ToggleAutoPurge flips back");

            // Import re-registers hotkeys (separate VM pair: ApplySettings
            // would otherwise wipe the screenshot sample data).
            {
                var sv2 = new SettingsViewModel(Null<IAutoStartService>(), loc, Null<ISettingsService>(),
                                                Null<IUpdateService>(), Null<IThemeService>(), Null<ILogTailReader>());
                _ = new MainViewModel(Null<ITimerResolutionService>(), Null<IStandbyPurgeService>(),
                                      Null<IMemoryMonitorService>(), Null<ISettingsService>(), loc,
                                      Null<IGameDetectionService>(), sv2);
                var log2 = new List<string>();
                typeof(SettingsViewModel).GetProperty("RegisterHotkey", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(sv2, new Func<string, string, bool>((id, text) => { log2.Add($"reg {id}={text}"); return !taken.Contains(text); }));
                typeof(SettingsViewModel).GetProperty("UnregisterHotkey", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(sv2, new Action<string>(id => log2.Add($"unreg {id}")));
                var apply = typeof(SettingsViewModel).GetMethod("ApplyImportedSettings", BindingFlags.Instance | BindingFlags.NonPublic)!;

                apply.Invoke(sv2, [new AppSettings { PurgeHotkey = "Ctrl+Alt+F9", TimerHotkey = "Shift+F8" }]);
                Check(sv2.PurgeHotkeyText == "Ctrl+Alt+F9" && log2.Contains("reg purge=Ctrl+Alt+F9") && log2.Contains("reg timer=Shift+F8") && log2.Contains("reg autopurge=Ctrl+Alt+O") && sv2.HotkeyError == "",
                      $"import re-registers both [{string.Join(", ", log2)}]");
                log2.Clear();
                apply.Invoke(sv2, [new AppSettings { PurgeHotkey = "Ctrl+Alt+P", TimerHotkey = "Ctrl+Alt+K" }]);   // K is "taken"
                Check(sv2.HotkeyError == string.Format(loc.GetString("Str_Settings_HotkeysTaken"), "Ctrl+Alt+K") && log2.Contains("reg timer=Ctrl+Alt+K"),
                      $"import with a taken combo reports it [{string.Join(", ", log2)}]");
            }

            // ── Game Mode auto-add ──
            {
                Log("== game mode auto-add");
                var detType = typeof(MainWindow).Assembly.GetType("StandbyAndTimer.Services.GameDetectionService")!;
                var det = Activator.CreateInstance(detType, nonPublic: true)!;
                var should = detType.GetMethod("ShouldReport", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var notFs  = detType.GetMethod("OnNotFullscreen", BindingFlags.Instance | BindingFlags.NonPublic)!;
                bool S(string path, string proc) => (bool)should.Invoke(det, [path, proc])!;
                string game = @"C:\Games\Hades\Hades.exe";
                Check(!S(game, "Hades"), "detect: first fullscreen poll waits");
                Check(S(game, "Hades"), "detect: second consecutive poll reports");
                Check(!S(game, "Hades") && !S(game, "Hades"), "detect: same exe never reported twice per session");
                string g2 = @"C:\Games\Other\Other.exe";
                Check(!S(g2, "Other"), "detect: g2 first poll");
                notFs.Invoke(det, null);
                Check(!S(g2, "Other"), "detect: a non-fullscreen poll in between resets the count");
                Check(!S(@"C:\Users\x\Discord.exe", "Discord") && !S(@"C:\Users\x\Discord.exe", "Discord"), "detect: Discord ignored");
                Check(!S(@"C:\W\SnippingTool.exe", "SnippingTool") && !S(@"C:\W\SnippingTool.exe", "SnippingTool"), "detect: SnippingTool ignored");
                Check(!S(@"C:\P\chrome.exe", "chrome") && !S(@"C:\P\chrome.exe", "chrome"), "detect: browser ignored");

                // ViewModel side, on a separate VM pair (keeps the screenshot data)
                var savedSettings = new List<AppSettings>();
                var svc = DispatchProxy.Create<ISettingsService, NullProxy>();
                var sv3 = new SettingsViewModel(Null<IAutoStartService>(), loc, svc, Null<IUpdateService>(), Null<IThemeService>(), Null<ILogTailReader>());
                var detFake = Null<IGameDetectionService>();
                var vm3 = new MainViewModel(Null<ITimerResolutionService>(), Null<IStandbyPurgeService>(), Null<IMemoryMonitorService>(),
                                            new RecordingSettings(savedSettings), loc, detFake, sv3);
                var auto = typeof(MainViewModel).GetMethod("AutoAddDetectedGame", BindingFlags.Instance | BindingFlags.NonPublic)!;
                string realExe = @"C:\Windows\System32\notepad.exe";   // must exist: AddGameFromPath checks File.Exists
                auto.Invoke(vm3, [realExe]);
                Check(vm3.Games.Count == 1 && vm3.Games[0].AutoAdded && vm3.Games[0].DisplayName == "notepad", "vm: detected exe added with AutoAdded=true");
                Check(savedSettings.LastOrDefault()?.Games.Any(g => g.AutoAdded && g.ExecutablePath == realExe) == true, "vm: auto-add persisted (AutoAdded kept in the saved snapshot)");
                auto.Invoke(vm3, [realExe]);
                Check(vm3.Games.Count == 1, "vm: re-detection does not duplicate");

                vm3.SelectedGame = vm3.Games[0];
                vm3.RemoveGameCommand.Execute(null);
                Check(vm3.Games.Count == 0 && savedSettings.Last().IgnoredGamePaths.Contains(realExe), "vm: removing an auto-added game dismisses it (persisted)");
                auto.Invoke(vm3, [realExe]);
                Check(vm3.Games.Count == 0, "vm: dismissed exe is not auto-added again");

                vm3.AddGameFromPath(realExe);
                Check(vm3.Games.Count == 1 && !vm3.Games[0].AutoAdded && !savedSettings.Last().IgnoredGamePaths.Contains(realExe),
                      "vm: manual add works and clears the dismissal");
                vm3.SelectedGame = vm3.Games[0];
                vm3.RemoveGameCommand.Execute(null);
                Check(!savedSettings.Last().IgnoredGamePaths.Contains(realExe), "vm: removing a user-added game does not dismiss it");
            }

            // ── Timer start-up + lock ──
            {
                Log("== timer start-up + lock");
                (MainViewModel vm, FakeTimer timer, List<AppSettings> saved) Make(AppSettings s)
                {
                    var saved = new List<AppSettings>();
                    var store = new FixedSettings(s, saved);
                    var sv = new SettingsViewModel(Null<IAutoStartService>(), loc, store, Null<IUpdateService>(), Null<IThemeService>(), Null<ILogTailReader>());
                    var timer = new FakeTimer();
                    var m = new MainViewModel(timer, Null<IStandbyPurgeService>(), Null<IMemoryMonitorService>(), store, loc, Null<IGameDetectionService>(), sv);
                    return (m, timer, saved);
                }
                string ready = loc.GetString("Str_Status_Ready");
                string activePrefix = loc.GetString("Str_Status_TimerActive").Split('{')[0];

                // Old behaviour restored the last session's state: left ON once -> ON every launch.
                var (a, ta, _) = Make(new AppSettings { TimerResolutionActive = true, TimerLocked = false, FirstRunCompleted = true });
                a.InitializeAsync().GetAwaiter().GetResult();
                Check(!a.TimerActive && ta.Activations == 0 && a.StatusMessage == ready,
                      $"unlocked start: timer stays off even if last session left it on (active={a.TimerActive}, activations={ta.Activations}, status=\"{a.StatusMessage}\")");

                var (b, tb, savedB) = Make(new AppSettings { TimerLocked = true, FirstRunCompleted = true });
                b.InitializeAsync().GetAwaiter().GetResult();
                Check(b.TimerActive && tb.Activations == 1 && b.StatusMessage.StartsWith(activePrefix),
                      $"locked start: timer on, status shows the timer, not Ready (\"{b.StatusMessage}\")");

                // While locked, the TIMER button still turns it off for this session; the lock stays.
                b.ToggleTimerResolutionCommand.Execute(null);
                Check(!b.TimerActive && (b.TimerLock != TimerLockMode.Unlocked) && tb.Deactivations == 1 && savedB.Last().TimerLocked,
                      "locked: TIMER button turns the timer off, lock stays on (persisted)");

                // Unlock while running: keeps running, next start is off.
                b.ToggleTimerResolutionCommand.Execute(null);   // on again
                b.ToggleTimerLockCommand.Execute(null);   // -> IN GAME
                b.ToggleTimerLockCommand.Execute(null);   // -> UNLOCKED
                Check(b.TimerActive && !(b.TimerLock != TimerLockMode.Unlocked) && !savedB.Last().TimerLocked && b.StatusMessage == loc.GetString("Str_Status_TimerLockedOff"),
                      "unlock while running: timer keeps running, lock off persisted");

                // Lock while off: switches the timer on now.
                var (c, tc, savedC) = Make(new AppSettings { FirstRunCompleted = true });
                c.InitializeAsync().GetAwaiter().GetResult();
                c.ToggleTimerLockCommand.Execute(null);
                Check((c.TimerLock != TimerLockMode.Unlocked) && c.TimerActive && tc.Activations == 1 && savedC.Last().TimerLocked && c.StatusMessage == loc.GetString("Str_Status_TimerLockedOn"),
                      "lock while off: timer turns on now, lock persisted");

                // Import must not mark the timer active without activating it.
                var (d, td, _) = Make(new AppSettings { FirstRunCompleted = true });
                d.InitializeAsync().GetAwaiter().GetResult();
                typeof(SettingsViewModel).GetMethod("ApplyImportedSettings", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(d.Settings, [new AppSettings { TimerResolutionActive = true, TimerLocked = true }]);
                Check(!d.TimerActive && td.Activations == 0 && d.TimerLock == TimerLockMode.Locked,
                      "import: TimerLocked applied, timer not shown active without activation");
            }

            // Restore defaults for the screenshots below (fields: no persist).
            SetField(settingsVm, "_purgeHotkeyText", "Ctrl+Alt+P");
            SetField(settingsVm, "_hotkeyError", string.Empty);
        }

        foreach (var (theme, themeEnum) in new[] { ("Dark", Theme.Dark), ("Black", Theme.Black), ("Light", Theme.Light), ("White", Theme.White) })
        foreach (var (lang, langEnum) in new[] { ("en-US", Language.English), ("tr-TR", Language.Turkish) })
        {
            if (!Wanted(theme)) continue;
            string tag = $"{theme}-{lang}";
            Log($"== {tag}");
            vm.SelectedGame = theme is "Dark" or "White" ? vm.Games[1] : null;   // both strip states
            md[1] = new ResourceDictionary { Source = Pack($"Views/Styles/Palette.{theme}.xaml") };
            md[2] = new ResourceDictionary { Source = Pack($"Views/Strings/Strings.{lang}.xaml") };
            loc.SetLanguage(langEnum);
            vm.GetType().GetMethod("RelabelPurgeHistory", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(vm, null);   // rows + dates in this language
            // FakeLoc raises no LanguageChanged: relabel the Maintenance rows the way the event would.
            typeof(MaintenanceViewModel).GetMethod("Relabel", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(maintenance, null);
            SetField(settingsVm, "_selectedTheme", themeEnum);
            SetField(settingsVm, "_selectedLanguage", langEnum);
            // Idle-off picker: Custom (minutes box shown) in two themes, Off in the others.
            SetField(settingsVm, "_selectedIdleOffOption", theme is "Black" or "Light" ? SettingsViewModel.IdleOffCustom : 0);
            SetField(settingsVm, "_timerIdleOffMinutes", 25);
            SetField(settingsVm, "_isOpen", false);
            SetField(vm, "_statusMessage", loc.GetString("Str_Status_Ready"));
            SetField(vm, "_refreshRateText", "144 Hz");   // the timer card's refresh rate (no display service here)
            // Two themes show the timer off: Windows' own 15.62 ms is the widest value next to the refresh rate.
            // Not Dark / Light: the README screenshots come from those and show the timer on.
            SetField(vm, "_timerActive", theme is not ("Black" or "White"));
            SetField(vm, "_actualTimerMs", theme is "Black" or "White" ? 15.625 : 0.5);
            SetField(vm, "_timerLock", theme is "Light" or "Black" ? TimerLockMode.InGame : TimerLockMode.Unlocked);   // show two lock states
            SetField(vm, "_autoPurgeUsePercent", theme is "Black" or "Light");
            vm.GetType().GetMethod("OnPropertyChanged", BindingFlags.Instance | BindingFlags.NonPublic, [typeof(string)])!
                .Invoke(vm, [nameof(MainViewModel.AutoPurgeUsePercent)]);
            vm.GetType().GetMethod("OnPropertyChanged", BindingFlags.Instance | BindingFlags.NonPublic, [typeof(string)])!
                .Invoke(vm, [nameof(MainViewModel.StandbyThresholdInput)]);
            vm.GetType().GetMethod("OnPropertyChanged", BindingFlags.Instance | BindingFlags.NonPublic, [typeof(string)])!
                .Invoke(vm, [nameof(MainViewModel.FreeThresholdInput)]);
            vm.GetType().GetMethod("OnPropertyChanged", BindingFlags.Instance | BindingFlags.NonPublic, [typeof(string)])!
                .Invoke(vm, [nameof(MainViewModel.StandbyLimitLabel)]);
            vm.GetType().GetMethod("OnPropertyChanged", BindingFlags.Instance | BindingFlags.NonPublic, [typeof(string)])!
                .Invoke(vm, [nameof(MainViewModel.FreeLimitLabel)]);

            var w = new MainWindow(vm, size)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -30000, Top = -30000, ShowInTaskbar = false, ShowActivated = false,
            };
            w.Show();
            Pump();
            if (w.ActualWidth != windowSize.Width || w.ActualHeight != windowSize.Height)
            { failures++; Log($"  FAIL [{tag}] the window is {w.ActualWidth}x{w.ActualHeight}, not {windowSize}"); }
            var root = (FrameworkElement)w.Content;
            // The main tabs. Dialogs are built only while open, so at this point
            // the usage guide (AboutOverlay, which has its own TabControl) is not.
            if (Walk(root).OfType<StandbyAndTimer.Views.Overlays.AboutOverlay>().Any()) { failures++; Log($"  FAIL [{tag}] the guide is built while closed"); }
            var tabs = Walk(root).OfType<TabControl>().Single();
            // The guide's tab control, built for as long as the guide is open.
            TabControl GuideTabs() => Walk(Walk(root).OfType<StandbyAndTimer.Views.Overlays.AboutOverlay>().Single()).OfType<TabControl>().Single();

            // --focus: which element of a dialog draws WPF's focus rectangle (the thin
            // grey frame around a scroll area) once the keyboard has put focus on it?
            // Focus visuals are forced on (the mouse alone does not show them).
            if (args.Contains("--focus") && tag == "Dark-en-US")
            {
                typeof(KeyboardNavigation).GetProperty("AlwaysShowFocusVisual",
                    BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?.SetValue(null, true);
                w.Left = 40; w.Top = 40; w.Topmost = true; w.Activate(); Pump();

                int FocusFrames(string where, Action open, Action close, Func<DependencyObject?> overlay)
                {
                    open(); Pump();
                    int bad = 0, tried = 0;
                    if (overlay() is { } host)
                        foreach (var el in Walk(host).OfType<FrameworkElement>().Where(e => e.Focusable && e.IsVisible && e.IsEnabled).ToList())
                        {
                            tried++;
                            el.Focus(); Pump();
                            if (AdornerLayer.GetAdornerLayer(el)?.GetAdorners(el) is { Length: > 0 })
                            {
                                bad++;
                                Log($"  FAIL [{where}] focus frame on {el.GetType().Name} {Describe(el)}");
                            }
                        }
                    else { bad++; Log($"  FAIL [{where}] dialog not found"); }
                    Log($"  {(bad == 0 ? "OK  " : "    ")} [{where}] focusable elements tried: {tried}");

                    // A scroll area's clip edge, anti-aliased, can leave a light 1 px line just
                    // outside its left and bottom edges on the real screen (the software render
                    // does not show it). Compare the ring right outside with the one beside it.
                    if (overlay() is { } scrollHost)
                    {
                        var frame = new DispatcherFrame();
                        var wait = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
                        wait.Tick += (_, _) => { wait.Stop(); frame.Continue = false; };
                        wait.Start(); Dispatcher.PushFrame(frame);
                        var origin = root.PointToScreen(new Point(0, 0));
                        int sw = (int)root.ActualWidth, sh = (int)root.ActualHeight;
                        using var shot = new System.Drawing.Bitmap(sw, sh);
                        using (var gg = System.Drawing.Graphics.FromImage(shot))
                            gg.CopyFromScreen((int)origin.X, (int)origin.Y, 0, 0, new System.Drawing.Size(sw, sh));
                        foreach (var sv in Walk(scrollHost).OfType<ScrollViewer>().Where(v => v.IsVisible && v.ActualHeight > 40 && v.ActualWidth > 100))
                        {
                            var o = sv.TranslatePoint(new Point(0, 0), root);
                            int x0 = (int)o.X, y0 = (int)o.Y, x1 = x0 + (int)sv.ActualWidth, y1 = y0 + (int)sv.ActualHeight;
                            if (x0 < 3 || y1 + 3 >= sh) continue;
                            int hitsL = 0, totL = 0, hitsB = 0, totB = 0;
                            for (int y = y0 + 8; y < y1 - 2; y++) { totL++; if (shot.GetPixel(x0 - 1, y).R - shot.GetPixel(x0 - 3, y).R > 10) hitsL++; }
                            for (int x = x0 + 2; x < Math.Min(x1 - 20, sw - 1); x++) { totB++; if (shot.GetPixel(x, y1).R - shot.GetPixel(x, y1 + 2).R > 10) hitsB++; }
                            bool line = hitsL > totL / 2 || hitsB > totB / 2;
                            if (line) { bad++; Log($"  FAIL [{where}] light line outside a scroll area at ({x0},{y0}) {sv.ActualWidth:0}x{sv.ActualHeight:0}: left {hitsL}/{totL}, bottom {hitsB}/{totB}"); }
                        }
                    }
                    close(); Pump();
                    return bad;
                }

                failures += FocusFrames("about general", () => { vm.IsAboutVisible = true; Pump(); GuideTabs().SelectedIndex = 0; }, () => vm.IsAboutVisible = false,
                    () => Walk(root).OfType<StandbyAndTimer.Views.Overlays.AboutOverlay>().Single());
                failures += FocusFrames("about maintenance", () => { vm.IsAboutVisible = true; Pump(); GuideTabs().SelectedIndex = 1; }, () => vm.IsAboutVisible = false,
                    () => Walk(root).OfType<StandbyAndTimer.Views.Overlays.AboutOverlay>().Single());
                failures += FocusFrames("purge history", () => vm.IsPurgeHistoryVisible = true, () => vm.IsPurgeHistoryVisible = false,
                    () => Walk(root).OfType<StandbyAndTimer.Views.Overlays.PurgeHistoryOverlay>().Single());
                failures += FocusFrames("cleanup history", () => { vm.SelectedTab = MainViewModel.MaintenanceTab; vm.Maintenance.ShowHistoryCommand.Execute(null); },
                    () => { vm.Maintenance.CloseHistoryCommand.Execute(null); vm.SelectedTab = MainViewModel.StatusTab; },
                    () => Walk(root).OfType<StandbyAndTimer.Views.Overlays.CleanupHistoryOverlay>().FirstOrDefault());
                failures += FocusFrames("system settings", () => systemVm.IsOpen = true, () => systemVm.IsOpen = false,
                    () => Walk(root).OfType<StandbyAndTimer.Views.Overlays.SystemOverlay>().Single());
                failures += FocusFrames("shader caches", () => { vm.SelectedTab = MainViewModel.MaintenanceTab; vm.Maintenance.OpenShadersCommand.Execute(null); },
                    () => { vm.Maintenance.CloseShadersCommand.Execute(null); vm.SelectedTab = MainViewModel.StatusTab; },
                    () => Walk(root).OfType<StandbyAndTimer.Views.Overlays.ShaderCachesOverlay>().FirstOrDefault());
                failures += FocusFrames("auto maintenance", () => { vm.SelectedTab = MainViewModel.MaintenanceTab; vm.Maintenance.OpenAutoCommand.ExecuteAsync(null).GetAwaiter().GetResult(); },
                    () => { vm.Maintenance.CloseAutoCommand.Execute(null); vm.SelectedTab = MainViewModel.StatusTab; },
                    () => Walk(root).OfType<StandbyAndTimer.Views.Overlays.AutoMaintenanceOverlay>().FirstOrDefault());
                failures += FocusFrames("update notes", () =>
                    {
                        vm.Settings.UpdateNotesLines = [new("A note", NoteKind.Bullet)];
                        vm.Settings.IsUpdateNotesVisible = true;
                    }, () => vm.Settings.IsUpdateNotesVisible = false,
                    () => Walk(root).OfType<StandbyAndTimer.Views.Overlays.UpdateNotesOverlay>().FirstOrDefault());
                failures += FocusFrames("game list", () => { }, () => { },
                    () => Walk(root).OfType<StandbyAndTimer.Views.Cards.GameModeCard>().Single());
                failures += FocusFrames("installed games", () => vm.OpenInstalledGamesCommand.ExecuteAsync(null).GetAwaiter().GetResult(),
                    () => vm.CloseInstalledGamesCommand.Execute(null),
                    () => Walk(root).OfType<StandbyAndTimer.Views.Overlays.InstalledGamesOverlay>().FirstOrDefault());

                w.Left = -30000; w.Top = -30000; w.Topmost = false; Pump();
            }

            // A clicked tab strip or guide gets keyboard focus; WPF's default focus
            // rectangle then drew a thin grey frame around the whole content area.
            // Every tab control (main tabs, the guide's tabs) must opt out of it.
            vm.IsAboutVisible = true; Pump();
            foreach (var (tc, which) in new[] { (tabs, "main"), (GuideTabs(), "guide") })
            {
                bool noFrame = tc.FocusVisualStyle is null;
                if (!noFrame) failures++;
                Log($"  {(noFrame ? "OK  " : "FAIL")} [{tag}] tab control draws no focus frame ({which})");
            }
            vm.IsAboutVisible = false; Pump();
            // Closed again, the guide is dropped.
            if (Walk(root).OfType<StandbyAndTimer.Views.Overlays.AboutOverlay>().Any()) { failures++; Log($"  FAIL [{tag}] the guide stays built after closing"); }

            // Real on-screen capture (hardware render path, through DWM): the
            // offscreen RenderTargetBitmap path is software-only and cannot
            // show GPU edge/opacity-layer artifacts.
            // --docs: the same capture in Dark with tidy sample data and an
            // empty game list, written for the README: every page and dialog,
            // plus the status page in Light. English to docs/, Turkish to docs/tr/.
            bool docs = args.Contains("--docs") && tag is "Dark-en-US" or "Light-en-US" or "Dark-tr-TR" or "Light-tr-TR";
            string docsDir = tag.EndsWith("tr-TR") ? Path.Combine("docs", "tr") : "docs";
            if (docs) Directory.CreateDirectory(docsDir);
            if ((args.Contains("--screen") && tag == "Dark-tr-TR") || docs)
            {
                var keepGames = vm.Games.ToList();
                var keepLock = vm.TimerLock;
                if (docs)
                {
                    vm.Games.Clear();
                    SetField(vm, "_timerLock", TimerLockMode.Locked);
                    vm.GetType().GetMethod("OnPropertyChanged", BindingFlags.Instance | BindingFlags.NonPublic, [typeof(string)])!
                        .Invoke(vm, [nameof(MainViewModel.TimerLock)]);
                }
                vm.SelectedGame = vm.Games.FirstOrDefault();
                w.Topmost = true; w.Left = 40; w.Top = 40; w.Activate();

                // Wait with a running dispatcher (DispatcherFrame), so layout,
                // render and DWM composition really happen before capturing.
                void Grab(string path, int waitMs)
                {
                    var frame = new DispatcherFrame();
                    var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(waitMs) };
                    timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
                    timer.Start();
                    Dispatcher.PushFrame(frame);
                    // The window itself (PrintWindow, full content, through DWM), not a copy of the
                    // screen: another window in front (the user's browser) cannot land in the image.
                    double dpi = VisualTreeHelper.GetDpi(root).DpiScaleX;
                    int cw = (int)Math.Round(root.ActualWidth * dpi), ch = (int)Math.Round(root.ActualHeight * dpi);
                    using var shot = new System.Drawing.Bitmap(cw, ch, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
                    using (var g = System.Drawing.Graphics.FromImage(shot))
                    {
                        var hdc = g.GetHdc();
                        try { PrintWindow(new System.Windows.Interop.WindowInteropHelper(w).Handle, hdc, 2 /* PW_RENDERFULLCONTENT */); }
                        finally { g.ReleaseHdc(hdc); }
                    }
                    // PrintWindow includes the frame Windows draws in its default dark grey. On
                    // screen the app gives that ring the theme's border colour (DWMWA_BORDER_COLOR,
                    // MainWindow.ApplyBorderColor): paint it so, so the README shows what the app shows.
                    var themeRing = ((SolidColorBrush)Application.Current.Resources["BorderColor"]).Color;
                    var ringColor = System.Drawing.Color.FromArgb(themeRing.R, themeRing.G, themeRing.B);
                    for (int t = 0; t < Math.Max(1, (int)Math.Round(dpi)); t++)
                    {
                        for (int x = 0; x < cw; x++) { shot.SetPixel(x, t, ringColor); shot.SetPixel(x, ch - 1 - t, ringColor); }
                        for (int y = 0; y < ch; y++) { shot.SetPixel(t, y, ringColor); shot.SetPixel(cw - 1 - t, y, ringColor); }
                    }
                    // Outer window uses 16 DIP rounded corners; cut the PNG corners to match.
                    using var rounded = RoundWindowCorners(shot, 16 * dpi);
                    rounded.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                    bool cornersClear = rounded.GetPixel(0, 0).A == 0 && rounded.GetPixel(cw - 1, 0).A == 0
                                     && rounded.GetPixel(0, ch - 1).A == 0 && rounded.GetPixel(cw - 1, ch - 1).A == 0
                                     && rounded.GetPixel(cw / 2, ch / 2).A == 255 && rounded.GetPixel(cw / 2, 0).A == 255 && rounded.GetPixel(0, ch / 2).A == 255;
                    if (!cornersClear) failures++;
                    // The outermost ring is the app's own 1 px border, in the theme's border colour.
                    var wantBorder = ((SolidColorBrush)Application.Current.Resources["BorderColor"]).Color;
                    var gotBorder = rounded.GetPixel(cw / 2, 0);
                    bool borderOk = Math.Abs(gotBorder.R - wantBorder.R) < 14 && Math.Abs(gotBorder.G - wantBorder.G) < 14 && Math.Abs(gotBorder.B - wantBorder.B) < 14;
                    if (!borderOk) failures++;
                    Log($"  {(borderOk ? "OK  " : "FAIL")} [{tag}] outer ring has the theme colour (#{gotBorder.R:X2}{gotBorder.G:X2}{gotBorder.B:X2}, theme #{wantBorder.R:X2}{wantBorder.G:X2}{wantBorder.B:X2}) ({Path.GetFileName(path)})");
                    Log($"  {(cornersClear ? "OK  " : "FAIL")} [{tag}] window image: rounded corners transparent, middle opaque ({Path.GetFileName(path)})");
                }
                string Shot(string page) => docs
                    ? Path.Combine(docsDir, page == "window" ? (tag.StartsWith("Light-") ? "screenshot-light.png" : "screenshot.png") : $"screenshot-{page}.png")
                    : Path.Combine(outDir, $"screen-{tag}-{page}.png");

                Grab(Shot("window"), 1500);
                if (!docs || tag.StartsWith("Dark-"))
                {
                    // Settings tab (log viewer, combos), then each dialog.
                    foreach (var (page, show) in new (string, Action<bool>)[] {
                        ("maintenance", v => { vm.SelectedTab = v ? MainViewModel.MaintenanceTab : MainViewModel.StatusTab; if (v) RefreshMaintenance(); }),
                        ("settings", v => settingsVm.IsOpen = v),
                        ("history",  v => vm.IsPurgeHistoryVisible = v),
                        ("system",   v => systemVm.IsOpen = v),
                        ("guide",    v => vm.IsAboutVisible = v) })
                    {
                        if (!docs && page != "settings") continue;
                        show(true);
                        Grab(Shot(page), 1200);
                        show(false); Pump();
                    }
                }
                if (docs)
                {
                    vm.Games.Clear();
                    foreach (var game in keepGames) vm.Games.Add(game);
                    SetField(vm, "_timerLock", keepLock);
                    Log($"  saved the {tag} README screenshots in {docsDir}");
                }

                w.Left = -30000; w.Top = -30000; w.Topmost = false;
                Pump();
            }

            Save(root, Path.Combine(outDir, $"{tag}-1-status.png"));

            // Lime (DarkButtonStyle) buttons must draw their label in
            // AccentOnText, not the app-level AppFg (white on lime in dark).
            void CheckAccentButtons(string where)
            {
                var dark = (Style)Application.Current.Resources["DarkButtonStyle"];
                var want = ((SolidColorBrush)Application.Current.Resources["AccentOnText"]).Color;
                var bad = Walk(root).OfType<Button>().Where(b => b.IsVisible && b.Style == dark)
                    .SelectMany(b => Walk(b).OfType<TextBlock>().Select(t => (b, t)))
                    .Where(x => x.t.Foreground is not SolidColorBrush s || s.Color != want).ToList();
                int n = Walk(root).OfType<Button>().Count(b => b.IsVisible && b.Style == dark);
                if (bad.Count > 0) failures++;
                Log($"  {(bad.Count == 0 ? "OK  " : "FAIL")} [{tag} {where}] {n} lime button(s) use AccentOnText" +
                    (bad.Count == 0 ? "" : ": " + string.Join(", ", bad.Select(x => $"\"{x.t.Text}\"={(x.t.Foreground as SolidColorBrush)?.Color}"))));
            }
            CheckAccentButtons("status");
            failures += CheckToolTips(root, tag + " status");

            // Close confirmation ("Run in background") over the status page.
            {
                var close = Walk(root).OfType<StandbyAndTimer.Views.Overlays.CloseConfirmationOverlay>().Single();
                close.GetType().GetMethod("Show")!.Invoke(close, null);
                close.BeginAnimation(UIElement.OpacityProperty, null); close.Opacity = 1;   // skip the 160 ms fade-in
                Pump();
                Save(root, Path.Combine(outDir, $"{tag}-5-close.png"));
                CheckAccentButtons("close dialog");
                close.Visibility = Visibility.Collapsed;
                Pump();
            }

            // About dialog and first-run wizard over the status page.
            foreach (var (flag, prop, name) in new[] { ("_isAboutVisible", "IsAboutVisible", "about"), ("_isWizardVisible", "IsWizardVisible", "wizard") })
            {
                var raise = vm.GetType().GetMethod("OnPropertyChanged", BindingFlags.Instance | BindingFlags.NonPublic, [typeof(string)])!;
                SetField(vm, flag, true);  raise.Invoke(vm, [prop]); Pump();
                Save(root, Path.Combine(outDir, $"{tag}-4-{name}.png"));
                // The guide scrolls: also render its end (thresholds table, last sections).
                if (name == "about")
                {
                    var sv = Walk(Walk(root).OfType<StandbyAndTimer.Views.Overlays.AboutOverlay>().Single()).OfType<ScrollViewer>().Single();
                    bool scrolls = sv.ScrollableHeight > 0;
                    if (!scrolls) { failures++; Log($"  FAIL [{tag}] about: guide does not scroll (ScrollableHeight=0)"); }
                    sv.ScrollToEnd(); Pump();
                    Save(root, Path.Combine(outDir, $"{tag}-4-about-end.png"));
                    sv.ScrollToHome(); Pump();

                    // The guide's Maintenance tab.
                    var guideTabs = Walk(root).OfType<StandbyAndTimer.Views.Overlays.AboutOverlay>().Single();
                    var tc = Walk(guideTabs).OfType<TabControl>().Single();
                    tc.SelectedIndex = 1; Pump();
                    Save(root, Path.Combine(outDir, $"{tag}-4-about-maintenance.png"));
                    failures += CheckLayout(root, $"{tag} about maintenance");
                    tc.SelectedIndex = 0; Pump();
                }
                failures += CheckLayout(root, $"{tag} {name}");
                SetField(vm, flag, false); raise.Invoke(vm, [prop]); Pump();
            }
            // System settings panel (restart pending) and the start-up question.
            foreach (var (show, name) in new (Action<bool>, string)[] { (v => systemVm.IsOpen = v, "system"), (v => systemVm.IsPromptVisible = v, "prompt"), (v => vm.IsPurgeHistoryVisible = v, "history") })
            {
                show(true); Pump();
                Save(root, Path.Combine(outDir, $"{tag}-4-{name}.png"));
                failures += CheckLayout(root, $"{tag} {name}");
                failures += CheckToolTips(root, $"{tag} {name}");
                show(false); Pump();
            }
            // Installed games scanner overlay over the status page.
            {
                vm.OpenInstalledGamesCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                vm.InstalledGamesDialog!.Items[1].IsChecked = true;
                Pump();
                Save(root, Path.Combine(outDir, $"{tag}-4-installed-games.png"));
                failures += CheckLayout(root, $"{tag} installed games");
                failures += CheckToolTips(root, $"{tag} installed games");
                vm.CloseInstalledGamesCommand.Execute(null);
                Pump();
            }
            // ADD: the same dialog with the open programs, filled and empty.
            {
                vm.OpenAddGameCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                vm.InstalledGamesDialog!.Items[0].IsChecked = true;
                Pump();
                Save(root, Path.Combine(outDir, $"{tag}-4-open-programs.png"));
                failures += CheckLayout(root, $"{tag} open programs");
                failures += CheckToolTips(root, $"{tag} open programs");
                vm.InstalledGamesDialog.Items.Clear();
                vm.InstalledGamesDialog.Message = loc.GetString("Str_Open_Empty");
                Pump();
                failures += CheckLayout(root, $"{tag} open programs, none");
                vm.CloseInstalledGamesCommand.Execute(null);
                Pump();
            }
            // Undo of a removed game, next to the update badge.
            {
                bool update = vm.Settings.UpdateAvailable;
                var selected = vm.SelectedGame;
                string status = vm.StatusMessage;
                vm.Settings.UpdateAvailable = true;
                vm.SelectedGame = vm.Games[0];
                vm.RemoveGameCommand.Execute(null);
                Pump();
                Save(root, Path.Combine(outDir, $"{tag}-1-undo.png"));
                failures += CheckLayout(root, $"{tag} undo");
                failures += CheckToolTips(root, $"{tag} undo");
                vm.UndoRemoveGameCommand.Execute(null);
                vm.Settings.UpdateAvailable = update;
                vm.SelectedGame = selected;
                vm.StatusMessage = status;
                Pump();
            }
            // Rename game, Ignored games, and Timer verify overlays.
            {
                vm.OpenRenameGameCommand.Execute(vm.Games[0]);
                Pump();
                Save(root, Path.Combine(outDir, $"{tag}-4-rename-game.png"));
                failures += CheckLayout(root, $"{tag} rename game");
                failures += CheckToolTips(root, $"{tag} rename game");
                vm.CloseRenameGameCommand.Execute(null);
                Pump();

                var ignoredSet = (HashSet<string>)typeof(MainViewModel).GetField("_ignoredGamePaths", Any)!.GetValue(vm)!;
                ignoredSet.Add(@"C:\Program Files\SomeOverlayApp\SomeOverlayApp.exe");
                vm.OpenIgnoredGamesCommand.Execute(null);
                Pump();
                Save(root, Path.Combine(outDir, $"{tag}-4-ignored-games.png"));
                failures += CheckLayout(root, $"{tag} ignored games");
                failures += CheckToolTips(root, $"{tag} ignored games");
                vm.CloseIgnoredGamesCommand.Execute(null);
                ignoredSet.Clear();
                typeof(MainViewModel).GetMethod("SyncIgnoredGamesView", Any)!.Invoke(vm, null);
                Pump();

                typeof(MainViewModel).GetProperty("MeasureTimerJitter", Any)!.SetValue(vm,
                    (Func<CancellationToken, Task<TimerJitterResult>>)(_ => Task.FromResult(
                        new TimerJitterResult(0.5, 1.08, 0.99, 1.42, 0.08, 0.42, 40))));
                vm.OpenTimerVerifyCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                Pump();
                Save(root, Path.Combine(outDir, $"{tag}-4-timer-verify.png"));
                failures += CheckLayout(root, $"{tag} timer verify");
                failures += CheckToolTips(root, $"{tag} timer verify");
                vm.CloseTimerVerifyCommand.Execute(null);
                Pump();
            }
            // "What's new" of a newer release: a long list, so the notes scroll and wrap.
            {
                var s = vm.Settings;
                s.UpdateNotesTitle = string.Format(loc.GetString("Str_UpdateNotes_Title"), "v3.0.6");
                s.UpdateNotesLines =
                [
                    new("Pildeyken timer'ı kapat: fişi çekince timer kapanır, takınca tekrar açılır; listedeki bir oyun çalışırken kapanmaz.", NoteKind.Bullet),
                    new("Neler yeni notları: yeni bir sürüm bulunca notlar uygulamada gösterilir.", NoteKind.Bullet),
                    new("Otomatik bakım: Bakım sekmesinde güvenli temizlikler tek tıkla, istenirse haftada bir.", NoteKind.Bullet),
                    new("Düzeltmeler", NoteKind.Heading),
                    new("Sekme kontrolünün etrafındaki ince çerçeve kaldırıldı.", NoteKind.Bullet),
                    new("Bozuk bir Steam dosyası artık tüm oyun taramasını boşaltmıyor.", NoteKind.Bullet),
                    new("Kendi eklediğin oyunlar açılışta listeden düşmüyor.", NoteKind.Bullet),
                    new("Eski NVIDIA sürücülerinin shader önbelleği de temizleniyor.", NoteKind.Bullet),
                    new("Bir junction olan temizlik klasörü artık izlenmiyor.", NoteKind.Bullet),
                    new("Tüm ayarların yeni sürümde aynen korunur.", NoteKind.Text),
                ];
                s.IsUpdateNotesVisible = true; Pump();
                Save(root, Path.Combine(outDir, $"{tag}-4-update-notes.png"));
                failures += CheckLayout(root, $"{tag} update notes");
                failures += CheckToolTips(root, $"{tag} update notes");
                s.IsUpdateNotesVisible = false; Pump();

                s.IsCustomThemeVisible = true; Pump();
                Save(root, Path.Combine(outDir, $"{tag}-4-custom-theme.png"));
                failures += CheckLayout(root, $"{tag} custom theme");
                failures += CheckToolTips(root, $"{tag} custom theme");
                s.IsCustomThemeVisible = false; Pump();
            }
            // Auto maintenance dialog over the Maintenance tab: safe and review sections,
            // switched on with the interval menu and its "next" line.
            {
                vm.SelectedTab = MainViewModel.MaintenanceTab; Pump();
                RefreshMaintenance();
                var m = vm.Maintenance;
                m.InitializeAuto(true, 14, DateTime.Now.AddDays(-3).ToUniversalTime());
                m.OpenAutoCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                m.AutoReviewItems[0].IsChecked = true;
                Pump();
                Save(root, Path.Combine(outDir, $"{tag}-4-auto-maintenance.png"));
                failures += CheckLayout(root, $"{tag} auto maintenance");
                failures += CheckToolTips(root, $"{tag} auto maintenance");
                m.CloseAutoCommand.Execute(null);
                m.InitializeAuto(false, 7, null);
                vm.SelectedTab = MainViewModel.StatusTab; Pump();
            }
            {
                var purge = Walk(root).OfType<StandbyAndTimer.Views.Cards.StandbyPurgeCard>().Single();
                var cb = Walk(purge).OfType<CheckBox>().First(c => c.Style == (Style)Application.Current.Resources["DarkCheckBoxStyle"]);
                var texts = Walk(cb).OfType<TextBlock>().ToList();
                string Hex(Brush b) => b is SolidColorBrush s ? $"#{s.Color.R:X2}{s.Color.G:X2}{s.Color.B:X2}" : b?.ToString() ?? "null";
                var muted = (SolidColorBrush)Application.Current.Resources["AppFgMuted"];
                Log($"  idle checkbox: IsEnabled={cb.IsEnabled} Foreground={Hex(cb.Foreground)} Opacity={cb.Opacity} textBlocks={texts.Count}");
                foreach (var tbk in texts)
                {
                    var src = DependencyPropertyHelper.GetValueSource(tbk, TextBlock.ForegroundProperty);
                    Log($"    TextBlock \"{tbk.Text}\" Foreground={Hex(tbk.Foreground)} source={src.BaseValueSource} parent={VisualTreeHelper.GetParent(tbk)?.GetType().Name}");
                }
                bool dimmed = !cb.IsEnabled && texts.All(x => x.Foreground is SolidColorBrush s && s.Color == muted.Color);
                if (!cb.IsEnabled && !dimmed) { failures++; Log("  FAIL disabled idle checkbox label is not AppFgMuted"); }
            }
            SaveZoomed(Walk(root).OfType<StandbyAndTimer.Views.Cards.TitleBar>().Single(), Path.Combine(outDir, $"{tag}-titlebar-x4.png"));            SaveZoomed(Walk(root).OfType<StandbyAndTimer.Views.Cards.StandbyPurgeCard>().Single(),
                       Path.Combine(outDir, $"{tag}-purge-x4.png"));
            SaveZoomed(Walk(root).OfType<StandbyAndTimer.Views.Cards.StandbyPurgeCard>().Single(),
                       Path.Combine(outDir, $"{tag}-purge-x1.png"), 1);
            failures += CheckLayout(root, tag + " status");
            {
                // Title bar: the admin badge text and the ?, — and ✕ glyphs
                // must sit on one line, the bar's centre (within 1 px).
                // Measured on the ink: layout centres a glyph's em box, not
                // its visible strokes (they sat ~2 px low next to the badge).
                var bar = Walk(root).OfType<StandbyAndTimer.Views.Cards.TitleBar>().Single();
                var centres = new List<(string what, double y)>();
                var badgeText = Walk(bar).OfType<TextBlock>().Single(t => t.Text == loc.GetString("Str_TitleBar_Admin"));
                centres.Add(("badge", InkCentreY(badgeText, bar) ?? double.NaN));
                foreach (var b in Walk(bar).OfType<Button>().Where(b => b.Width == 36))
                    centres.Add(($"\"{b.Content}\"", InkCentreY(b, bar) ?? double.NaN));
                double barMid = bar.ActualHeight / 2;
                bool ok = centres.Count == 4 && centres.All(c => Math.Abs(c.y - barMid) <= 1.0);
                if (!ok) failures++;
                Log($"  {(ok ? "OK  " : "FAIL")} [{tag}] title bar on one line (bar centre {barMid:F1}): " +
                    string.Join(", ", centres.Select(c => $"{c.what}={c.y:F1}")));

                // The glyph buttons say what they do, in the app's language:
                // as a tooltip and as the name a screen reader speaks.
                string[] names = [loc.GetString("Str_About_Title"), loc.GetString("Str_TitleBar_Minimize"), loc.GetString("Str_TitleBar_Close")];
                var glyphs = Walk(bar).OfType<Button>().Where(b => b.Width == 36).ToList();
                bool named = glyphs.Select(b => b.ToolTip as string).SequenceEqual(names)
                          && glyphs.Select(System.Windows.Automation.AutomationProperties.GetName).SequenceEqual(names);
                if (!named) failures++;
                Log($"  {(named ? "OK  " : "FAIL")} [{tag}] title bar buttons named: " +
                    string.Join(", ", glyphs.Select(b => $"{b.Content}=\"{b.ToolTip}\"/\"{System.Windows.Automation.AutomationProperties.GetName(b)}\"")));

                // The same for the ✕ that clears the game search.
                var clear = Walk(root).OfType<Button>().Single(b => b.Content is "✕" && b.Width == 20);
                string clearName = System.Windows.Automation.AutomationProperties.GetName(clear);
                bool clearNamed = clearName == loc.GetString("Str_Game_SearchClear");
                if (!clearNamed) failures++;
                Log($"  {(clearNamed ? "OK  " : "FAIL")} [{tag}] search clear button named: \"{clearName}\"");

                // The word in the middle of its box (it sat half a pixel low,
                // its letters one row below the ? and the ✕).
                var badgeBox = Walk(bar).OfType<Border>().Single(b => b.Name == "badge");
                double box = InkCentreY(badgeBox, bar) ?? double.NaN, word = centres[0].y;
                bool centred = Math.Abs(word - box) < 0.25;
                if (!centred) failures++;
                Log($"  {(centred ? "OK  " : "FAIL")} [{tag}] admin badge text centred in its box: text={word:F2}, box={box:F2}");
            }
            {
                // Left column: the Timer and Standby memory cards are the same height.
                double th = Walk(root).OfType<StandbyAndTimer.Views.Cards.TimerCard>().Single().ActualHeight;
                double mh = Walk(root).OfType<StandbyAndTimer.Views.Cards.MemoryStatsCard>().Single().ActualHeight;
                bool ok = Math.Abs(th - mh) < 0.5;
                if (!ok) failures++;
                Log($"  {(ok ? "OK  " : "FAIL")} [{tag}] timer / memory cards same height: {th:F0} / {mh:F0}");
            }

            // VM → View: IsOpen=true must select the Settings tab.
            settingsVm.IsOpen = true;
            Pump();
            if (tabs.SelectedIndex != MainViewModel.SettingsTab) { failures++; Log($"  FAIL IsOpen=true → SelectedIndex={tabs.SelectedIndex}, expected {MainViewModel.SettingsTab}"); }
            else Log("  OK   IsOpen=true selects Settings tab");
            Save(root, Path.Combine(outDir, $"{tag}-2-settings.png"));
            failures += CheckLayout(root, tag + " settings");
            {
                // Cards sharing a grid row must share their top and bottom edges.
                var page = Walk(root).OfType<StandbyAndTimer.Views.SettingsPanelView>().Single();
                var grid = (Grid)page.Content;
                var cards = grid.Children.OfType<FrameworkElement>()
                    .Where(e => e is Border || e is StandbyAndTimer.Views.Cards.LogsViewerCard).ToList();
                foreach (var row in cards.GroupBy(Grid.GetRow))
                {
                    var r = row.Select(e => { var o = e.TranslatePoint(new Point(0, 0), page); return (top: o.Y, bottom: o.Y + e.ActualHeight); }).ToList();
                    bool same = r.Count == 2 && Math.Abs(r[0].top - r[1].top) < 0.5 && Math.Abs(r[0].bottom - r[1].bottom) < 0.5;
                    if (!same) failures++;
                    Log($"  {(same ? "OK  " : "FAIL")} settings row {row.Key}: " + string.Join(" | ", r.Select(x => $"{x.top:F0}-{x.bottom:F0}")));
                }
            }

            // Recording state + the longest error message, for layout.
            settingsVm.StartHotkeyRecordingCommand.Execute("purge");
            // Worst case at once: longest hotkey error, a long status line and
            // the Download & Install button visible.
            SetField(settingsVm, "_hotkeyError", loc.GetString("Str_Settings_HotkeyUnsupported"));
            SetField(settingsVm, "_updateStatus", loc.GetString("Str_Settings_AutoStartFailedOn"));
            SetField(settingsVm, "_updateAvailable", true);
            foreach (var prop in new[] { nameof(SettingsViewModel.HotkeyError), nameof(SettingsViewModel.UpdateStatus), nameof(SettingsViewModel.UpdateAvailable) })
                settingsVm.GetType().GetMethod("OnPropertyChanged", BindingFlags.Instance | BindingFlags.NonPublic, [typeof(string)])!.Invoke(settingsVm, [prop]);
            Pump();
            {
                var pills = Walk(root).OfType<Button>().Where(b => b.Style == (Style)Walk(root).OfType<StandbyAndTimer.Views.SettingsPanelView>().Single().Resources["HotkeyButtonStyle"]).ToList();
                bool PromptShown(Button b) => b.Template.FindName("prompt", b) is TextBlock p && p.Visibility == Visibility.Visible;
                bool ok = pills.Count == 3 && PromptShown(pills[0]) && !PromptShown(pills[1]) && !PromptShown(pills[2]);
                if (!ok) failures++;
                Log($"  {(ok ? "OK  " : "FAIL")} recording pill shows prompt (purge={(pills.Count > 0 && PromptShown(pills[0]))}, timer={(pills.Count > 1 && PromptShown(pills[1]))}, pills={pills.Count})");
                if (!ok)
                    Log($"       vm.RecordingHotkeyId={settingsVm.RecordingHotkeyId ?? "null"} IsRecordingPurge={settingsVm.IsRecordingPurge} " +
                        $"tags=[{string.Join(", ", pills.Select(b => $"{b.Tag?.GetType().Name}:{b.Tag}"))}]");
            }
            Save(root, Path.Combine(outDir, $"{tag}-3-hotkey-recording.png"));
            failures += CheckLayout(root, tag + " hotkey-recording");

            // Code-behind wiring: synthetic key events into the Settings page.
            if (tag == "Dark-en-US" && Keyboard.Modifiers != ModifierKeys.None)
                Log($"  SKIP view key checks: a physical modifier is held ({Keyboard.Modifiers}); Keyboard.Modifiers reads the real keyboard");
            else if (tag == "Dark-en-US")
            {
                var page = Walk(root).OfType<StandbyAndTimer.Views.SettingsPanelView>().Single();
                var src = PresentationSource.FromVisual(page)!;
                void Press(Key k) => page.RaiseEvent(new System.Windows.Input.KeyEventArgs(Keyboard.PrimaryDevice, src, 0, k) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                SetField(settingsVm, "_hotkeyError", string.Empty);
                Log($"  debug: recording={settingsVm.RecordingHotkeyId ?? "null"} focusWithin={page.IsKeyboardFocusWithin} focused={Keyboard.FocusedElement?.GetType().Name ?? "null"} modifiers={Keyboard.Modifiers}");
                Press(Key.F5);   // no physical modifier held → rejected, still recording
                Check(settingsVm.IsRecordingPurge && settingsVm.HotkeyError == loc.GetString("Str_Settings_HotkeyNeedsModifier"), "view: F5 without modifier -> NeedsModifier");
                Press(Key.LeftCtrl); // bare modifier → ignored
                Check(settingsVm.IsRecordingPurge, "view: bare Ctrl keeps recording");
                Press(Key.Escape);
                Check(settingsVm.RecordingHotkeyId is null, "view: Esc cancels recording");
                settingsVm.StartHotkeyRecordingCommand.Execute("purge"); // re-enter for the cleanup below
            }
            settingsVm.CancelHotkeyRecording();

            // Another program holds a saved hotkey: Settings names it.
            taken.Add(settingsVm.AutoPurgeHotkeyText);
            var registerSaved = typeof(SettingsViewModel).GetMethod("RegisterSavedHotkeys", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var savedKeys = new AppSettings { PurgeHotkey = settingsVm.PurgeHotkeyText, TimerHotkey = settingsVm.TimerHotkeyText, AutoPurgeHotkey = settingsVm.AutoPurgeHotkeyText };
            registerSaved.Invoke(settingsVm, [savedKeys]);
            Pump();
            {
                string want = string.Format(loc.GetString("Str_Settings_HotkeysTaken"), settingsVm.AutoPurgeHotkeyText);
                var warning = Walk(root).OfType<TextBlock>().Single(t => t.Text == want);
                var full = new TextBlock { Text = want, FontSize = warning.FontSize, FontFamily = warning.FontFamily, FontWeight = warning.FontWeight };
                full.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                bool ok = warning.ActualWidth >= full.DesiredSize.Width - 0.5;
                if (!ok) failures++;
                Log($"  {(ok ? "OK  " : "FAIL")} taken hotkey named in full (\"{want}\", {warning.ActualWidth:F0} of {full.DesiredSize.Width:F0} px)");
            }
            Save(root, Path.Combine(outDir, $"{tag}-3-hotkey-taken.png"));
            failures += CheckLayout(root, tag + " hotkey-taken");
            taken.Remove(settingsVm.AutoPurgeHotkeyText);
            registerSaved.Invoke(settingsVm, [savedKeys]);
            SetField(settingsVm, "_updateStatus", string.Empty);
            SetField(settingsVm, "_updateAvailable", false);
            foreach (var prop in new[] { nameof(SettingsViewModel.UpdateStatus), nameof(SettingsViewModel.UpdateAvailable) })
                settingsVm.GetType().GetMethod("OnPropertyChanged", BindingFlags.Instance | BindingFlags.NonPublic, [typeof(string)])!.Invoke(settingsVm, [prop]);
            SetField(settingsVm, "_hotkeyError", string.Empty);
            settingsVm.GetType().GetMethod("OnPropertyChanged", BindingFlags.Instance | BindingFlags.NonPublic, [typeof(string)])!
                      .Invoke(settingsVm, [nameof(SettingsViewModel.HotkeyError)]);
            Pump();

            // View → VM: clicking the Status tab must clear IsOpen.
            tabs.SelectedIndex = 0;
            Pump();
            if (settingsVm.IsOpen) { failures++; Log("  FAIL SelectedIndex=0 left IsOpen=true"); }
            else Log("  OK   selecting Status tab sets IsOpen=false");

            // Maintenance tab: lazily built page, rows from the fake targets.
            vm.SelectedTab = MainViewModel.MaintenanceTab;
            Pump();
            {
                // The sliding highlight ends under the selected tab (200 ms slide).
                for (int i = 0; i < 25; i++) { Pump(); System.Threading.Thread.Sleep(16); }
                var pill = (FrameworkElement)tabs.Template.FindName("pill", tabs);
                var host = (FrameworkElement)tabs.Template.FindName("host", tabs);
                var item = (FrameworkElement)tabs.ItemContainerGenerator.ContainerFromIndex(MainViewModel.MaintenanceTab);
                double pillX = ((System.Windows.Media.TranslateTransform)pill.RenderTransform).X;
                double itemX = item.TranslatePoint(new Point(0, 0), host).X;
                bool ok = Math.Abs(pillX - itemX) < 1 && Math.Abs(pill.ActualWidth - item.ActualWidth) < 1;
                if (!ok) failures++;
                Log($"  {(ok ? "OK  " : "FAIL")} [{tag}] tab highlight under the selected tab (pill {pillX:0.#}/{pill.ActualWidth:0.#}, tab {itemX:0.#}/{item.ActualWidth:0.#})");
            }
            RefreshMaintenance();
            Pump();
            Save(root, Path.Combine(outDir, $"{tag}-6-maintenance.png"));
            failures += CheckLayout(root, tag + " maintenance");
            failures += CheckToolTips(root, tag + " maintenance");
            {
                int rows = Walk(root).OfType<StandbyAndTimer.Views.MaintenancePanelView>().Count();
                bool ok = rows == 1;
                if (!ok) failures++;
                Log($"  {(ok ? "OK  " : "FAIL")} [{tag}] maintenance page built once on selection ({rows})");
            }
            maintenance.OpenDownloadsCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            maintenance.DownloadsDialog!.Items[0].IsChecked = true;
            Pump();
            Save(root, Path.Combine(outDir, $"{tag}-6-downloads.png"));
            failures += CheckLayout(root, tag + " downloads");
            maintenance.CloseDownloadsCommand.Execute(null);
            maintenance.ShowHistoryCommand.Execute(null);
            Pump();
            Save(root, Path.Combine(outDir, $"{tag}-6-mhistory.png"));
            failures += CheckLayout(root, tag + " maintenance history");
            maintenance.CloseHistoryCommand.Execute(null);
            maintenance.OpenShadersCommand.Execute(null);
            Pump();
            Save(root, Path.Combine(outDir, $"{tag}-6-shaders.png"));
            failures += CheckLayout(root, tag + " shader caches");
            maintenance.CloseShadersCommand.Execute(null);
            Pump();
            {
                // The divider above Downloads and the one above Windows' tools line up (spec §10.5).
                var page = Walk(root).OfType<StandbyAndTimer.Views.MaintenancePanelView>().Single();
                double left  = ((FrameworkElement)page.FindName("CleanupDivider")).TranslatePoint(new Point(0, 0), root).Y;
                double right = ((FrameworkElement)page.FindName("ToolsDivider")).TranslatePoint(new Point(0, 0), root).Y;
                bool ok = Math.Abs(left - right) < 0.5;
                if (!ok) failures++;
                Log($"  {(ok ? "OK  " : "FAIL")} [{tag}] maintenance dividers line up ({left:0.#} / {right:0.#})");
            }
            vm.SelectedTab = MainViewModel.StatusTab;
            Pump();

            // Theme/language must not have been written back by any binding.
            if (settingsVm.SelectedTheme != themeEnum || settingsVm.SelectedLanguage != langEnum)
            { failures++; Log("  FAIL a binding wrote back SelectedTheme/SelectedLanguage"); }

            SetField(w, "_forceClose", true);
            w.Close();
        }

        // Curated accent themes: render status page and verify layout, primary button contrast, and tooltips.
        foreach (var (theme, themeEnum) in new[]
        {
            ("Midnight", Theme.Midnight),
            ("Crimson",  Theme.Crimson),
            ("Amethyst", Theme.Amethyst),
            ("Amber",    Theme.Amber),
            ("Nord",     Theme.Nord),
            ("Oled",     Theme.Oled),
            ("OledLime", Theme.OledLime),
            ("OledRed",  Theme.OledRed),
            ("OledBlue",    Theme.OledBlue),
            ("OledScarlet", Theme.OledScarlet),
            ("OledOrange",  Theme.OledOrange),
            ("OledCyan",    Theme.OledCyan),
        })
        {
            if (!Wanted("rest")) continue;
            string tag = $"{theme}-en-US";
            Log($"== {tag}");
            vm.SelectedGame = vm.Games[1];
            md[1] = new ResourceDictionary { Source = Pack($"Views/Styles/Palette.{theme}.xaml") };
            md[2] = new ResourceDictionary { Source = Pack("Views/Strings/Strings.en-US.xaml") };
            loc.SetLanguage(Language.English);
            SetField(settingsVm, "_selectedTheme", themeEnum);
            SetField(settingsVm, "_selectedLanguage", Language.English);
            SetField(settingsVm, "_isOpen", false);
            SetField(vm, "_statusMessage", loc.GetString("Str_Status_Ready"));
            SetField(vm, "_refreshRateText", "144 Hz");
            SetField(vm, "_timerActive", true);
            SetField(vm, "_actualTimerMs", 0.5);
            SetField(vm, "_timerLock", TimerLockMode.InGame);
            SetField(vm, "_autoPurgeEnabled", true);

            var w = new MainWindow(vm, size)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -30000, Top = -30000, ShowInTaskbar = false, ShowActivated = false,
            };
            w.Show();
            Pump();
            var root = (FrameworkElement)w.Content;
            Save(root, Path.Combine(outDir, $"{tag}-1-status.png"));
            failures += CheckLayout(root, tag + " status");
            failures += CheckToolTips(root, tag + " status");
            {
                var dark = (Style)Application.Current.Resources["DarkButtonStyle"];
                var want = ((SolidColorBrush)Application.Current.Resources["AccentOnText"]).Color;
                var bad = Walk(root).OfType<Button>().Where(b => b.IsVisible && b.Style == dark)
                    .SelectMany(b => Walk(b).OfType<TextBlock>().Select(t => (b, t)))
                    .Where(x => x.t.Foreground is not SolidColorBrush s || s.Color != want).ToList();
                int n = Walk(root).OfType<Button>().Count(b => b.IsVisible && b.Style == dark);
                if (bad.Count > 0) failures++;
                Log($"  {(bad.Count == 0 ? "OK  " : "FAIL")} [{tag} status] {n} accent button(s) use AccentOnText");
            }
            SetField(w, "_forceClose", true);
            w.Close();
            SetField(vm, "_autoPurgeEnabled", false);
        }

        // A hidden start prepares the window in the tray (MainWindow.WarmUp): it must stay
        // hidden, take no focus and keep no cloak, and the first open must then show it.
        {
            var w = new MainWindow(vm, size);
            object? Call(string name) => typeof(MainWindow).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(w, null);
            bool activated = false, shown = false;
            w.Activated += (_, _) => activated = true;
            w.IsVisibleChanged += (_, _) => shown |= w.IsVisible;
            Call("HideOffscreen");
            Call("WarmUp");
            Pump();
            IntPtr hwnd = new System.Windows.Interop.WindowInteropHelper(w).Handle;
            _ = DwmGetWindowAttribute(hwnd, 14 /* DWMWA_CLOAKED */, out int cloaked, sizeof(int));
            bool ready = shown && !w.IsVisible && !activated && cloaked == 0 && w.ShowActivated && !w.ShowInTaskbar
                      && ((FrameworkElement)w.Content).ActualWidth > 700;
            if (!ready) failures++;
            Log($"== window prepared in the tray: {(ready ? "OK" : $"FAIL laid out={shown} visible={w.IsVisible} activated={activated} cloaked={cloaked} taskbar={w.ShowInTaskbar}")}");

            // The other window size, chosen while the app runs: around the same middle, and back.
            var before = new Rect(w.Left, w.Top, w.Width, w.Height);
            var otherSize = size == WindowSize.Large ? WindowSize.Compact : WindowSize.Large;
            settingsVm.SelectedWindowSize = otherSize;
            Pump();
            var other = new Rect(w.Left, w.Top, w.Width, w.Height);
            settingsVm.SelectedWindowSize = size;
            Pump();
            var after = new Rect(w.Left, w.Top, w.Width, w.Height);
            var area = SystemParameters.WorkArea;
            bool resized = other.Size == SizeOf(otherSize) && area.Contains(other)
                        && after.Size == before.Size && area.Contains(after);
            if (!resized) failures++;
            Log($"== window size changed and back: {(resized ? "OK" : "FAIL")} {before} -> {other} -> {after}");
            SetField(w, "_forceClose", true);
            w.Close();
        }

        // Where the window comes back. Off screen and without focus; PlaceFromTray is
        // what ShowFromOffscreen (tray Show / Settings, a second launch, a balloon) calls.
        {
            var w = new MainWindow(vm, size)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -30000, Top = -30000, ShowInTaskbar = false, ShowActivated = false,
            };
            void Place() => typeof(MainWindow).GetMethod("PlaceFromTray", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(w, null);
            bool At(double left, double top) => Math.Abs(w.Left - left) < 2 && Math.Abs(w.Top - top) < 2;
            w.Show();
            Cloak(new System.Windows.Interop.WindowInteropHelper(w).Handle);   // minimised, Windows puts it on the screen
            Pump();
            (w.Left, w.Top) = (-29000, -28000);
            w.WindowState = WindowState.Minimized;   // goes to the tray
            Pump();
            (w.Left, w.Top) = (-25000, -25000);
            Place();
            bool minimised = !w.IsVisible && At(-29000, -28000);

            SetField(w, "_offscreen", false);
            w.Show();
            (w.Left, w.Top) = (-27000, -27000);      // moved by the user while it is open
            Place();
            bool open = At(-27000, -27000);
            if (!minimised) failures++;
            if (!open) failures++;
            Log($"== window position: {(minimised ? "OK" : "FAIL")} minimised to the tray and back, {(open ? "OK" : "FAIL")} asked for while it is open");
            SetField(w, "_forceClose", true);
            w.Close();
        }

        // Tray context menu in every theme, with the "Settings" row in hover state.
        foreach (var lang in new[] { "en-US", "tr-TR" })
        {
            md[2] = new ResourceDictionary { Source = Pack($"Views/Strings/Strings.{lang}.xaml") };

            foreach (var key in new[] { "Str_Tray_NotifyUpdateTitle", "Str_Tray_NotifyUpdateBody", "Str_Tray_Settings" })
                if (loc.GetString(key) == key) { failures++; Log($"  FAIL [{lang}] missing string {key}"); }
            try { Log($"  [{lang}] update balloon: \"{loc.GetString("Str_Tray_NotifyUpdateTitle")}\" / \"{string.Format(CultureInfo.CurrentCulture, loc.GetString("Str_Tray_NotifyUpdateBody"), "2.2.0")}\""); }
            catch (FormatException ex) { failures++; Log($"  FAIL [{lang}] update body format: {ex.Message}"); }

            foreach (var themeEnum in new[]
            {
                Theme.Dark, Theme.Black, Theme.Light, Theme.White,
                Theme.Midnight, Theme.Crimson, Theme.Amethyst, Theme.Amber, Theme.Nord,
                Theme.Oled, Theme.OledLime, Theme.OledRed, Theme.OledScarlet, Theme.OledOrange, Theme.OledBlue, Theme.OledCyan,
            })
            {
                var trayType = typeof(MainWindow).Assembly.GetType("StandbyAndTimer.Services.Tray.TrayIconService")!;
                var tray = Activator.CreateInstance(trayType, [loc])!;
                var menu = (WinForms.ContextMenuStrip)trayType.GetMethod("BuildMenu", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(tray, null)!;
                ((ITrayIconService)tray).Refresh(new TrayState(true, 3, DeepPurge: true, GameMode: true, TimerLock: TimerLockMode.Locked, AutoPurge: true, FreeRamMb: 4250, StandbyRamMb: 2860, ActiveGames: ["Counter-Strike 2"]));
                // Same call path as App: public interface, after the menu exists.
                ((ITrayIconService)tray).ApplyTheme(themeEnum);
                Cloak(menu.Handle);   // drawing the menu makes it visible
                menu.Size = menu.GetPreferredSize(System.Drawing.Size.Empty);
                menu.PerformLayout();
                menu.Items[1].Select();   // hover on the "Settings" item
                using var bmp = new System.Drawing.Bitmap(menu.Width, menu.Height);
                menu.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, menu.Width, menu.Height));
                string theme = themeEnum.ToString();
                string p = Path.Combine(outDir, $"tray-{theme}-{lang}.png");
                bmp.Save(p, System.Drawing.Imaging.ImageFormat.Png);
                if (args.Contains("--docs") && theme == "Dark")
                    bmp.Save(Path.Combine(lang == "tr-TR" ? Path.Combine("docs", "tr") : "docs", "screenshot-tray.png"), System.Drawing.Imaging.ImageFormat.Png);

                // Sample the plain background and the hovered row: they must
                // be the palette colours, not the system accent.
                var bg = bmp.GetPixel(menu.Width / 2, menu.Height - 4);
                var hover = bmp.GetPixel(menu.Width - 12, menu.Items[1].Bounds.Top + menu.Items[1].Height / 2);
                // Expected = the WPF palette of the same theme (TrayMenuPalette duplicates it).
                var pal = new ResourceDictionary { Source = Pack($"Views/Styles/Palette.{theme}.xaml") };
                string Hex(string key) { var c = ((SolidColorBrush)pal[key]).Color; return $"{c.R:X2}{c.G:X2}{c.B:X2}"; }
                string expectBg = Hex("SurfaceBg"), expectHover = Hex("HoverBg");
                string gotBg = $"{bg.R:X2}{bg.G:X2}{bg.B:X2}", gotHover = $"{hover.R:X2}{hover.G:X2}{hover.B:X2}";
                bool ok = gotBg == expectBg && gotHover == expectHover;
                if (!ok) failures++;
                Log($"== tray {theme} {lang}: saved {Path.GetFileName(p)} ({menu.Width}x{menu.Height}) bg=#{gotBg} hover=#{gotHover} {(ok ? "OK" : $"FAIL expected bg=#{expectBg} hover=#{expectHover}")}");
                menu.Dispose();
            }
        }

        // Last, since it ends the application: Exit (tray, update, sign-out) with "close
        // straight to the tray" on closes the window too, and that is no close to the tray.
        {
            typeof(SystemViewModel).GetField("_closeToTrayDirectly", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(vm.SystemSettings, true);
            var w = new MainWindow(vm, size);
            typeof(MainWindow).GetMethod("HideOffscreen", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(w, null);
            int balloons = 0;
            w.MinimizedToTrayOnClose += (_, _) => balloons++;
            w.Close();        // the X button: this one is
            Pump();
            int onClose = balloons;
            Application.Current.Shutdown();
            Pump();
            bool ok = onClose == 1 && balloons == 1;
            if (!ok) failures++;
            Log($"== \"still running\" balloon: {(ok ? "OK" : "FAIL")} {onClose} on close, {balloons - onClose} on exit");
        }

        File.WriteAllLines(Path.Combine(outDir, "report.txt"), Report);
        Log(failures == 0 ? "RESULT: all binding checks passed" : $"RESULT: {failures} binding check(s) FAILED");
        return failures == 0 ? 0 : 1;
    }
}
