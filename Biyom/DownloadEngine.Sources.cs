using System.IO;
using System.Net;
using System.Net.Http;

namespace Biyom;

public sealed partial class DownloadEngine
{
    internal static string? SuggestedName(HttpResponseMessage response)
    {
        var disposition = response.Content.Headers.ContentDisposition;
        var name = disposition?.FileNameStar ?? disposition?.FileName;
        return string.IsNullOrWhiteSpace(name) ? null : SafeName(name.Trim('"'));
    }

    private static readonly Dictionary<string, string> ImageMimeExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["image/png"] = ".png", ["image/apng"] = ".apng", ["image/jpeg"] = ".jpg", ["image/gif"] = ".gif",
        ["image/webp"] = ".webp", ["image/avif"] = ".avif", ["image/svg+xml"] = ".svg", ["image/bmp"] = ".bmp",
        ["image/x-ms-bmp"] = ".bmp", ["image/tiff"] = ".tiff", ["image/x-icon"] = ".ico", ["image/vnd.microsoft.icon"] = ".ico",
        ["image/heif"] = ".heif", ["image/heic"] = ".heic", ["image/heif-sequence"] = ".heifs", ["image/heic-sequence"] = ".heics",
        ["image/jxl"] = ".jxl", ["image/jp2"] = ".jp2", ["image/jpx"] = ".jpx", ["image/jpm"] = ".jpm",
        ["image/x-xbitmap"] = ".xbm", ["image/x-xpixmap"] = ".xpm", ["image/x-portable-anymap"] = ".pnm",
        ["image/x-portable-bitmap"] = ".pbm", ["image/x-portable-graymap"] = ".pgm", ["image/x-portable-pixmap"] = ".ppm",
        ["image/vnd.adobe.photoshop"] = ".psd", ["image/x-canon-cr2"] = ".cr2", ["image/x-adobe-dng"] = ".dng",
        ["image/x-tga"] = ".tga", ["image/x-exr"] = ".exr", ["image/x-icns"] = ".icns", ["image/ktx"] = ".ktx",
        ["image/ktx2"] = ".ktx2", ["application/dicom"] = ".dcm", ["application/postscript"] = ".eps"
    };

    internal static string BrowserImageExtension(string mime) => ImageMimeExtensions.GetValueOrDefault(mime, "");

    private static Uri? ImageReferer(string pageUrl, Uri target)
    {
        if (!Uri.TryCreate(pageUrl, UriKind.Absolute, out var page) || page.Scheme is not ("http" or "https") ||
            page.UserInfo.Length != 0 || page.Scheme == "https" && target.Scheme == "http") return null;
        var origin = page.GetLeftPart(UriPartial.Authority);
        return new Uri(origin == target.GetLeftPart(UriPartial.Authority) ? page.GetLeftPart(UriPartial.Query) : origin + "/");
    }

    private static string ImageUrlName(HttpResponseMessage response) =>
        SafeName(Uri.UnescapeDataString(response.RequestMessage?.RequestUri?.Segments.LastOrDefault() ?? "gorsel"));

    private static bool IsImageResponse(HttpResponseMessage response)
    {
        string type = response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant() ?? "";
        if (type.StartsWith("image/", StringComparison.Ordinal) || ImageMimeExtensions.ContainsKey(type)) return true;
        return type is "" or "application/octet-stream" or "binary/octet-stream" &&
            (DownloadPreferences.IsImageName(SuggestedName(response) ?? "") || DownloadPreferences.IsImageName(ImageUrlName(response)));
    }

    private static string SuggestedImageName(HttpResponseMessage response)
    {
        string name = SuggestedName(response) ?? ImageUrlName(response);
        if (DownloadPreferences.IsImageName(name)) return name;
        var type = response.Content.Headers.ContentType?.MediaType;
        return type is not null && ImageMimeExtensions.TryGetValue(type, out var extension) ?
            SafeName(Path.ChangeExtension(name, extension)) : name;
    }

    private static void ApplySuggestedName(DownloadJob job, HttpResponseMessage response)
    {
        if (job.UseServerName && (job.ImageOnly ? SuggestedImageName(response) : SuggestedName(response)) is { } name)
            job.FileName = name;
    }

    internal async Task<string?> GetSuggestedNameAsync(string url, string cookie, CancellationToken token, bool image = false, string sourcePage = "")
    {
        Func<Uri, Uri?>? referer = image ? target => ImageReferer(sourcePage, target) : null;
        using var response = await RequestAsync(url, null, null, null, token, cookie, HttpMethod.Head, streamReferer: referer);
        if (!image) return response.IsSuccessStatusCode ? SuggestedName(response) : null;
        if (response.IsSuccessStatusCode && IsImageResponse(response)) return SuggestedImageName(response);
        response.Dispose();
        using var sample = await RequestAsync(url, 0, 0, null, token, cookie, streamReferer: referer);
        return sample.IsSuccessStatusCode && IsImageResponse(sample) ? SuggestedImageName(sample) : null;
    }

    internal sealed record Replacement(bool PreservesProgress, string Url, string Cookie, string Referer,
        TransferState? State, bool CanPreserve, string PreviousKey);

    internal async Task<Replacement> InspectReplacementAsync(DownloadJob job, string url, string cookie, CancellationToken token, string referer = "")
    {
        var requested = new Uri(url);
        var page = Uri.TryCreate(referer, UriKind.Absolute, out var origin) &&
            origin.Scheme is "http" or "https" && origin.UserInfo.Length == 0 && origin.Fragment.Length == 0 &&
            (requested.Scheme == "https" || origin.Scheme == "http") ? origin : null;
        Uri? FirstRequestReferer(Uri target) => target.AbsoluteUri == requested.AbsoluteUri ? page : null;
        using var response = await InspectNewAddressAsync(url, cookie, token, FirstRequestReferer);
        EnsureSuccess(response);
        if (response.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.PartialContent))
            throw new IOException("Yeni adres indirilebilir bir dosya döndürmedi.");
        CheckContent(response, job);
        var state = LoadTransfer(job);
        bool full = response.StatusCode == HttpStatusCode.OK;
        var range = response.Content.Headers.ContentRange;
        if (!full && (range?.Unit != "bytes" || range.From != 0 || range.To != 0 || range.Length is not > 0))
            throw new IOException("Yeni bağlantı geçerli bir byte aralığı döndürmedi.");
        long? length = full ? response.Content.Headers.ContentLength : range!.Length;
        string? tag = StrongTag(response.Headers.ETag?.ToString());
        string effectiveAddress = response.RequestMessage!.RequestUri!.AbsoluteUri;
        string responseKey = UrlKey(effectiveAddress);
        var digests = ReadDigests(response, full);
        response.Dispose();
        long progress = RestoreProgress(job);
        bool digestConflict = state?.Digests?.Any(old => digests.Any(current => old.Algorithm == current.Algorithm && old != current)) == true;
        bool sameByDigest = state?.Digests?.Intersect(digests).Any() == true;
        bool same = false;
        if (state is { Ready: false } && tag is not null && state.Total is long total && length == total)
        {
            same = !digestConflict && ((state.ResponseKey == responseKey && state.Tag == tag) || sameByDigest);
            // A refreshed signed URL can select the same direct resource with a different query.
            if (!same && progress > 0 && state.Tag == tag && state.ResponseKey == UrlKey(new Uri(job.Url).AbsoluteUri) &&
                SameResourcePath(job.Url, effectiveAddress) &&
                !digestConflict)
            {
                same = await VerifySavedSamplesAsync(job, state, url, cookie, responseKey, FirstRequestReferer, token);
            }
        }
        var updated = same ? state! with { SourceKey = UrlKey(url), ResponseKey = responseKey, Tag = tag,
            Digests = CombineDigests(state!.Digests, digests) } : null;
        return new(same && progress > 0, url, cookie, page?.AbsoluteUri ?? "", updated, same || progress == 0, UrlKey(job.Url));
    }

    internal static bool SameResourcePath(string previous, string next) =>
        Uri.TryCreate(previous, UriKind.Absolute, out var left) && Uri.TryCreate(next, UriKind.Absolute, out var right) &&
        left.GetLeftPart(UriPartial.Path) == right.GetLeftPart(UriPartial.Path);

    private async Task<bool> VerifySavedSamplesAsync(DownloadJob job, TransferState state, string url, string cookie,
        string responseKey, Func<Uri, Uri?> referer, CancellationToken token)
    {
        if (state.ChunkSize <= 0)
            return await MatchesAsync(job.PartPath, 0, 0, state.Committed) &&
                (state.Committed <= BufferSize || await MatchesAsync(job.PartPath, 0, state.Committed - BufferSize, BufferSize));

        var parts = job.Parts;
        int first = Array.FindIndex(parts, part => part.Received > 0);
        int last = Array.FindLastIndex(parts, part => part.Received > 0);
        if (first < 0 || !await MatchesBlockAsync(first, 0)) return false;

        long tailOffset = Math.Max(0, parts[last].Received - BufferSize);
        return (first == last && tailOffset == 0) || await MatchesBlockAsync(last, tailOffset);

        Task<bool> MatchesBlockAsync(int index, long offset)
        {
            var block = parts[index];
            return state.Positioned
                ? MatchesAsync(job.PartPath, 0, block.Start + offset, block.Received - offset)
                : MatchesAsync(DownloadStorage.ChunkPath(job, index), block.Start, offset, block.Received - offset);
        }

        async Task<bool> MatchesAsync(string path, long rangeStart, long fileOffset, long available)
        {
            int count = (int)Math.Min(BufferSize, available);
            if (count <= 0) return false;
            long start = rangeStart + fileOffset;
            long end = start + count - 1;
            using var sample = await RequestAsync(url, start, end, state.Tag, token, cookie, streamReferer: referer);
            if (!ValidRange(sample, start, end, state.Total!.Value, state.Tag!, responseKey, requireTag: true))
            {
                EnsureSuccess(sample);
                return false;
            }
            CheckContent(sample, job);
            using var remote = new MemoryStream(count);
            await CopyResponseAsync(sample, remote, count, token, null, (_, _) => { });
            await using var local = File.OpenRead(path);
            local.Position = fileOffset;
            byte[] data = new byte[count];
            await local.ReadExactlyAsync(data, token);
            return remote.GetBuffer().AsSpan(0, count).SequenceEqual(data);
        }
    }

    private async Task<HttpResponseMessage> InspectNewAddressAsync(string url, string cookie, CancellationToken token, Func<Uri, Uri?> referer)
    {
        var response = await RequestAsync(url, null, null, null, token, cookie, HttpMethod.Head, streamReferer: referer);
        if (response.StatusCode is not (HttpStatusCode.Forbidden or HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented))
            return response;
        response.Dispose();
        return await RequestAsync(url, 0, 0, null, token, cookie, streamReferer: referer);
    }
    internal static void ApplyReplacement(DownloadJob job, Replacement replacement)
    {
        if (UrlKey(job.Url) != replacement.PreviousKey) throw new IOException("İndirme adresi değişti. Yeniden deneyin.");
        if (replacement.State is { } state) SaveTransfer(job, state);
        else
        {
            DownloadStorage.RemoveParts(job);
            job.Received = 0;
            job.Total = null;
        }
        job.Url = replacement.Url;
        job.Cookie = replacement.Cookie;
        job.Referer = replacement.Referer;
        job.NeedsSession = replacement.Cookie.Length > 0;
        job.ETag = replacement.State?.Tag;
        job.Status = "Duraklatıldı";
        job.Error = "";
        job.Refresh();
    }
}

