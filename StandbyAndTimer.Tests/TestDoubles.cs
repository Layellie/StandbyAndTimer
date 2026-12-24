using System.Reflection;
using StandbyAndTimer.Core.Interfaces;
using StandbyAndTimer.Core.Models;
using StandbyAndTimer.ViewModels;

namespace StandbyAndTimer.Tests;

// No-op stand-in for any service interface: void -> nothing, value types ->
// default, Task -> completed, Task<T> -> completed default.
public class NullProxy : DispatchProxy
{
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        var rt = targetMethod!.ReturnType;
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

    public static T Of<T>() where T : class => Create<T, NullProxy>();
}

// Returns the key itself, so tests compare against resource keys.
public sealed class FakeLocalization : ILocalizationService
{
    public Language CurrentLanguage { get; set; } = Language.English;
    public void SetLanguage(Language lang) => CurrentLanguage = lang;
    /// <summary>Real texts for the keys a test reads the finished text of.</summary>
    public Dictionary<string, string> Texts { get; } = [];
    public string GetString(string key) => Texts.GetValueOrDefault(key, key);
    public event EventHandler? LanguageChanged { add { } remove { } }
}

// Counts Activate / Deactivate; never calls NtSetTimerResolution.
public sealed class FakeTimer : ITimerResolutionService
{
    public int Activations { get; private set; }
    public int Deactivations { get; private set; }
    public bool IsActive { get; private set; }
    public uint TargetUnits { get; set; } = 5000;
    public event EventHandler<double>? ResolutionMeasured { add { } remove { } }
    public double Activate() { Activations++; IsActive = true; return TargetUnits / 10_000.0; }
    public Task<double> ActivateAsync(CancellationToken ct = default) => Task.FromResult(Activate());
    public void Deactivate() { Deactivations++; IsActive = false; }
    /// <summary>What Windows runs at without this app's request (tests set it).</summary>
    public double CurrentMs { get; set; } = 15.625;
    public double QueryCurrentMs() => IsActive ? TargetUnits / 10_000.0 : CurrentMs;
    public void Dispose() { }
}

// The logon task as Windows has it. Null: it could not be read.
public sealed class FakeAutoStart(bool? task) : IAutoStartService
{
    public bool? TaskOn { get; set; } = task;
    /// <summary>False: Windows refuses to make or remove the task.</summary>
    public bool Works { get; set; } = true;
    /// <summary>Runs while the state is being read.</summary>
    public Action? Reading { get; set; }
    public List<string> Calls { get; } = [];
    public Task<bool> EnableAsync(string executablePath) => Set("on", true);
    public Task<bool> DisableAsync() => Set("off", false);
    public Task UpgradeAsync() => Task.CompletedTask;
    public Task<bool?> IsEnabledAsync() { var now = TaskOn; Reading?.Invoke(); return Task.FromResult(now); }
    private Task<bool> Set(string call, bool on)
    {
        Calls.Add(call);
        if (Works) TaskOn = on;
        return Task.FromResult(Works);
    }
}

// Returns a fixed snapshot from Load and records every Save in memory.
public sealed class FakeSettingsStore(AppSettings? toLoad = null) : ISettingsService
{
    public List<AppSettings> Saved { get; } = [];
    public AppSettings Load() => toLoad ?? new AppSettings { FirstRunCompleted = true };
    public void Save(AppSettings settings) => Saved.Add(settings);
}

// Builds the view model pair the way App does, with fakes everywhere.
public sealed class Harness
{
    public FakeSettingsStore Store { get; }
    public FakeTimer Timer { get; } = new();
    public FakeLocalization Loc { get; } = new();
    public SettingsViewModel Settings { get; }
    public MainViewModel Main { get; }

    public Harness(AppSettings? toLoad = null, IStandbyPurgeService? purge = null,
                   IMemoryMonitorService? memory = null, IGameDetectionService? detection = null,
                   IPurgeStatsStore? purgeStats = null, IAutoStartService? autoStart = null,
                   MaintenanceViewModel? maintenance = null)
    {
        Store    = new FakeSettingsStore(toLoad);
        Settings = new SettingsViewModel(autoStart ?? NullProxy.Of<IAutoStartService>(), Loc, Store,
                                         NullProxy.Of<IUpdateService>(), NullProxy.Of<IThemeService>(),
                                         NullProxy.Of<ILogTailReader>());
        Main     = new MainViewModel(Timer, purge ?? NullProxy.Of<IStandbyPurgeService>(),
                                     memory ?? NullProxy.Of<IMemoryMonitorService>(), Store, Loc,
                                     detection ?? NullProxy.Of<IGameDetectionService>(), Settings,
                                     purgeStats: purgeStats, maintenance: maintenance);
        Main.NowMs = () => NowMs;
    }

    /// <summary>The clock the running games are timed with.</summary>
    public long NowMs { get; set; } = 1_000_000;

    /// <summary>A game was closed and stayed closed: the tick after the grace time, with the games still running.</summary>
    public Task GamesClosedAsync(params string[] stillRunning)
    {
        NowMs += MainViewModel.GameExitGraceMs;
        return Main.HandleRunningGamesAsync(stillRunning);
    }

    public AppSettings LastSaved => Store.Saved[^1];
}
