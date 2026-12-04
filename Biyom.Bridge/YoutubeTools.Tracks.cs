using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Biyom.Bridge;

public static partial class YoutubeTools
{
    private static readonly Regex TrackId = new(@"^[A-Za-z0-9][A-Za-z0-9_.:-]{0,79}\z", RegexOptions.CultureInvariant);

    public static bool IsManifest(string? url, string? mime) =>
        mime is "application/vnd.apple.mpegurl" or "application/dash+xml" && Protocol.TryFileUri(url, out _);

    public static string[] ExtractorArgs(string manifest, string url, string sourcePage)
    {
        if (manifest.Length == 0) return [];
        string[] args = ["--use-extractors", "generic", "--no-allow-unplayable-formats"];
        if (!Protocol.TryFileUri(sourcePage, out var page) || !Protocol.TryFileUri(url, out var target) ||
            page!.Scheme == "https" && target!.Scheme == "http")
            return args;
        string origin = page.GetLeftPart(UriPartial.Authority);
        string referer = origin == target!.GetLeftPart(UriPartial.Authority)
            ? page.GetLeftPart(UriPartial.Query)
            : origin + "/";
        return [..args, "--referer", referer];
    }

    public static async Task<BrowserRequest> ResolveHlsSelectionAsync(string root, BrowserRequest request, CancellationToken token)
    {
        using var document = JsonDocument.Parse(await ReadInfoAsync(root, request.Url, token,
            manifest: request.Mime, sourcePage: request.SourcePage));
        EnsureOnDemand(document.RootElement);
        if (!document.RootElement.TryGetProperty("formats", out var formats) || formats.ValueKind != JsonValueKind.Array)
            throw new IOException("Seçilen yayın kalitesi artık bulunamadı.");
        var usable = formats.EnumerateArray().Where(format =>
            (!format.TryGetProperty("has_drm", out var drm) || drm.ValueKind != JsonValueKind.True) &&
            TrackId.IsMatch(Field(format, "format_id"))).ToArray();
        bool mp4 = request.Container == "mp4";
        var video = usable.LastOrDefault(format =>
            IsPlaylist(format, request.HlsVideoPlaylist) && Number(format, "height") == request.Height &&
            Field(format, "vcodec") != "none" && (!mp4 || Field(format, "ext") == "mp4"));
        bool needsAudio = request.HlsAudioPlaylist.Length > 0;
        string audioId = "";
        if (needsAudio)
        {
            var audio = usable.LastOrDefault(format =>
                IsPlaylist(format, request.HlsAudioPlaylist) && Field(format, "vcodec") == "none" &&
                (!mp4 || Field(format, "ext") is "mp4" or "m4a"));
            if (audio.ValueKind != JsonValueKind.Undefined) audioId = Field(audio, "format_id");
        }
        if (video.ValueKind == JsonValueKind.Undefined || needsAudio && audioId.Length == 0 ||
            !needsAudio && Field(video, "acodec") == "none" ||
            needsAudio && Has(Field(video, "acodec")))
            throw new IOException("Seçilen video veya ses akışı doğrulanamadı. Yayını yenileyip tekrar deneyin.");

        return request with
        {
            VideoId = Field(video, "format_id"), AudioId = audioId, HlsVideoPlaylist = "", HlsAudioPlaylist = ""
        };

        static bool IsPlaylist(JsonElement format, string playlist) =>
            Protocol.TryFileUri(Field(format, "url"), out var source) &&
            Protocol.TryFileUri(playlist, out var selected) &&
            string.Equals(source!.GetLeftPart(UriPartial.Query), selected!.GetLeftPart(UriPartial.Query), StringComparison.Ordinal);
    }

    public static bool ValidTracks(string? video, string? audio, int bitrate) =>
        video is not null && audio is not null && (video.Length == 0 ? audio.Length == 0 :
            bitrate == 0 && TrackId.IsMatch(video) && (audio.Length == 0 || (audio != video && TrackId.IsMatch(audio))));

