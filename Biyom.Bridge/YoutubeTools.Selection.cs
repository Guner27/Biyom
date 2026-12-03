using System.Text.Json;
using System.Text.RegularExpressions;

namespace Biyom.Bridge;

public static partial class YoutubeTools
{
    // yt-dlp uses language keys such as en, en-US and en-orig in file names.
    private static readonly Regex SubtitleLanguage = new(@"^[A-Za-z0-9][A-Za-z0-9_-]{0,63}\z", RegexOptions.CultureInvariant);

    private static (MediaTrackGroup[] Groups, HashSet<string> Combined) DescribeExtraTracks(JsonElement root, JsonElement[] formats)
    {
        var subtitles = ReadSubtitles(root, "subtitles", false).Concat(ReadSubtitles(root, "automatic_captions", true))
            .OrderBy(track => track.Automatic).ThenBy(track => track.Language, StringComparer.OrdinalIgnoreCase)
            .Take(64).ToArray();
        var audio = formats.Reverse().Where(format => Field(format, "vcodec") == "none" && Has(Field(format, "acodec")))
            .Select(format => new MediaTrackOption(Field(format, "format_id"), Field(format, "format_note"),
                Field(format, "language")))
            .Where(track => TrackId.IsMatch(track.Id))
            .DistinctBy(track => track.Language.Length == 0 ? "unknown" : track.Language, StringComparer.OrdinalIgnoreCase)
            .Take(16).Select(track => new MediaTrackOption(track.Id,
                DisplayLabel(track.Label == "" || track.Label == "medium" || track.Label == "low" ?
                    track.Language == "" ? "Kaynak sesi" : track.Language : track.Label), DisplayLabel(track.Language))).ToArray();
        var combined = formats.Where(format => Has(Field(format, "vcodec")) && Has(Field(format, "acodec")))
            .Select(format => Field(format, "format_id")).ToHashSet(StringComparer.Ordinal);
        var groups = new List<MediaTrackGroup>();
        if (audio.Length > 0 || subtitles.Length > 0) groups.Add(new("separate", audio, subtitles));
        if (subtitles.Length > 0) groups.Add(new("combined", [], subtitles));
        return (groups.ToArray(), combined);

        static IEnumerable<MediaTrackOption> ReadSubtitles(JsonElement root, string property, bool automatic)
        {
            if (!root.TryGetProperty(property, out var captions) || captions.ValueKind != JsonValueKind.Object) yield break;
            foreach (var entry in captions.EnumerateObject())
            {
                if (!SubtitleLanguage.IsMatch(entry.Name) || entry.Value.ValueKind != JsonValueKind.Array) continue;
                var vtt = entry.Value.EnumerateArray().FirstOrDefault(format => Field(format, "ext") == "vtt");
                if (vtt.ValueKind == JsonValueKind.Undefined) continue;
                var name = Field(vtt, "name");
                yield return new((automatic ? "auto:" : "manual:") + entry.Name,
                    DisplayLabel(name.Length > 0 ? name : entry.Name), entry.Name, automatic);
            }
        }
    }

    private static string DisplayLabel(string text) =>
        new(text.Where(character => !char.IsControl(character)).Take(64).ToArray());

    public static async Task<(string Format, MediaTrackOption[] Audio, MediaTrackOption[] Subtitles)> ResolveExtraTracksAsync(
        string root, string url, int height, string videoId, string audioId, MediaSelection selection,
        CancellationToken token, string manifest = "", string sourcePage = "")
    {
        if (!selection.IsValid || !ValidTracks(videoId, audioId, 0) || videoId == "")
            throw new InvalidDataException("Medya parçası seçimi geçersiz.");
        using var document = JsonDocument.Parse(await ReadInfoAsync(root, url, token, manifest: manifest, sourcePage: sourcePage));
        EnsureOnDemand(document.RootElement);
        if (!document.RootElement.TryGetProperty("formats", out var list) || list.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Seçilen medya parçaları bulunamadı.");
        var formats = list.EnumerateArray().Where(item => !item.TryGetProperty("has_drm", out var drm) ||
            drm.ValueKind != JsonValueKind.True).ToArray();
        var video = formats.FirstOrDefault(item => Field(item, "format_id") == videoId && Has(Field(item, "vcodec")));
        if (video.ValueKind == JsonValueKind.Undefined || height > 0 && Number(video, "height") != height)
            throw new InvalidDataException("Seçilen görüntü artık kaynakta yok.");
        var (groups, combined) = DescribeExtraTracks(document.RootElement, formats);
        var group = groups.FirstOrDefault(item => item.Id == (combined.Contains(videoId) ? "combined" : "separate")) ??
            throw new InvalidDataException("Seçilen ses veya altyazı artık kaynakta yok.");
        var audio = MediaSelection.Resolve(selection.Audio, group.Audio);
        var subtitles = MediaSelection.Resolve(selection.Subtitles, group.Subtitles);
        if (audio.Length == 0)
        {
            if (audioId != "")
            {
                var original = formats.FirstOrDefault(item => Field(item, "format_id") == audioId &&
                    Field(item, "vcodec") == "none" && Has(Field(item, "acodec")));
                if (original.ValueKind == JsonValueKind.Undefined)
                    throw new InvalidDataException("Seçilen ses artık kaynakta yok.");
                audio = [new(audioId, "", DisplayLabel(Field(original, "language")))];
            }
            else if (combined.Contains(videoId))
                audio = [new(videoId, "", DisplayLabel(Field(video, "language")))];
        }
        string format = $"bv*[format_id=\"{videoId}\"]" + string.Concat(audio.Where(track => track.Id != videoId)
            .Select(track => $"+ba[format_id=\"{track.Id}\"]"));
        return (format, audio, subtitles);
    }
}
