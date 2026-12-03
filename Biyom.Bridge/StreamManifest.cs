
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Biyom.Bridge;

public sealed record StreamPiece(Uri Address, long? Offset = null, long? Length = null, double Seconds = 0,
    bool Initialization = false, bool Discontinuity = false);
public sealed record StreamTrack(string Label, StreamPiece[] Pieces, bool Hls, string Kind = "",
    string Language = "", string Title = "", string SubtitleFormat = "", string CaptionService = "");
public sealed record StreamPlan(StreamTrack[] Tracks, bool RequiresAudio, double DurationSeconds = 0, double? AudioEndTolerance = null);

public static partial class StreamManifest
{
    public const string Hls = "application/vnd.apple.mpegurl";
    public const string Dash = "application/dash+xml";
    public const string ProtectedStream = "Yayın şifreli veya DRM korumalı. Biyom bu yayını yerel olarak indiremez.";
    public const string LiveStream = "Bu kaynak canlı yayın içeriyor. Sonlu video indirmesi bu kaynak için kullanılamaz.";
    private const int PieceLimit = 40_000;
    private const int ManifestLimit = 2 * 1024 * 1024;
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private sealed record Choice(int Height, double Fps, string Codec, string Language, bool Mp4, bool HasAudio,
        Uri? Video = null, Uri? Audio = null, string VideoId = "", string AudioId = "",
        string AudioGroup = "", string SubtitleGroup = "", string CaptionGroup = "")
    {
        public string Key => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            string.Join('\n', Video?.AbsoluteUri, Audio?.AbsoluteUri, VideoId, AudioId))));
    }

    public static bool ValidKey(string? key) => key is { Length:64 } && key.All(Uri.IsHexDigit);

    public static Uri? Referrer(string sourcePage, Uri target)
    {
        if (!Protocol.TryFileUri(sourcePage, out var page) || page!.Scheme == "https" && target.Scheme == "http")
            return null;
        var origin = page.GetLeftPart(UriPartial.Authority);
        return new Uri(origin == target.GetLeftPart(UriPartial.Authority) ? page.GetLeftPart(UriPartial.Query) : origin + "/");
    }

    public static async Task<VideoOption[]> InspectAsync(string url, string mime, string sourcePage, CancellationToken token,
        string? toolsRoot = null)
        => (await InspectTracksAsync(url, mime, sourcePage, token, toolsRoot)).Video;

    public static async Task<(VideoOption[] Video, MediaTrackGroup[] TrackGroups)> InspectTracksAsync(
        string url, string mime, string sourcePage, CancellationToken token, string? toolsRoot = null)
    {
        using var client = new HttpClient(new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = true });
        var (choices, document) = await ReadAsync(url, mime, FetchAsync, token);
        var ordered = choices.OrderByDescending(choice => choice.Height).Take(20);
        if (document is DashDocument dash) ordered = ordered.Where(dash.CanPlan);
        var options = await FillMissingMetadataAsync(ordered.ToArray(), document, new Uri(url), sourcePage, toolsRoot, token);
        var catalog = new Dictionary<string, MediaTrackGroup>();
        var video = options.OrderByDescending(choice => choice.Height).SelectMany(choice =>
            (choice.Mp4 ? new[] { "mp4", "mkv" } : ["mkv"]).Select(container =>
            {
                var label = new List<string> { choice.Height > 0 ? $"{choice.Height}p" : "Kaynak kalitesi" };
                if (choice.Fps > 0) label.Add(choice.Fps.ToString("0.##", Invariant) + " FPS");
                if (choice.Codec.Length > 0) label.Add(choice.Codec);
                if (!choice.HasAudio) label.Add("Yalnızca görüntü");
                if (choice.Language.Length > 0) label.Add("Ses " + choice.Language);
                var (group, defaultAudio) = ExtraOptions(choice, document);
                if (group is not null && (catalog.ContainsKey(group.Id) || catalog.Count < 6)) catalog.TryAdd(group.Id, group);
                return new VideoOption(choice.Height, string.Join(" · ", label), container, VideoCodec:choice.Codec,
                    FrameRate:choice.Fps, HasAudio:choice.HasAudio, StreamKey:choice.Key,
                    TrackGroup:group is not null && catalog.ContainsKey(group.Id) ? group.Id : "", DefaultAudio:defaultAudio);
            })).ToArray();
        return (video, catalog.Values.ToArray());

        async Task<HttpResponseMessage> FetchAsync(Uri uri, CancellationToken token)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Referrer = Referrer(sourcePage, uri);
            request.Headers.AcceptEncoding.ParseAdd("identity");
            return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        }
    }

    public static async Task<StreamPlan> ResolveAsync(string url, string mime, string key, int height, string container,
        string hlsVideo, string hlsAudio, Func<Uri, CancellationToken, Task<HttpResponseMessage>> fetch, CancellationToken token,
        MediaSelection? selection = null)
    {
        var (choices, document) = await ReadAsync(url, mime, fetch, token);
        var choice = choices.FirstOrDefault(choice =>
            (choice.Height == height || choice.Height == 0 && key.Length > 0) && (container != "mp4" || choice.Mp4) &&
            (key.Length > 0 ? string.Equals(choice.Key, key, StringComparison.OrdinalIgnoreCase) :
                choice.Video?.AbsoluteUri == hlsVideo && (choice.Audio?.AbsoluteUri ?? "") == hlsAudio));
        if (choice is null) throw new InvalidDataException("Seçilen yayın kalitesi değişti. Tarayıcıdan yeniden seçin.");
        bool standalone = selection?.IsStandalone(container) == true;
        if (selection is not null && (!selection.IsValid || !standalone && container is not ("mkv" or "mp4") || key.Length == 0))
            throw new InvalidDataException("Ses ve altyazı seçimi geçersiz.");
        if (document is DashDocument dash)
        {
            var plan = dash.Plan(choice, selection, standalone);
            return standalone ? plan with { Tracks = plan.Tracks.Where(track => track.Kind == (container == "mka" ? "audio" : "subtitle")).ToArray() } : plan;
        }
        var (uri, lines) = ((Uri, string[]))document;
        var video = choice.Video == uri ? ParseHlsTrack(uri, lines) : await ReadHlsTrackAsync(choice.Video!, fetch, token);
        double videoSeconds = video.Sum(piece => piece.Seconds);
        if (selection is not null) return await PlanHlsExtraAsync(choice, uri, lines, video, videoSeconds, selection, standalone, fetch, token);
        if (choice.Audio is null) return new([new("Ses ve görüntü", video, true)], false, videoSeconds);
        var audio = await ReadHlsTrackAsync(choice.Audio, fetch, token);
        return new([new("Görüntü", video, true), new("Ses", audio, true)], true, Math.Max(videoSeconds, audio.Sum(piece => piece.Seconds)));
    }

    private static async Task<(Choice[], object)> ReadAsync(string url, string mime,
        Func<Uri, CancellationToken, Task<HttpResponseMessage>> fetch, CancellationToken token)
    {
        if (!YoutubeTools.IsManifest(url, mime)) throw new ArgumentException("Geçersiz medya adresi.");
        var (uri, text) = await FetchTextAsync(new Uri(url), fetch, token);
        if (mime == Hls)
        {
            var lines = HlsLines(text);
            var choices = HlsChoices(uri, lines);
            return (choices, (uri, lines));
        }
        var dash = new DashDocument(uri, text);
        return (dash.Choices(), dash);
    }

    private static async Task<(Uri, string)> FetchTextAsync(Uri uri,
        Func<Uri, CancellationToken, Task<HttpResponseMessage>> fetch, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(18));
        try
        {
            using var response = await fetch(uri, timeout.Token);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentEncoding.Any(value => !value.Equals("identity", StringComparison.OrdinalIgnoreCase)))
                throw new NotSupportedException("Yayın listesinin içerik kodlaması desteklenmiyor.");
            var finalUri = response.RequestMessage?.RequestUri ?? uri;
            if (!Protocol.TryFileUri(finalUri.AbsoluteUri, out _) || uri.Scheme == "https" && finalUri.Scheme == "http")
                throw new IOException("Güvenli yayın adresi bulunamadı.");
            if (response.Content.Headers.ContentLength > ManifestLimit)
                throw new InvalidDataException("Yayın listesi beklenenden büyük.");
            await using var body = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var data = new MemoryStream();
            byte[] buffer = new byte[8192];
            while (await body.ReadAsync(buffer, timeout.Token) is var read && read > 0)
            {
                if (data.Length + read > ManifestLimit) throw new InvalidDataException("Yayın listesi beklenenden büyük.");
                data.Write(buffer, 0, read);
            }
            return (finalUri, Encoding.UTF8.GetString(data.GetBuffer(), 0, (int)data.Length).TrimStart('\uFEFF'));
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new IOException("Yayın listesi zamanında alınamadı."); }
    }

    private static Uri Link(Uri parent, string reference)
    {
        if (!Uri.TryCreate(parent, reference, out var uri) || !Protocol.TryFileUri(uri.AbsoluteUri, out _) ||
            parent.Scheme == "https" && uri.Scheme == "http" || uri.Fragment.Length != 0)
            throw new InvalidDataException("Yayın listesinde geçersiz bir parça adresi var.");
        return uri;
    }

    private static string[] HlsLines(string text)
    {
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length == 0 || lines[0] != "#EXTM3U") throw new NotSupportedException("Geçerli HLS listesi bulunamadı.");
        if (lines.Any(line => (line.StartsWith("#EXT-X-KEY:") || line.StartsWith("#EXT-X-SESSION-KEY:")) &&
            HlsParameters(line).GetValueOrDefault("METHOD") != "NONE"))
            throw new InvalidDataException(ProtectedStream);
        if (lines.Any(line => line.StartsWith("#EXT-X-DEFINE:"))) throw new NotSupportedException("Bu HLS değişkenleri yerel olarak çözülemedi.");
        return lines;
    }

    private static Dictionary<string, string> HlsParameters(string line) =>
        Regex.Matches(line[(line.IndexOf(':') + 1)..], "([A-Z0-9-]+)=(?:\"([^\"]*)\"|([^,]*))")
            .GroupBy(match => match.Groups[1].Value).ToDictionary(group => group.Key,
                group => group.First().Groups[2].Success ? group.First().Groups[2].Value : group.First().Groups[3].Value.Trim());

    private static Choice[] HlsChoices(Uri uri, string[] lines)
    {
        var sounds = lines.Where(line => line.StartsWith("#EXT-X-MEDIA:")).Select(HlsParameters)
            .Where(attributes => attributes.GetValueOrDefault("TYPE") == "AUDIO").ToArray();
        var choices = new List<Choice>();
        for (int index = 1; index + 1 < lines.Length; index++)
        {
            if (!lines[index].StartsWith("#EXT-X-STREAM-INF:") || lines[index + 1].StartsWith('#')) continue;
            var attributes = HlsParameters(lines[index]);
            var codecs = attributes.GetValueOrDefault("CODECS", "").Split(',');
            string codec = codecs.FirstOrDefault(value => Mp4Video(value) || value.StartsWith("vp")) ?? "";
            if (codec.Length == 0 && codecs.Any(value => value.StartsWith("mp4a")) && !attributes.ContainsKey("RESOLUTION")) continue;
            int.TryParse(attributes.GetValueOrDefault("RESOLUTION", "").Split('x').Last(), out int height);
            if (height is < 0 or > 8640) continue;
            var video = Link(uri, lines[index + 1]);
            var renditions = attributes.TryGetValue("AUDIO", out string? group)
                ? sounds.Where(sound => sound.GetValueOrDefault("GROUP-ID") == group)
                    .OrderByDescending(sound => sound.GetValueOrDefault("DEFAULT") == "YES").Take(6).ToArray() : [];
            if (renditions.Length == 0) Add(null, "");
            foreach (var sound in renditions)
                Add(sound.TryGetValue("URI", out var link) && link.Length > 0 ? Link(uri, link) : null,
                    sound.GetValueOrDefault("LANGUAGE", ""));

            void Add(Uri? audio, string language)
            {
                if (audio == video) audio = null;
                choices.Add(new(height, FrameRate(attributes.GetValueOrDefault("FRAME-RATE")), codec, SafeLabel(language),
                    codec.Length == 0 || Mp4Video(codec), true, video, audio,
                    AudioGroup:attributes.GetValueOrDefault("AUDIO", ""), SubtitleGroup:attributes.GetValueOrDefault("SUBTITLES", ""),
                    CaptionGroup:attributes.GetValueOrDefault("CLOSED-CAPTIONS", "")));
            }
        }
        if (choices.Count > 0) return choices.DistinctBy(choice => choice.Key).ToArray();
        if (lines.Any(line => line.StartsWith("#EXT-X-STREAM-INF:")))
            throw new NotSupportedException("HLS ana listesinde uygun görüntü kalitesi bulunamadı.");
        _ = ParseHlsTrack(uri, lines);
        return [new(0, 0, "", "", true, true, uri)];
    }

    private static async Task<StreamPiece[]> ReadHlsTrackAsync(Uri uri,
        Func<Uri, CancellationToken, Task<HttpResponseMessage>> fetch, CancellationToken token)
    {
        var (final, text) = await FetchTextAsync(uri, fetch, token);
        return ParseHlsTrack(final, HlsLines(text));
    }

    private static StreamPiece[] ParseHlsTrack(Uri uri, string[] lines, bool live = false)
    {
        if (!live && !lines.Contains("#EXT-X-ENDLIST"))
            throw new InvalidDataException(LiveStream);
        var result = new List<StreamPiece>();
        double seconds = 0;
        string? range = null;
        bool discontinuity = false;
        StreamPiece? previous = null;
        foreach (var line in lines)
        {
            if (line.StartsWith("#EXTINF:") && (!double.TryParse(line[8..].Split(',')[0], NumberStyles.Float, Invariant, out seconds) ||
                !double.IsFinite(seconds) || seconds is <= 0 or > 86400))
                throw new InvalidDataException("HLS parçasının süresi geçersiz.");
            if (line == "#EXT-X-GAP" || line.StartsWith("#EXT-X-SKIP:"))
                throw new InvalidDataException("Yayının listesinde eksik parçalar var.");
            if (line == "#EXT-X-DISCONTINUITY") discontinuity = true;
            if (line.StartsWith("#EXT-X-BYTERANGE:")) range = line[17..];
            if (line.StartsWith("#EXT-X-MAP:"))
            {
                var map = HlsParameters(line);
                if (!map.TryGetValue("URI", out var address)) throw new InvalidDataException("HLS başlangıç parçası eksik.");
                result.Add(MakePiece(Link(uri, address), map.GetValueOrDefault("BYTERANGE"), null) with { Initialization = true });
            }
            if (line.StartsWith('#')) continue;
            if (seconds <= 0) throw new InvalidDataException("HLS parçasının süresi bulunamadı.");
            previous = MakePiece(Link(uri, line), range, previous) with { Seconds = seconds, Discontinuity = discontinuity };
            result.Add(previous);
            if (result.Count > PieceLimit) throw new NotSupportedException("HLS listesi çok fazla parça içeriyor.");
            (seconds, range, discontinuity) = (0, null, false);
        }
        if (seconds > 0 || !live && !result.Any(piece => !piece.Initialization))
            throw new InvalidDataException("HLS listesinde tüm parçalar bulunamadı.");
        return result.ToArray();
    }

    private static StreamPiece MakePiece(Uri uri, string? range, StreamPiece? previous)
    {
        if (range is null) return new(uri);
        var fields = range.Split('@');
        if (!long.TryParse(fields[0], out long count) || count <= 0 || fields.Length > 2)
            throw new InvalidDataException("HLS bayt aralığı geçersiz.");
        long offset;
        if (fields.Length == 1 && previous?.Address == uri && previous.Offset.HasValue && previous.Length.HasValue)
            offset = checked(previous.Offset.Value + previous.Length.Value);
        else if (fields.Length != 2 || !long.TryParse(fields[1], out offset) || offset < 0 || offset > long.MaxValue - count)
            throw new InvalidDataException("HLS bayt aralığı geçersiz.");
        return new(uri, offset, count);
    }

    private static bool Mp4Video(string codec) => codec.Split('.')[0] is "avc1" or "avc3" or "hvc1" or "hev1" or "av01" or "vp09" or "h264" or "hevc";
    private static string SafeLabel(string value) => new(value.Where(ch => !char.IsControl(ch)).Take(32).ToArray());
    private static double FrameRate(string? value)
    {
        string[] fields = (value ?? "").Split('/');
        if (!double.TryParse(fields[0], NumberStyles.Float, Invariant, out double fps)) return 0;
        if (fields.Length == 2 && double.TryParse(fields[1], NumberStyles.Float, Invariant, out var scale) && scale > 0) fps /= scale;
        return double.IsFinite(fps) && fps is > 0 and <= 1000 ? fps : 0;
    }
}
