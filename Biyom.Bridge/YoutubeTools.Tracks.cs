using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Biyom.Bridge;

public static partial class YoutubeTools
{
    private static readonly Regex TrackId = new(@"^[A-Za-z0-9][A-Za-z0-9_.:-]{0,79}\z", RegexOptions.CultureInvariant);

    public static bool IsManifest(string? url, string? mime) =>
        mime is "application/vnd.apple.mpegurl" or "application/dash+xml" && Protocol.TryFileUri(url, out _);

    public static string[] ExtractorArgs(string manifest) => manifest.Length == 0 ? [] : ["--use-extractors", "generic", "--no-allow-unplayable-formats"];

    public static bool ValidTracks(string? video, string? audio, int bitrate) =>
        video is not null && audio is not null && (video.Length == 0 ? audio.Length == 0 :
            bitrate == 0 && TrackId.IsMatch(video) && (audio.Length == 0 || (audio != video && TrackId.IsMatch(audio))));

    private static VideoOption[] DescribeTracks(JsonElement[] formats)
    {
        var tracks = formats.Select(f => new Track(Field(f, "format_id"), Field(f, "ext"), Field(f, "vcodec"), Field(f, "acodec"),
            Field(f, "language"), (int)Number(f, "height"), Number(f, "fps"), Number(f, "filesize") is > 0 and var size ? size : Number(f, "filesize_approx")))
            .Where(t => TrackId.IsMatch(t.Id)).Reverse().ToArray();
        return new[] { "mkv", "mp4" }.SelectMany(container =>
        {
            bool mp4 = container == "mp4";
            var audio = tracks.Where(t => t.Video == "none" && Has(t.Audio) && (!mp4 || t.Ext is "m4a" or "mp4"))
                .DistinctBy(t => t.Language).Take(6).ToArray();
            return tracks.Where(t => t.Height is > 0 and <= 8640 && t.Video != "none" && (!mp4 || t.Ext == "mp4"))
                .OrderByDescending(t => t.Height)
                .DistinctBy(t => (t.Height, t.Fps, t.Video.Split('.')[0], t.Language, t.Audio == "none"))
                .SelectMany(t => t.Audio == "none" && audio.Length > 0 ? audio.Select(a => Describe(t, a, container)) : [Describe(t, null, container)])
                .Take(32);
        }).ToArray();
    }

    private static VideoOption Describe(Track video, Track? audio, string container)
    {
        var label = new List<string> { $"{video.Height}p" };
        if (video.Fps > 0) label.Add(video.Fps.ToString("0.##", CultureInfo.InvariantCulture) + " FPS");
        if (Has(video.Video)) label.Add(Short(video.Video));
        var sound = audio ?? video;
        if (Has(sound.Audio)) label.Add(Short(sound.Audio));
        if (sound.Audio == "none") label.Add("Yalnızca görüntü");
        if (sound.Language.Length > 0) label.Add("Ses " + Short(sound.Language));
        if (video.Bytes > 0 && (audio is null || audio.Bytes > 0))
            label.Add($"≈ {(video.Bytes + (audio?.Bytes ?? 0)) / 1048576:0.#} MB");
        return new(video.Height, string.Join(" · ", label), container, video.Id, audio?.Id ?? "");
    }

    private static bool Has(string value) => value is not ("" or "none");
    private static string Short(string value) => value[..Math.Min(value.Length, 24)];
    private static string Field(JsonElement item, string key) => item.TryGetProperty(key, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
    private static double Number(JsonElement item, string key) => item.TryGetProperty(key, out var value) &&
        value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var n) ? n : 0;
    private sealed record Track(string Id, string Ext, string Video, string Audio, string Language, int Height, double Fps, double Bytes);
}
