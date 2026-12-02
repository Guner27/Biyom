using System.Globalization;

namespace Biyom;

internal sealed record MediaTrackProgress(string Label, long Received, long? Total, bool Finished, long FragmentIndex, long FragmentCount,
    long? EstimatedTotal = null)
{
    internal double Percent => Finished ? 100 : Total is > 0 ? Math.Min(99.9, Received * 100d / Total.Value) :
        FragmentCount > 0 ? Math.Min(99.9, FragmentIndex * 100d / FragmentCount) : 0;

    internal long? ProjectedTotal => Total is > 0 ? Total :
        Finished && Received > 0 ? Received : EstimatedTotal is > 0 && EstimatedTotal >= Received ? EstimatedTotal : null;

    internal static long? EstimateFromFragments(long mediaBytes, long initializationBytes, int completed, int count,
        double completedSeconds, double totalSeconds)
    {
        int minimumSamples = Math.Min(4, Math.Max(2, (count + 1) / 2));
        if (completed < minimumSamples || completed >= count || mediaBytes <= 0 || initializationBytes < 0) return null;
        double scale = completedSeconds > 0 && totalSeconds > completedSeconds
            ? totalSeconds / completedSeconds : (double)count / completed;
        double projected = Math.Ceiling(initializationBytes + mediaBytes * scale);
        return projected > 0 && projected < long.MaxValue ? (long)projected : null;
    }

    internal static long? ParseBytes(string value) =>
        decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var size) && size is >= 0 and <= long.MaxValue
            ? (long)size : null;
}
