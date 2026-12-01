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

    private static void ApplySuggestedName(DownloadJob job, HttpResponseMessage response)
    {
        if (job.UseServerName && SuggestedName(response) is { } name)
            job.FileName = name;
    }

    internal async Task<string?> GetSuggestedNameAsync(string url, string cookie, CancellationToken token)
    {
        using var response = await RequestAsync(url, null, null, null, token, cookie, HttpMethod.Head);
        return response.IsSuccessStatusCode ? SuggestedName(response) : null;
    }

    internal sealed record Replacement(bool PreservesProgress, string Url, string Cookie,
        TransferState? State, bool CanPreserve, string PreviousKey);

    internal async Task<Replacement> InspectReplacementAsync(DownloadJob job, string url, string cookie, CancellationToken token)
    {
        using var response = await InspectNewAddressAsync(url, cookie, token);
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
        string responseKey = UrlKey(response.RequestMessage!.RequestUri!.AbsoluteUri);
        var digests = ReadDigests(response, full);
        long progress = RestoreProgress(job);
        bool sameByDigest = state?.Digests?.Intersect(digests).Any() == true &&
            !state.Digests.Any(old => digests.Any(current => old.Algorithm == current.Algorithm && old != current));
        bool same = state is { Ready: false } && tag is not null && state.Total.HasValue && length == state.Total &&
            ((state.ResponseKey == responseKey && state.Tag == tag) || sameByDigest);
        var updated = same ? state! with { SourceKey = UrlKey(url), ResponseKey = responseKey, Tag = tag,
            Digests = CombineDigests(state!.Digests, digests) } : null;
        return new(same && progress > 0, url, cookie, updated, same || progress == 0, UrlKey(job.Url));
    }

    private async Task<HttpResponseMessage> InspectNewAddressAsync(string url, string cookie, CancellationToken token)
    {
        var response = await RequestAsync(url, null, null, null, token, cookie, HttpMethod.Head);
        if (response.StatusCode is not (HttpStatusCode.Forbidden or HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented))
            return response;
        response.Dispose();
        return await RequestAsync(url, 0, 0, null, token, cookie);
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
        job.Referer = "";
        job.NeedsSession = replacement.Cookie.Length > 0;
        job.ETag = replacement.State?.Tag;
        job.Status = "Duraklatıldı";
        job.Error = "";
        job.Refresh();
    }
}

