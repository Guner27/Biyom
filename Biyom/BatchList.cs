using System.IO;

namespace Biyom;

internal sealed class BatchEntry(string address, string fileName)
{
    public string Address { get; } = address;
    public string FileName { get; } = fileName;
    public string Host => new Uri(Address).Host;
    public bool Include { get; set; } = true;
}

internal sealed record BatchList(IReadOnlyList<BatchEntry> Entries, int Invalid, int Duplicate, int Overflow)
{
    public const int MaximumLinks = 100;
    public const int MaximumTextSize = 256 * 1024;

    internal static BatchList Parse(string input)
    {
        var entries = new List<BatchEntry>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int invalid = 0, duplicate = 0, overflow = 0;
        foreach (string line in input.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (line.Length > 8192 || !Uri.TryCreate(line, UriKind.Absolute, out var uri) ||
                uri.Scheme is not ("http" or "https") || uri.Host.Length == 0 || uri.UserInfo.Length != 0)
            {
                invalid++;
                continue;
            }
            string key = uri.GetLeftPart(UriPartial.Query);
            if (!seen.Add(key)) { duplicate++; continue; }
            if (entries.Count == MaximumLinks) { overflow++; continue; }
            entries.Add(new(key, DownloadEngine.SafeName(Uri.UnescapeDataString(Path.GetFileName(uri.AbsolutePath)))));
        }
        return new(entries, invalid, duplicate, overflow);
    }
}
