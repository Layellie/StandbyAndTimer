using Microsoft.Extensions.DependencyInjection;
using StandbyAndTimer.Core.Interfaces;
using StandbyAndTimer.Infrastructure;

namespace StandbyAndTimer.Tests;

// After the crash dialog the app keeps running. Releasing the timer there
// left it off while the window still said it was on.
public class CrashHandlerTests
{
    private sealed class CountingTimer : ITimerResolutionService
    {
        public int Disposals;
        public bool IsActive => true;
        public uint TargetUnits { get; set; } = 5000;
        public event EventHandler<double>? ResolutionMeasured { add { } remove { } }
        public double QueryCurrentMs() => 0.5;
        public double Activate() => 0.5;
        public Task<double> ActivateAsync(CancellationToken ct = default) => Task.FromResult(0.5);
        public void Deactivate() { }
        public void Dispose() => Disposals++;
    }

    private static (CrashHandler handler, CountingTimer timer) Build()
    {
        var timer = new CountingTimer();
        var handler = new CrashHandler();
        handler.SetServices(new ServiceCollection().AddSingleton<ITimerResolutionService>(timer).BuildServiceProvider());
        return (handler, timer);
    }

    [Fact]
    public void A_reported_UI_error_keeps_the_timer()
    {
        var (handler, timer) = Build();
        string? shown = null;

        bool handled = handler.HandleUiException(new InvalidOperationException("boom"), text => { shown = text; });

        Assert.True(handled);
        Assert.Contains("boom", shown);
        Assert.Equal(0, timer.Disposals);
    }

    [Fact]
    public void A_UI_error_the_dialog_cannot_show_releases_the_timer_before_the_process_ends()
    {
        var (handler, timer) = Build();

        bool handled = handler.HandleUiException(new InvalidOperationException("boom"),
                                                 _ => throw new InvalidOperationException("no window"));

        Assert.False(handled);
        Assert.Equal(1, timer.Disposals);
    }

    // The crash text goes into a public GitHub issue: it must say which
    // version crashed and must not carry the account name.
    [Fact]
    public void The_crash_text_names_the_versions_and_hides_the_user_folder()
    {
        Exception ex;
        try
        {
            throw new System.IO.IOException(@"Access to C:\Users\Jane Doe\AppData\Local\x.json denied",
                                  new UnauthorizedAccessException(@"D:\users\jane\games\a.exe"));
        }
        catch (System.IO.IOException caught) { ex = caught; }

        string text = CrashHandler.FormatCrash(ex, "3.0.10", "Windows 11 Pro 24H2 (build 26100.1), X64");

        Assert.StartsWith("StandbyAndTimer 3.0.10" + Environment.NewLine + "Windows 11 Pro 24H2 (build 26100.1), X64", text);
        Assert.Contains(@"C:\Users\<user>\AppData\Local\x.json", text);
        Assert.Contains(@"D:\users\<user>\games\a.exe", text);
        Assert.DoesNotContain("Jane", text);
        Assert.DoesNotContain("jane", text);
        Assert.Contains("Type: System.IO.IOException", text);
    }
}
