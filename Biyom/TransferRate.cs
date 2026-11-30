namespace Biyom;

internal sealed class TransferRate
{
    internal static readonly TimeSpan SampleInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(5);
    private readonly TimeProvider clock;
    private readonly long startedAt;
    private readonly Queue<Sample> samples = new();
    private Sample baseline;
    private Sample latest;

    private readonly record struct Sample(TimeSpan Time, long Bytes);
    internal long SampledBytes => latest.Bytes;

    internal TransferRate(long received, TimeProvider? clock = null)
    {
        this.clock = clock ?? TimeProvider.System;
        startedAt = this.clock.GetTimestamp();
        baseline = latest = new(TimeSpan.Zero, received);
    }

    internal double? Observe(long received)
    {
        var sample = new Sample(clock.GetElapsedTime(startedAt), received);
        if (sample.Bytes < latest.Bytes)
        {
            samples.Clear();
            baseline = latest = sample;
            return 0;
        }
        if (sample.Time - latest.Time < SampleInterval) return null;

        latest = sample;
        samples.Enqueue(sample);
        var cutoff = sample.Time - Window;
        while (samples.Peek().Time <= cutoff) baseline = samples.Dequeue();

        double bytes = sample.Bytes - baseline.Bytes;
        if (baseline.Time >= cutoff) return bytes / (sample.Time - baseline.Time).TotalSeconds;

        // Interpolate the byte counter at the window boundary for uneven samples.
        var next = samples.Peek();
        bytes -= (next.Bytes - baseline.Bytes) * ((cutoff - baseline.Time) / (next.Time - baseline.Time));
        return Math.Max(0, bytes) / Window.TotalSeconds;
    }
}
