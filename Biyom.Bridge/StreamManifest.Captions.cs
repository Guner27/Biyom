using System.Text.RegularExpressions;

namespace Biyom.Bridge;

public static partial class StreamManifest
{
    private static readonly Regex CaptionServicePattern = new(@"^(?:CC[1-4]|SERVICE(?:[1-9]|[1-5]\d|6[0-3]))\z",
        RegexOptions.CultureInvariant);

    public static bool ValidCaptionService(string? service) =>
        service is { Length: >= 3 and <= 9 } && CaptionServicePattern.IsMatch(service);

    private sealed record EmbeddedCaption(MediaTrackOption Option, string Service);

    private static EmbeddedCaption CreateCaption(string group, string service, string language, string label)
    {
        string kind = service.StartsWith("CC", StringComparison.Ordinal) ? "CEA-608" : "CEA-708";
        string display = SafeLabel(label);
        return new(new("cea:" + MediaSelection.Key(group, service), $"{(display.Length > 0 ? display + " · " : "")}{kind} {service}",
            SafeLabel(language), StandaloneOnly:true), service);
    }

    private static EmbeddedCaption[] HlsCaptions(Choice choice, string[] lines)
    {
        if (choice.CaptionGroup is "" or "NONE") return [];
        return lines.Where(line => line.StartsWith("#EXT-X-MEDIA:", StringComparison.Ordinal)).Select(HlsParameters)
            .Where(row => row.GetValueOrDefault("TYPE") == "CLOSED-CAPTIONS" &&
                row.GetValueOrDefault("GROUP-ID") == choice.CaptionGroup && !row.ContainsKey("URI") &&
                ValidCaptionService(row.GetValueOrDefault("INSTREAM-ID")))
            .Select(row => CreateCaption(choice.CaptionGroup, row["INSTREAM-ID"], row.GetValueOrDefault("LANGUAGE", ""),
                row.GetValueOrDefault("NAME", "")))
            .DistinctBy(track => track.Option.Id).Take(24).ToArray();
    }

    private static EmbeddedCaption? SelectedCaption(EmbeddedCaption[] available, MediaSelection selection, bool standalone)
    {
        if (!selection.Subtitles.Any(id => id.StartsWith("cea:", StringComparison.Ordinal))) return null;
        if (!standalone || selection.Subtitles.Length != 1)
            throw new NotSupportedException("Gömülü CEA altyazısını ayrı SRT dosyası olarak seçin.");
        return available.FirstOrDefault(track => track.Option.Id == selection.Subtitles[0]) ??
            throw new InvalidDataException("Seçilen gömülü altyazı kanalı artık yayın listesinde yok.");
    }

    private static StreamPlan EmbeddedPlan(EmbeddedCaption track, StreamPiece[] video, bool hls, double duration) =>
        new([new(track.Option.Label, video, hls, "subtitle", track.Option.Language, track.Option.Label,
            "cea", track.Service)], false, duration);
}