    private static VideoOption[] DescribeTracks(JsonElement[] formats, bool allowSourceQuality)
    {
        var tracks = formats.Select(f => new Track(Field(f, "format_id"), Field(f, "ext"), Field(f, "vcodec"), Field(f, "acodec"),
            Field(f, "language"), (int)Number(f, "height"), Number(f, "fps"), ExactSize(f), Number(f, "filesize_approx")))
            .Where(t => TrackId.IsMatch(t.Id)).Reverse().ToArray();
        return new[] { "mkv", "mp4" }.SelectMany(container =>
        {
            bool mp4 = container == "mp4";
            var audio = tracks.Where(t => t.Video == "none" && Has(t.Audio) && (!mp4 || t.Ext is "m4a" or "mp4"))
                .DistinctBy(t => t.Language).Take(6).ToArray();
            return tracks.Where(t => (t.Height is > 0 and <= 8640 || allowSourceQuality && t.Height == 0) &&
                    t.Video != "none" && (!mp4 || t.Ext == "mp4"))
                .OrderByDescending(t => t.Height)
                .DistinctBy(t => (t.Height, t.Fps, t.Video.Split('.')[0], t.Language, t.Audio == "none"))
                .SelectMany(t => t.Audio == "none" && audio.Length > 0 ? audio.Select(a => Describe(t, a, container)) : [Describe(t, null, container)])
                .Take(32);
        }).ToArray();
    }

    private static VideoOption Describe(Track video, Track? audio, string container)
    {
        var label = new List<string> { video.Height > 0 ? $"{video.Height}p" : "Kaynak kalitesi" };
        if (video.Fps > 0) label.Add(video.Fps.ToString("0.##", CultureInfo.InvariantCulture) + " FPS");
        if (Has(video.Video)) label.Add(CodecName(video.Video));
        var sound = audio ?? video;
        if (Has(sound.Audio)) label.Add(CodecName(sound.Audio));
        if (sound.Audio == "none") label.Add("Yalnızca görüntü");
        if (sound.Language.Length > 0)
            label.Add(sound.Language is "tr" or "tr-TR" ? "Türkçe ses" : "Ses " + Short(sound.Language));
        double videoBytes = video.ExactBytes ?? video.ApproximateBytes;
        double audioBytes = audio is null ? 0 : audio.ExactBytes ?? audio.ApproximateBytes;
        if (videoBytes > 0 && (audio is null || audioBytes > 0))
            label.Add($"≈ {(videoBytes + audioBytes) / 1048576:0.#} MB");
        // A video-only format with a selected audio track needs both exact lengths to replace a lookup.
        long? exactBytes = audio is null ? video.ExactBytes : video.ExactBytes + audio.ExactBytes;
        return new(video.Height, string.Join(" · ", label), container, video.Id, audio?.Id ?? "",
            Short(video.Video), video.Fps, Has(sound.Audio), SourceBytes: exactBytes);
    }

    private static string CodecName(string codec) => codec.Split('.')[0].ToLowerInvariant() switch
    {
        "avc1" or "avc3" or "h264" => "H.264",
        "av01" or "av1" => "AV1",
        "vp09" or "vp9" => "VP9",
        "hvc1" or "hev1" or "hevc" => "HEVC",
        "aac" => "AAC",
        "opus" => "Opus",
        _ when codec.StartsWith("mp4a.40.", StringComparison.OrdinalIgnoreCase) => "AAC",
        _ => Short(codec)
    };

    private static bool Has(string value) => value is not ("" or "none");
    private static string Short(string value) => value[..Math.Min(value.Length, 24)];
    private static string Field(JsonElement item, string key) => item.TryGetProperty(key, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
    private static double Number(JsonElement item, string key) => item.TryGetProperty(key, out var value) &&
        value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var n) ? n : 0;
    private sealed record Track(string Id, string Ext, string Video, string Audio, string Language, int Height, double Fps, long? ExactBytes, double ApproximateBytes);
}
