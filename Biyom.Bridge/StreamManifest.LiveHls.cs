using System.Globalization;
using System.Net.Http;

namespace Biyom.Bridge;

public sealed record HlsLiveSegment(StreamPiece Media, StreamPiece? Initialization);
public sealed record HlsLiveWindow(Uri Playlist, long FirstSequence, int TargetSeconds, bool Ended, HlsLiveSegment[] Segments);

public static partial class StreamManifest
{
    public static async Task<HlsLiveWindow> ReadLiveHlsAsync(Uri playlist, bool selectVariant,
        Func<Uri, CancellationToken, Task<HttpResponseMessage>> fetch, CancellationToken token)
    {
        var (address, text) = await FetchTextAsync(playlist, fetch, token);
        var lines = HlsLines(text);
        if (lines.Any(line => line.StartsWith("#EXT-X-STREAM-INF:", StringComparison.Ordinal)))
        {
            if (!selectVariant)
                throw new InvalidDataException("Canlı HLS listesi kayıt sırasında değişti.");
            var muxedGroups = lines.Where(line => line.StartsWith("#EXT-X-MEDIA:", StringComparison.Ordinal))
                .Select(HlsParameters).Where(row => row.GetValueOrDefault("TYPE") == "AUDIO" && !row.ContainsKey("URI"))
                .Select(row => row.GetValueOrDefault("GROUP-ID")).ToHashSet(StringComparer.Ordinal);
            var choice = HlsChoices(address, lines)
                .Where(item => item.Audio is null && (item.AudioGroup.Length == 0 || muxedGroups.Contains(item.AudioGroup)))
                .OrderByDescending(item => item.Height).FirstOrDefault() ??
                throw new NotSupportedException("Canlı HLS kaydı için ses ve görüntünün aynı listede olması gerekir.");
            playlist = choice.Video!;
            (address, text) = await FetchTextAsync(playlist, fetch, token);
            lines = HlsLines(text);
            if (lines.Any(line => line.StartsWith("#EXT-X-STREAM-INF:", StringComparison.Ordinal)))
                throw new NotSupportedException("İç içe canlı HLS listesi desteklenmiyor.");
        }

        bool ended = lines.Contains("#EXT-X-ENDLIST");
        if (selectVariant && (ended || lines.Contains("#EXT-X-PLAYLIST-TYPE:VOD")))
            throw new InvalidDataException("Bu HLS yayını canlı değil.");

        const string sequenceTag = "#EXT-X-MEDIA-SEQUENCE:";
        const string durationTag = "#EXT-X-TARGETDURATION:";
        string? sequence = lines.FirstOrDefault(line => line.StartsWith(sequenceTag, StringComparison.Ordinal));
        if (!long.TryParse(sequence?[sequenceTag.Length..] ?? "0", NumberStyles.None, Invariant, out long first) ||
            first > long.MaxValue - PieceLimit)
            throw new InvalidDataException("Canlı HLS parça numarası geçersiz.");
        string? duration = lines.FirstOrDefault(line => line.StartsWith(durationTag, StringComparison.Ordinal));
        if (duration is null || !int.TryParse(duration[durationTag.Length..], NumberStyles.None, Invariant, out int target) ||
            target is < 1 or > 120)
            throw new InvalidDataException("Canlı HLS hedef parça süresi geçersiz veya desteklenmiyor.");

        var segments = new List<HlsLiveSegment>();
        StreamPiece? initialization = null;
        foreach (var piece in ParseHlsTrack(address, lines, live:true))
        {
            if (piece.Initialization) initialization = piece;
            else segments.Add(new(piece, initialization));
        }
        return new(playlist, first, target, ended, segments.ToArray());
    }
}
