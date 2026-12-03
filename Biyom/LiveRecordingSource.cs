using Biyom.Bridge;
using System.Globalization;

namespace Biyom;

internal static class LiveRecordingSource
{
    internal const int DefaultSeconds = 60;
    internal const int MinSeconds = 5;
    internal const int MaxSeconds = 3600;

    internal static bool TryHls(string address, out Uri? source)
    {
        if (Protocol.TryFileUri(address, out source) && source!.Fragment.Length == 0 &&
            (source.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase) ||
                source.AbsolutePath.EndsWith(".m3u", StringComparison.OrdinalIgnoreCase)))
            return true;
        source = null;
        return false;
    }

    internal static bool TryParse(string address, out Uri? source)
    {
        source = null;
        if (address.Length > 2048 || address.Any(ch => char.IsWhiteSpace(ch) || char.IsControl(ch) || ch == '\\') ||
            !Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("rtmp" or "rtmps" or "srt") ||
            uri.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6) ||
            uri.UserInfo.Length > 0 || uri.Fragment.Length > 0 || uri.Port == 0)
            return false;

        if (uri.Scheme == "srt")
        {
            if (uri.Port <= 0 || uri.AbsolutePath is not ("" or "/") || !SrtOptionsSupported(uri.Query))
                return false;
        }
        else if (uri.AbsolutePath.Trim('/').Length == 0)
            return false;

        source = uri;
        return true;
    }

    private static bool SrtOptionsSupported(string query)
    {
        if (query.Length == 0) return true;
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pair in query[1..].Split('&'))
        {
            string[] fields = pair.Split('=', 2);
            if (fields.Length != 2 || !names.Add(fields[0])) return false;
            string value = Uri.UnescapeDataString(fields[1]);
            bool valid = fields[0] switch
            {
                "mode" => value == "caller",
                "latency" => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int latency) &&
                    latency is >= 0 and <= 10_000_000,
                "streamid" => value.Length is > 0 and <= 512 && !value.Any(ch => char.IsControl(ch) || char.IsWhiteSpace(ch)),
                _ => false
            };
            if (!valid) return false;
        }
        return true;
    }
}
