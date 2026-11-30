using System.Globalization;

namespace Biyom;

internal sealed record MediaTrackProgress(string Label, long Received, long? Total, bool Finished, long FragmentIndex, long FragmentCount)
{
    internal double Percent => Finished ? 100 : Total is > 0 ? Math.Min(99.9, Received * 100d / Total.Value) :
        FragmentCount > 0 ? Math.Min(99.9, FragmentIndex * 100d / FragmentCount) : 0;

    internal static long? ParseBytes(string value) =>
        decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var size) && size is >= 0 and <= long.MaxValue
            ? (long)size : null;
}
