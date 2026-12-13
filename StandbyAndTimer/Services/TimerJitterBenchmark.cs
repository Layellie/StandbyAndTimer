using System.Diagnostics;

namespace StandbyAndTimer.Services;

/// <summary>
/// Result of an on-demand <c>Thread.Sleep(1)</c> wake-up benchmark.
/// </summary>
public sealed record TimerJitterResult(
    double KernelResolutionMs,
    double AverageSleepMs,
    double MinSleepMs,
    double MaxSleepMs,
    double AverageDeltaMs,
    double MaxDeltaMs,
    int    SampleCount)
{
    public static TimerJitterResult FromSamples(IReadOnlyList<double> samplesMs, double kernelResolutionMs)
    {
        if (samplesMs.Count == 0)
            return new TimerJitterResult(kernelResolutionMs, 0, 0, 0, 0, 0, 0);

        double sum = 0;
        double min = double.MaxValue;
        double max = double.MinValue;
        for (int i = 0; i < samplesMs.Count; i++)
        {
            double s = samplesMs[i];
            sum += s;
            if (s < min) min = s;
            if (s > max) max = s;
        }
        double avg = sum / samplesMs.Count;
        return new TimerJitterResult(
            kernelResolutionMs,
            avg,
            min,
            max,
            Math.Max(0, avg - 1.0),
            Math.Max(0, max - 1.0),
            samplesMs.Count);
    }
}

/// <summary>
/// On-demand Sleep(1) accuracy and jitter measurement. Runs only when the user
/// presses Verify on the Timer card — zero background threads or polling.
/// </summary>
internal static class TimerJitterBenchmark
{
    public const int DefaultSamples = 40;

    public static Task<TimerJitterResult> MeasureAsync(
        Func<double>      queryKernelResolutionMs,
        int               sampleCount = DefaultSamples,
        CancellationToken ct          = default)
    {
        var tcs = new TaskCompletionSource<TimerJitterResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                // Brief warm-up so scheduler wake-up latency settles.
                for (int w = 0; w < 3; w++)
                {
                    ct.ThrowIfCancellationRequested();
                    Thread.Sleep(1);
                }

                double freqMs = Stopwatch.Frequency / 1000.0;
                var samples = new List<double>(Math.Max(1, sampleCount));
                for (int i = 0; i < sampleCount; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    long t0 = Stopwatch.GetTimestamp();
                    Thread.Sleep(1);
                    long t1 = Stopwatch.GetTimestamp();
                    samples.Add((t1 - t0) / freqMs);
                }

                double kernelMs = queryKernelResolutionMs();
                tcs.TrySetResult(TimerJitterResult.FromSamples(samples, kernelMs));
            }
            catch (OperationCanceledException)
            {
                tcs.TrySetCanceled(ct);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        })
        {
            Name         = "TimerJitter-Benchmark",
            IsBackground = true,
            Priority     = ThreadPriority.AboveNormal,
        };
        thread.Start();
        return tcs.Task;
    }
}
