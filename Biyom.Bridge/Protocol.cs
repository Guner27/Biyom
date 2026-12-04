using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace Biyom.Bridge;

public sealed record BrowserRequest(string Action, string Url = "", string Title = "", string Mime = "", string RequestId = "", int Height = 0, string Container = "mkv", string FileName = "", string SourcePage = "", string Cookie = "", string[]? Links = null, int AudioBitrate = 0, string VideoId = "", string AudioId = "", string Referer = "", string HlsVideoPlaylist = "", string HlsAudioPlaylist = "", string StreamKey = "", int ImageLength = 0, MediaSelection? MediaTracks = null, string Provider = "", int SubtitleBytes = 0, YoutubeMusicInfo? Music = null, MediaSourceEstimate? SourceEstimate = null);
public sealed record MediaSourceEstimate(long SourceBytes, long ObservedAt, double? DurationSeconds = null, YoutubeMusicInfo? Music = null);
public sealed record BridgeReply(bool Ok, string Message, string? JobId = null, VideoOption[]? Options = null, int[]? AudioBitrates = null, MediaTrackGroup[]? TrackGroups = null, string? ProviderDiagnostic = null,
    YoutubeSourceAudio[]? SourceAudio = null, YoutubeMusicInfo? Music = null, double? DurationSeconds = null, long? Mp3SourceBytes = null);
public sealed record VideoOption(int Height, string Label, string Container = "", string VideoId = "", string AudioId = "", string VideoCodec = "", double FrameRate = 0, bool HasAudio = true, string StreamKey = "", string TrackGroup = "", string DefaultAudio = "", long? SourceBytes = null);

