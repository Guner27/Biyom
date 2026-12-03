namespace Biyom.Bridge;

public static partial class StreamManifest
{
    private sealed record HlsRendition(MediaTrackOption Option, Uri Address);

    private static (MediaTrackGroup? Group, string DefaultAudio) ExtraOptions(Choice choice, object document)
    {
        if (document is DashDocument dash) return dash.ExtraOptions(choice);
        var (uri, lines) = ((Uri, string[]))document;
        var (audio, subs) = HlsRenditions(choice, uri, lines);
        var embedded = HlsCaptions(choice, lines);
        if (audio.Length == 0 && subs.Length == 0 && embedded.Length == 0) return (null, "");
        var group = new MediaTrackGroup(MediaSelection.Key("hls", choice.AudioGroup, choice.SubtitleGroup, choice.CaptionGroup),
            audio.Select(track => track.Option).ToArray(), [..subs.Select(track => track.Option), ..embedded.Select(track => track.Option)]);
        return (group, audio.FirstOrDefault(track => track.Address == choice.Audio)?.Option.Id ?? "");
    }

    private static (HlsRendition[] Audio, HlsRendition[] Subtitles) HlsRenditions(Choice choice, Uri uri, string[] lines)
    {
        var rows = lines.Where(line => line.StartsWith("#EXT-X-MEDIA:")).Select(HlsParameters).ToArray();
        return (Find("AUDIO", choice.AudioGroup, 12), Find("SUBTITLES", choice.SubtitleGroup, 24));

        HlsRendition[] Find(string kind, string group, int maximum)
        {
            if (group.Length == 0) return [];
            return rows.Where(row => row.GetValueOrDefault("TYPE") == kind && row.GetValueOrDefault("GROUP-ID") == group &&
                    row.GetValueOrDefault("URI") is { Length: > 0 })
                .Take(maximum).Select(row =>
                {
                    var address = Link(uri, row["URI"]);
                    var language = SafeLabel(row.GetValueOrDefault("LANGUAGE", ""));
                    var name = SafeLabel(row.GetValueOrDefault("NAME", language));
                    var key = MediaSelection.Key(kind, group, row.GetValueOrDefault("NAME", ""), address.AbsoluteUri);
                    bool forced = row.GetValueOrDefault("FORCED") == "YES";
                    return new HlsRendition(new(key, name == "" ? kind == "AUDIO" ? "Ses" : "Altyazı" : name + (forced ? " (Zorunlu)" : ""), language), address);
                }).Where(track => track.Address != choice.Video).DistinctBy(track => track.Option.Id).ToArray();
        }
    }

    private static async Task<StreamPlan> PlanHlsExtraAsync(Choice choice, Uri uri, string[] lines, StreamPiece[] video,
        double duration, MediaSelection selection, bool standalone, Func<Uri, CancellationToken, Task<HttpResponseMessage>> fetch, CancellationToken token)
    {
        var (audio, subs) = HlsRenditions(choice, uri, lines);
        var embedded = SelectedCaption(HlsCaptions(choice, lines), selection, standalone);
        if (embedded is not null)
            return EmbeddedPlan(embedded, video, true, duration);
        var sounds = Find(selection.Audio, audio);
        var external = selection.External ?? [];
        var captions = Find(selection.Subtitles.Where(id => external.All(track => track.Id != id)).ToArray(), subs);
        if (!standalone && sounds.Length == 0 && choice.Audio is not null)
            sounds = [audio.FirstOrDefault(track => track.Address == choice.Audio) ??
                new(new("", "Ses", choice.Language), choice.Audio)];
        var result = new List<StreamTrack>();
        if (!standalone) result.Add(new("Görüntü", video, true, "video"));
        foreach (var track in sounds)
            result.Add(await LoadAsync(track, "audio", ""));
        foreach (var track in captions)
            result.Add(await LoadAsync(track, "subtitle", "hls-vtt"));
        foreach (var track in external)
        {
            var address = Link(uri, track.Url);
            var format = TextFormat(address, "vtt");
            result.Add(new(SafeLabel(track.Label), [new(address)], false, "subtitle", SafeLabel(track.Language), SafeLabel(track.Label), format));
        }
        if (standalone)
        {
            if (result.Single().SubtitleFormat == "hls-vtt")
            {
                if (video.Any(piece => piece.Discontinuity) || result[0].Pieces.Any(piece => piece.Discontinuity))
                    throw new NotSupportedException("Kesintili HLS zaman çizgisinde altyazı ayrı kaydedilemiyor.");
                int first = Array.FindIndex(video, piece => !piece.Initialization);
                result.Insert(0, new("Zaman örneği", video[..(first + 1)], true, "clock"));
            }
            return new(result.ToArray(), false, duration);
        }
        if (result.Any(track => track.Pieces.Any(piece => piece.Discontinuity)))
            throw new NotSupportedException("Zaman çizgisi kesintili HLS yayınlarında ses ve altyazı ekleme desteklenmiyor.");
        // Renditions can have different edge segments and rounded EXTINF values.
        // For suspicious audio lengths, check the assembled media timestamps before publishing.
        const double tolerance = 2.0;
        bool verifyAudioEnds = result.Any(track => track.Kind == "audio" && Math.Abs(track.Pieces.Sum(piece => piece.Seconds) - duration) > tolerance);
        return new(result.ToArray(), sounds.Length > 0, duration, verifyAudioEnds ? tolerance : null);

        static HlsRendition[] Find(string[] ids, HlsRendition[] available) => ids.Select(id =>
            available.FirstOrDefault(track => track.Option.Id == id) ??
                throw new InvalidDataException("Seçilen HLS ses veya altyazı parçası artık kaynakta yok.")).ToArray();

        async Task<StreamTrack> LoadAsync(HlsRendition track, string kind, string format)
        {
            string sidecar = kind == "subtitle" ? TextFormat(track.Address, "") : "";
            return new(track.Option.Label, sidecar.Length > 0 ? [new(track.Address)] : await ReadHlsTrackAsync(track.Address, fetch, token),
                sidecar == "", kind, track.Option.Language, track.Option.Label, sidecar == "" ? format : sidecar);
        }

        static string TextFormat(Uri address, string fallback) => Path.GetExtension(address.AbsolutePath).ToLowerInvariant() switch
        {
            ".vtt" => "vtt", ".srt" => "srt", ".ttml" => "ttml", _ => fallback
        };
    }
}
