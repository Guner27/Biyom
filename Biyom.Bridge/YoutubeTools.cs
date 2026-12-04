using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Biyom.Bridge;

public sealed record YoutubeOptions(VideoOption[] Video, int[] AudioBitrates, MediaTrackGroup[]? TrackGroups = null,
    YoutubeSourceAudio[]? SourceAudio = null, YoutubeMusicInfo? Music = null, double? DurationSeconds = null, long? Mp3SourceBytes = null);

public static partial class YoutubeTools
{
    private static readonly int[] Mp3Bitrates = [320, 256, 128];

    public static bool IsVideoPage(string? value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme!="https" || !uri.IsDefaultPort || uri.UserInfo.Length>0) return false;
        if (uri.Host is not ("www.youtube.com" or "youtube.com" or "m.youtube.com" or "music.youtube.com")) return false;
        return uri.AbsolutePath=="/watch" && Regex.IsMatch(uri.Query, @"(?:^\?|&)v=[A-Za-z0-9_-]{11}(?:&|$)");
    }
    public static string Tool(string root, string name)
    {
        var path=Path.Combine(root,"Araclar",name+".exe");
        if (!File.Exists(path)) throw new FileNotFoundException("YouTube araçları eksik. YouTubeAraclariniKur.cmd dosyasını çalıştırın.");
        return path;
    }
    public static ProcessStartInfo StartInfo(string root, IEnumerable<string> arguments)
    {
        var start=new ProcessStartInfo(Tool(root,"yt-dlp")) {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,
            StandardOutputEncoding=System.Text.Encoding.UTF8,StandardErrorEncoding=System.Text.Encoding.UTF8
        };
        string node = Path.Combine(root, "Araclar", "node.exe");
        string runtime = File.Exists(node) ? "node:" + node : "node";
        foreach(var arg in new[]{"--ignore-config","--no-playlist","--no-warnings","--encoding","utf-8","--js-runtimes",runtime})start.ArgumentList.Add(arg);
        foreach(var arg in arguments)start.ArgumentList.Add(arg);
        return start;
    }
    public static YoutubeOptions ParseOptions(string json, bool allowSourceQuality = false, bool music = false)
    {
        using var document=JsonDocument.Parse(json);
        var root=document.RootElement;
        EnsureOnDemand(root);
        if(!root.TryGetProperty("formats",out var formats)) return new([], []);
        var available = formats.EnumerateArray()
            .Where(f => !f.TryGetProperty("has_drm", out var drm) || drm.ValueKind != JsonValueKind.True).ToArray();
        var bestAudio = available.LastOrDefault(f => Field(f, "vcodec") == "none" && HasCodec(f, "acodec"));
        long? mp3SourceBytes = bestAudio.ValueKind == JsonValueKind.Object ? ExactSize(bestAudio) : null;
        double? durationSeconds = Number(root, "duration") is > 0 and <= 8640000 and var seconds ? seconds : null;
        if (music) return DescribeMusic(root, available) with { DurationSeconds = durationSeconds, Mp3SourceBytes = mp3SourceBytes };
        var video = available.Where(f => HasCodec(f, "vcodec"))
            .Select(f=>f.TryGetProperty("height",out var height)&&height.TryGetInt32(out var number)?number:0)
            .Where(h=>h>0&&h<=8640).Distinct().OrderByDescending(h=>h).Take(32)
            .Select(h=>new VideoOption(h,h+"p · ses + görüntü")).ToArray();
        var (groups, combinedIds) = DescribeExtraTracks(root, available);
        var tracks = DescribeTracks(available, allowSourceQuality).Select(option =>
        {
            bool separate = !combinedIds.Contains(option.VideoId);
            var group = groups.FirstOrDefault(group => group.Id == (separate ? "separate" : "combined"));
            return group is null ? option : option with { TrackGroup = group.Id, DefaultAudio = option.AudioId };
        }).ToArray();
        return new(tracks.Length > 0 ? tracks : video, available.Any(f => HasCodec(f, "acodec")) ? [..Mp3Bitrates] : [], groups,
            DurationSeconds: durationSeconds, Mp3SourceBytes: mp3SourceBytes);

        static bool HasCodec(JsonElement format, string key) => format.TryGetProperty(key, out var codec) &&
            codec.ValueKind == JsonValueKind.String && codec.GetString() is { Length: > 0 } name && name != "none";
    }
    private static void EnsureOnDemand(JsonElement root)
    {
        if ((root.TryGetProperty("is_live", out var live) && live.ValueKind == JsonValueKind.True) ||
            Field(root, "live_status") is "is_live" or "is_upcoming")
            throw new InvalidDataException("Canlı yayınlar bu sürümde desteklenmiyor.");
    }

    public static async Task<YoutubeOptions> InspectAsync(string root, string url, CancellationToken token, string manifest = "", string sourcePage = "")
        => ParseOptions(await ReadInfoAsync(root, url, token, manifest: manifest, sourcePage: sourcePage), manifest.Length > 0, IsMusicPage(url));

    public static async Task<(long? SourceBytes, long? Mp3Bytes, YoutubeMusicInfo? Music)> EstimateSizeAsync(
        string root, string url, string format, int audioBitrate, CancellationToken token, string manifest = "", string sourcePage = "", bool multiAudio = false)
    {
        using var document = JsonDocument.Parse(await ReadInfoAsync(root, url, token, format, manifest, sourcePage, multiAudio));
        var video = document.RootElement;
        var music = audioBitrate > 0 && IsMusicPage(url) ? ReadMusicInfo(video) : null;
        long? mp3Bytes = audioBitrate > 0 && video.TryGetProperty("duration", out var duration) &&
            duration.ValueKind == JsonValueKind.Number && duration.TryGetDouble(out double seconds) && seconds > 0 && double.IsFinite(seconds)
            ? checked((long)Math.Ceiling(seconds * audioBitrate * 125)) : null;
        if (video.TryGetProperty("requested_formats", out var parts) && parts.ValueKind == JsonValueKind.Array)
        {
            long sum = 0;
            foreach (var part in parts.EnumerateArray())
            {
                long? size = SizeOf(part);
                if (size is null) return (null, mp3Bytes, music);
                sum = checked(sum + size.Value);
            }
            return (sum > 0 ? sum : null, mp3Bytes, music);
        }
        return (SizeOf(video), mp3Bytes, music);

        static long? SizeOf(JsonElement item)
        {
            foreach (string key in new[] { "filesize", "filesize_approx" })
                if (item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number &&
                    value.TryGetInt64(out var size) && size > 0)
                    return size;
            return null;
        }
    }
    private static long? ExactSize(JsonElement format) =>
        format.TryGetProperty("filesize", out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt64(out long size) && size is > 0 and <= (1L << 50) ? size : null;

    private static async Task<string> ReadInfoAsync(string root,string url,CancellationToken token,string? format = null,string manifest = "",string sourcePage = "",bool multiAudio = false)
    {
        if (!IsVideoPage(url) && !IsManifest(url, manifest)) throw new ArgumentException("Geçersiz medya adresi.");
        string[] extractor = ExtractorArgs(manifest, url, sourcePage);
        if (multiAudio) extractor = [..extractor, "--audio-multistreams"];
        string[] arguments = format is null
            ? [..extractor, "--dump-single-json", "--skip-download", "--", url]
            : [..extractor, "--dump-single-json", "--skip-download", "-f", format, "--", url];
        using var process = Process.Start(StartInfo(root, arguments))!;
        using var registration=token.Register(()=>{try{if(!process.HasExited)process.Kill(true);}catch(InvalidOperationException){}});
        var stdout=process.StandardOutput.ReadToEndAsync(token);
        var stderr=process.StandardError.ReadToEndAsync(token);
        await process.WaitForExitAsync(token);
        var output=await stdout;var error=await stderr;
        if (process.ExitCode != 0)
        {
            if (error.Contains("DRM protected", StringComparison.OrdinalIgnoreCase))
                throw new IOException("Bu medya DRM korumalı.");
            if (error.Contains("HTTP Error 403", StringComparison.OrdinalIgnoreCase) ||
                error.Contains("HTTP Error 410", StringComparison.OrdinalIgnoreCase))
                throw new IOException("Yayın adresi artık erişilebilir değil. Videoyu tarayıcıda yeniden açıp tekrar deneyin.");
            throw new IOException("Medya kaynakları çözülemedi. Videoyu oynatıp tekrar deneyin.");
        }
        if(output.Length>8*1024*1024)throw new InvalidDataException("Video bilgisi beklenenden büyük.");
        return output;
    }
    public static bool IsOutputSelection(int height, string? container, int audioBitrate, bool allowSourceQuality = false) => container == "mp3"
        ? height == 0 && Mp3Bitrates.Contains(audioBitrate)
        : audioBitrate == 0 && (height is > 0 and <= 8640 || allowSourceQuality && height == 0) && container is "mkv" or "mp4";

    public static string FormatSelector(int height, string container, int audioBitrate = 0, string videoId = "", string audioId = "")
    {
        if (ValidSourceAudio(height, container, audioBitrate, videoId, audioId))
            return $"ba[format_id=\"{audioId}\"][ext={container}]";
        if (!IsOutputSelection(height, container, audioBitrate, allowSourceQuality: videoId is { Length: > 0 }) || !ValidTracks(videoId, audioId, audioBitrate))
            throw new ArgumentException("Kalite seçimi geçersiz.");
        if (videoId.Length > 0)
        {
            string video = $"bv*[format_id=\"{videoId}\"]";
            return audioId.Length == 0 ? video : video + $"+ba[format_id=\"{audioId}\"]";
        }
        if (container == "mp3") return "ba/b";
        return container=="mp4"
            ? $"bv[height={height}][ext=mp4]+ba[ext=m4a]/b[height={height}][ext=mp4]"
            : $"bv[height={height}]+ba/b[height={height}]";
    }
}