public static class Protocol
{
    public const int MaxMessage = 65536;
    public const string HostName = "com.akis.download";
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public static bool WaitsForDownloadConfirmation(string action) =>
        action is "offer-file" or "offer-image" or "download-subtitle" or "download" or "download-youtube" or "download-stream";
    public static string DataDirectory
    {
        get
        {
            string? custom = Environment.GetEnvironmentVariable("BIYOM_DATA_HOME") ?? Environment.GetEnvironmentVariable("AKIS_DATA_HOME");
            if (!string.IsNullOrWhiteSpace(custom)) return Path.GetFullPath(custom);
            string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string current = Path.Combine(root, "Biyom");
            string legacy = Path.Combine(root, "Akis");
            return !Directory.Exists(current) && Directory.Exists(legacy) ? legacy : current;
        }
    }
    public static string PipeName
    {
        get
        {
            string identity = WindowsIdentity.GetCurrent().User!.Value + "|" + DataDirectory.ToUpperInvariant();
            return "Akis.Browser." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..24];
        }
    }
    public static void Validate(BrowserRequest request)
    {
        if (request.Music is { } music && (request.Action != "download-youtube" || request.Container != "mp3" ||
            !YoutubeTools.IsMusicPage(request.Url) || !music.IsValid))
            throw new ArgumentException("MP3 parça bilgileri geçersiz.");
        if (request.Referer != "" &&
            (request.Action != "download" || request.Mime != "video/mp4" ||
             !TryFileUri(request.Referer, out var referer) || !TryFileUri(request.Url, out var targetUri) ||
             referer!.Fragment.Length != 0 || referer.Scheme == "https" && targetUri!.Scheme == "http"))
            throw new ArgumentException("Video kaynak başlığı geçersiz.");
        if (request.Provider is not ("" or "biyom" or "yt-dlp") || request.Provider != "" && request.Action != "inspect-stream")
            throw new ArgumentException("İndirme sağlayıcısı geçersiz.");
        bool standalone = request.MediaTracks?.IsStandalone(request.Container) == true && request.Action == "download-stream" && request.StreamKey != "";
        if (request.MediaTracks is { } selection &&
            (!selection.IsValid || !standalone && request.Container is not ("mkv" or "mp4") || request.AudioBitrate != 0 ||
             selection.External is { Length: > 0 } external && (request.Mime != StreamManifest.Hls || request.StreamKey == "" ||
                 external.Any(track => !TryFileUri(track.Url, out _) || request.Url.StartsWith("https:", StringComparison.OrdinalIgnoreCase) &&
                     !track.Url.StartsWith("https:", StringComparison.OrdinalIgnoreCase))) ||
             request.Action is not ("download-youtube" or "download-stream") ||
             request.StreamKey == "" && request.VideoId == "" || request.HlsVideoPlaylist != "" || request.HlsAudioPlaylist != ""))
            throw new ArgumentException("Ses ve altyazı seçimi geçersiz.");
        bool localSelection = !string.IsNullOrEmpty(request.StreamKey);
        if (localSelection && (request.Action != "download-stream" || !StreamManifest.ValidKey(request.StreamKey) ||
            request.VideoId != "" || request.AudioId != "" || request.HlsVideoPlaylist != "" || request.HlsAudioPlaylist != ""))
            throw new ArgumentException("Yerel yayın seçimi geçersiz.");
        bool hlsSelection = request.HlsVideoPlaylist != "" || request.HlsAudioPlaylist != "";
        if (hlsSelection &&
            (request.Action != "download-stream" || request.Mime != "application/vnd.apple.mpegurl" ||
             request.Height <= 0 || request.VideoId != "" || request.AudioId != "" ||
             !TryFileUri(request.HlsVideoPlaylist, out _) ||
             request.HlsAudioPlaylist != "" && !TryFileUri(request.HlsAudioPlaylist, out _)))
            throw new ArgumentException("HLS yayın seçimi geçersiz.");
        if (request.Action == "download-subtitle")
        {
            if (!TryFileUri(request.Url, out var targetSubtitle) || !TryFileUri(request.SourcePage, out var subtitlePage) ||
                targetSubtitle!.Fragment.Length != 0 || subtitlePage!.Scheme == "https" && targetSubtitle.Scheme != "https" ||
                request.Mime is not ("vtt" or "srt" or "ttml") || request.Container != "srt" || request.Cookie != "" ||
                request.SubtitleBytes is < 0 or > 4 * 1024 * 1024 || request.Title is null || request.Title.Length > 512 ||
                !Guid.TryParse(request.RequestId, out _))
                throw new ArgumentException("Oynatıcı altyazısı geçersiz.");
            return;
        }
        if (request.SubtitleBytes != 0) throw new ArgumentException("Beklenmeyen altyazı boyutu.");
        if (request.Action == "offer-image")
        {
            if (request.Url is not ("blob:" or "data:") || !BrowserImage.IsMime(request.Mime) ||
                request.ImageLength is <= 0 or > BrowserImage.MaxBytes ||
                !Guid.TryParse(request.RequestId, out _) || request.SourcePage != "" || request.Cookie != "")
                throw new ArgumentException("Tarayıcı görseli geçersiz.");
            return;
        }
        if (request.ImageLength != 0) throw new ArgumentException("Beklenmeyen görsel uzunluğu.");
        if (request.Action is "ping" or "show") return;
        if (request.Action is "inspect-youtube" or "download-youtube" or "inspect-stream" or "download-stream") {
            bool stream = request.Action is "inspect-stream" or "download-stream";
            if (stream ? !YoutubeTools.IsManifest(request.Url, request.Mime) : !YoutubeTools.IsVideoPage(request.Url))
                throw new ArgumentException("Geçerli bir YouTube video sayfası veya HLS/DASH manifesti gerekiyor.");
            if (stream && (request.Cookie != "" || request.SourcePage != "" && !TryFileUri(request.SourcePage, out _)))
                throw new ArgumentException("Yayın sayfası geçersiz.");
            bool validQuality = YoutubeTools.IsSourceAudio(request.Container)
                ? request.Action == "download-youtube" && YoutubeTools.IsMusicPage(request.Url) &&
                  YoutubeTools.ValidSourceAudio(request.Height, request.Container, request.AudioBitrate, request.VideoId, request.AudioId)
                : (standalone ? request.Height is >= 0 and <= 8640 :
                      YoutubeTools.IsOutputSelection(request.Height, request.Container, request.AudioBitrate, allowSourceQuality: stream)) &&
                  YoutubeTools.ValidTracks(request.VideoId, request.AudioId, request.AudioBitrate);
            if (request.Action is "download-youtube" or "download-stream" &&
                (!validQuality ||
                 (stream && (request.VideoId.Length == 0 && !hlsSelection && !localSelection || request.AudioBitrate != 0)) ||
                 !Guid.TryParse(request.RequestId,out _) || request.Title is null || request.Title.Length>512))
                throw new ArgumentException("Medya kalite seçimi geçersiz.");
            return;
        }
        if (request.Action == "offer-batch")
        {
            if (request.Links is not { Length: > 0 and <= 100 } ||
                request.Links.Any(link => !TryFileUri(link, out _)) ||
                request.Links.Sum(link => link.Length) > 24000 ||
                request.Cookie != "" || request.SourcePage is null || request.SourcePage.Length > 8192 ||
                !Guid.TryParse(request.RequestId, out _))
                throw new ArgumentException("Toplu dosya aktarımı geçersiz veya liste çok uzun.");
            return;
        }
        if (request.Action is "offer-file" or "refresh-file")
        {
            if (!TryFileUri(request.Url, out var target) || request.FileName is null || request.FileName.Length > 512 ||
                request.Cookie is null || request.Cookie.Length > 8192 || request.SourcePage is null ||
                request.SourcePage.Length > 8192 || !Guid.TryParse(request.RequestId, out _))
                throw new ArgumentException("Dosya aktarım isteği geçersiz.");
            if (request.Cookie.Length > 0 &&
                (target!.Scheme != "https" || !TryFileUri(request.SourcePage, out var page) ||
                 target.GetLeftPart(UriPartial.Authority) != page!.GetLeftPart(UriPartial.Authority) ||
                 request.Cookie.Any(c => c < ' ' || c > '~')))
                throw new ArgumentException("Tarayıcı oturumu yalnızca aynı HTTPS sitesi için kullanılabilir.");
            return;
        }
        if (request.Action != "download") throw new ArgumentException("Bilinmeyen istek.");
        if (request.Url is not { Length: > 0 and <= 8192 } || !Uri.TryCreate(request.Url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != "http" && uri.Scheme != "https") || uri.UserInfo.Length > 0 || string.IsNullOrWhiteSpace(uri.Host))
            throw new ArgumentException("Yalnızca geçerli HTTP/HTTPS video bağlantıları gönderilebilir.");
        if (request.Title is null || request.Title.Length > 512 || !Guid.TryParse(request.RequestId, out _))
            throw new ArgumentException("Video isteği geçersiz.");
        if (request.Mime is not ("video/mp4" or "video/webm" or "video/ogg" or "video/x-matroska"))
            throw new ArgumentException("Bu video biçimi henüz desteklenmiyor.");
        string ext = Path.GetExtension(uri.AbsolutePath).ToLowerInvariant();
        if (ext is ".m3u8" or ".mpd" or ".m4s" or ".ts")
            throw new ArgumentException("Parçalı yayınlar bu sürümde desteklenmiyor.");
    }
    public static bool TryFileUri(string? value, out Uri? uri)
    {
        uri = null;
        return value is { Length: > 0 and <= 8192 } &&
            Uri.TryCreate(value, UriKind.Absolute, out uri) && uri.Scheme is "https" or "http" &&
            uri.UserInfo.Length == 0 && uri.Host.Length > 0;
    }
    public static async Task<T> ReadAsync<T>(Stream stream, CancellationToken token)
    {
        byte[] header = new byte[4]; await stream.ReadExactlyAsync(header, token);
        uint length = BinaryPrimitives.ReadUInt32LittleEndian(header);
        if (length == 0 || length > MaxMessage) throw new InvalidDataException("İleti boyutu geçersiz.");
        byte[] data = new byte[(int)length]; await stream.ReadExactlyAsync(data, token);
        return JsonSerializer.Deserialize<T>(data, Json) ?? throw new InvalidDataException("İleti boş.");
    }
    public static async Task WriteAsync<T>(Stream stream, T value, CancellationToken token)
    {
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(value, Json);
        if (data.Length > MaxMessage) throw new InvalidDataException("İleti çok büyük.");
        byte[] header = new byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(header, (uint)data.Length);
        await stream.WriteAsync(header, token); await stream.WriteAsync(data, token); await stream.FlushAsync(token);
    }
}


