using Biyom.Bridge;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.RegularExpressions;

namespace Biyom;

internal static class YoutubeMp3Tags
{
    private const int CoverLimit = 24 * 1024 * 1024;
    private static readonly HttpClient Covers = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        Timeout = TimeSpan.FromSeconds(8),
        MaxResponseContentBufferSize = CoverLimit
    };

    internal static async Task<string> WriteAsync(string ffmpeg, DownloadJob job, string mp3, YoutubeMusicInfo source,
        CancellationToken token, HttpClient? client = null)
    {
        var panel = job.Music;
        string title = Prefer(panel?.Title, source.Title);
        string artist = Prefer(panel?.Artist, source.Artist);
        string album = Prefer(panel?.Album, source.Album);
        int year = panel?.Year is >= 1000 and <= 9999 ? panel.Year : source.Year;
        string work = Path.GetDirectoryName(mp3)!;
        string output = Path.Combine(work, "tagged.mp3");
        string coverPath = Path.Combine(work, "mp3-cover");
        Exception? artworkError = null;

        try
        {
            foreach (var uri in CoverSources(panel?.Artwork, source.Artwork))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    byte[] cover = await (client ?? Covers).GetByteArrayAsync(uri, token);
                    string format = PictureFormat(cover);
                    DownloadStorage.RequireSpace(job.Folder, checked(new FileInfo(mp3).Length + cover.Length));
                    await File.WriteAllBytesAsync(coverPath, cover, token);
                    await MuxAsync(format);
                    return output;
                }
                catch (OperationCanceledException ex) when (!token.IsCancellationRequested) { artworkError = ex; }
                catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or MediaToolFailure) { artworkError = ex; }
            }

            if (artworkError is not null) DownloadStorage.Log(job, artworkError, "mp3-artwork");
            if (title.Length == 0 && artist.Length == 0 && album.Length == 0 && year == 0) return mp3;
            await MuxAsync(null);
            return output;
        }
        finally
        {
            try { File.Delete(coverPath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { DownloadStorage.Log(job, ex, "mp3-artwork-cleanup"); }
        }

        async Task MuxAsync(string? format)
        {
            DownloadStorage.RequireSpace(job.Folder, new FileInfo(mp3).Length);
            File.Delete(output);
            var args = new List<string> { "-nostdin", "-hide_banner", "-loglevel", "error", "-xerror",
                "-abort_on", "empty_output+empty_output_stream", "-protocol_whitelist", "file", "-f", "mp3", "-i", mp3 };
            if (format is not null)
                args.AddRange(["-protocol_whitelist", "file", "-max_pixels", "33554432", "-f", format, "-i", coverPath]);
            args.AddRange(["-map_metadata", "-1", "-map", "0:a:0", "-c:a", "copy", "-id3v2_version", "3", "-write_id3v1", "0"]);
            AddTag("title", title);
            AddTag("artist", artist);
            AddTag("album", album);
            if (year is >= 1000 and <= 9999) AddTag("date", year.ToString(CultureInfo.InvariantCulture));
            // The picture input supplies a single still. An output frame limit can also cut the audio short.
            if (format is not null)
                args.AddRange(["-map", "1:v:0", "-c:v", format == "webp_pipe" ? "png" : "copy",
                    "-disposition:v:0", "attached_pic", "-metadata:s:v:0", "title=Album cover", "-metadata:s:v:0", "comment=Cover (front)"]);
            args.Add(output);
            await DownloadEngine.RemuxStreamAsync(ffmpeg, args, _ => { }, token, "MP3 etiketleri yazılamadı.");
            if (new FileInfo(output).Length == 0) throw new InvalidDataException("MP3 etiketleme çıktısı boş.");
            void AddTag(string key, string value)
            {
                if (value.Length > 0) args.AddRange(["-metadata", key + "=" + value]);
            }
        }

        static string Prefer(string? primary, string fallback) =>
            string.IsNullOrWhiteSpace(primary) ? fallback : primary.Replace("\0", "").Trim();
    }

    internal static IEnumerable<Uri> CoverSources(string? player, string? source)
    {
        Uri? fromPlayer = YoutubeTools.MusicArtworkUri(player);
        Uri? fromSource = YoutubeTools.MusicArtworkUri(source);
        // The Music player may have album art even when yt-dlp only finds video thumbnails.
        var ordered = fromPlayer?.Host == "i.ytimg.com" ? new[] { fromSource, fromPlayer } : new[] { fromPlayer, fromSource };
        return ordered.OfType<Uri>().SelectMany(Variants).Distinct();

        static IEnumerable<Uri> Variants(Uri uri)
        {
            if (uri.Host != "i.ytimg.com" && uri.Query.Length == 0 &&
                Regex.Match(uri.AbsolutePath, @"^([^=]+)=(?:w[0-9]+|h[0-9]+|s[0-9]+)(?:-[A-Za-z0-9]+)*\z") is { Success: true } size)
                yield return new Uri(uri.GetLeftPart(UriPartial.Authority) + size.Groups[1].Value + "=s0");
            yield return uri;
        }
    }

    private static string PictureFormat(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith(new byte[] { 0xff, 0xd8, 0xff })) return "jpeg_pipe";
        if (bytes.StartsWith(new byte[] { 0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a })) return "png_pipe";
        if (bytes.Length >= 12 && bytes.StartsWith("RIFF"u8) && bytes[8..].StartsWith("WEBP"u8)) return "webp_pipe";
        throw new InvalidDataException("Geçerli bir albüm kapağı alınamadı.");
    }
}
