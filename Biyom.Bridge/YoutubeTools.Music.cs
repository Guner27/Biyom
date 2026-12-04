using System.Text.Json;

namespace Biyom.Bridge;

public sealed record YoutubeSourceAudio(string Container, string AudioId, string Codec, int Bitrate, long? Bytes);
public sealed record YoutubeMusicInfo(string Title, string Artist, string Album, int Year, string Artwork)
{
    [System.Text.Json.Serialization.JsonIgnore]
    internal bool IsValid => ValidText(Title) && ValidText(Artist) && ValidText(Album) &&
        (Year == 0 || Year is >= 1000 and <= 9999) && Artwork is not null &&
        (Artwork.Length == 0 || YoutubeTools.MusicArtworkUri(Artwork) is not null);

    private static bool ValidText(string? value) => value is { Length: <= 512 } && !value.Contains('\0');
}

public static partial class YoutubeTools
{
    public static bool IsMusicPage(string? value) =>
        IsVideoPage(value) && new Uri(value!).Host == "music.youtube.com";

    public static bool IsSourceAudio(string? container) => container is "m4a" or "webm";

    public static bool ValidSourceAudio(int height, string? container, int bitrate, string? video, string? audio) =>
        height == 0 && IsSourceAudio(container) && bitrate == 0 && video == "" && audio is not null && TrackId.IsMatch(audio);

    public static Uri? MusicArtworkUri(string? address)
    {
        if (address is not { Length: > 0 and <= 2048 } || !Uri.TryCreate(address, UriKind.Absolute, out var uri) ||
            uri.Scheme != "https" || !uri.IsDefaultPort || uri.UserInfo.Length != 0)
            return null;
        return uri.Host is "lh3.googleusercontent.com" or "lh4.googleusercontent.com" or "lh5.googleusercontent.com" or
            "lh6.googleusercontent.com" or "i.ytimg.com" or "yt3.ggpht.com" or "yt3.googleusercontent.com" ? uri : null;
    }

    private static YoutubeOptions DescribeMusic(JsonElement root, JsonElement[] available)
    {
        var original = available.Reverse().Where(format =>
                Field(format, "vcodec") == "none" && TrackId.IsMatch(Field(format, "format_id")) &&
                (Field(format, "ext"), CodecName(Field(format, "acodec"))) is ("m4a", "AAC") or ("webm", "Opus"))
            .DistinctBy(format => Field(format, "ext"))
            .Select(format => new YoutubeSourceAudio(Field(format, "ext"), Field(format, "format_id"),
                CodecName(Field(format, "acodec")), BoundedInt(Number(format, "abr"), 10000),
                Number(format, "filesize") is > 0 and < long.MaxValue and var bytes ? (long)bytes : null)).ToArray();

        return new([], available.Any(format => Has(Field(format, "acodec"))) ? [..Mp3Bitrates] : [],
            SourceAudio: original, Music: ReadMusicInfo(root));
    }

    private static YoutubeMusicInfo ReadMusicInfo(JsonElement root)
    {
        string title = Field(root, "track").Trim();
        if (title.Length == 0) title = Field(root, "title").Trim();
        int year = BoundedInt(Number(root, "release_year"), 9999);
        if (year == 0 && Field(root, "release_date") is { Length: 8 } date)
            int.TryParse(date.AsSpan(0, 4), out year);
        return new(Limit(title, 512), Limit(Field(root, "artist"), 512), Limit(Field(root, "album"), 512),
            year >= 1000 ? year : 0, MusicArtworkUri(Field(root, "thumbnail"))?.AbsoluteUri ?? "");

        static string Limit(string value, int maxLength)
        {
            value = value.Replace("\0", "").Trim();
            return value[..Math.Min(value.Length, maxLength)];
        }
    }

    private static int BoundedInt(double value, int max) => value is > 0 && value <= max ? (int)Math.Round(value) : 0;
}
