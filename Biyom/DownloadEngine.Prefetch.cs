using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;

namespace Biyom;

public sealed partial class DownloadEngine
{
    internal const int PrefetchLimit = 4 * 1024 * 1024;

    internal sealed record PrefetchedFile(byte[] Prefix, TransferState State, string? SuggestedName);

    internal DownloadPreparation<PrefetchedFile> BeginHttpPreparation(DownloadJob job)
    {
        return new DownloadPreparation<PrefetchedFile>(token => PrefetchHttpAsync(job, token),
            DateTimeOffset.UtcNow.AddMinutes(1).ToUnixTimeMilliseconds());
    }

    private async Task<PrefetchedFile?> PrefetchHttpAsync(DownloadJob job, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            var input = deadline.Token;
            using var response = await RequestAsync(job.Url, 0, PrefetchLimit - 1, null, input, job: job);
            if (response.StatusCode != HttpStatusCode.PartialContent ||
                response.Content.Headers.ContentRange?.Length is not long total || total <= 0 ||
                total > (long)PrefetchLimit * 4096 ||
                StrongTag(response.Headers.ETag?.ToString()) is not { } tag ||
                response.RequestMessage?.RequestUri is not { } effective)
                return null;

            string key = UrlKey(effective.AbsoluteUri);
            int bytes = (int)Math.Min(total, PrefetchLimit);
            if (!ValidRange(response, 0, bytes - 1, total, tag, key, requireTag: true)) return null;
            CheckContent(response, job);
            var data = new byte[bytes];
            using var buffer = new MemoryStream(data);
            await CopyResponseAsync(response, buffer, bytes, input, job, (_, _) => { });
            foreach (var digest in ReadContentDigests(response))
            {
                byte[] hash = digest.Algorithm == "sha-256" ? SHA256.HashData(data) : SHA512.HashData(data);
                if (Convert.ToBase64String(hash) != digest.Value) return null;
            }
            return new(data,
                new TransferState(UrlKey(job.Url), key, tag, total, bytes,
                    Digests: ReadDigests(response, full: false), Prefetched: true),
                SuggestedName(response));
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or OperationCanceledException)
        {
            // Prefetch is optional. The approved transfer applies normal network and retry handling.
            return null;
        }
        finally { ForgetLimits(job); }
    }

    private async Task<bool> UsePrefetchedFileAsync(DownloadJob job, CancellationToken token, Action? checkpoint)
    {
        using var preparation = job.HttpPreparation;
        job.HttpPreparation = null;
        if (preparation is null || await preparation.TakeAsync(token) is not { } seed) return false;
        var state = seed.State;
        long total = state.Total!.Value;
        if (state.SourceKey != UrlKey(job.Url) || !DownloadStorage.HasSpace(job.Folder, total) ||
            File.Exists(job.PartPath) || File.Exists(DownloadStorage.StatePath(job)))
            return false;

        token.ThrowIfCancellationRequested();
        bool complete = seed.Prefix.Length == total;
        bool parallel = !complete && total >= ParallelThreshold &&
            seed.Prefix.Length == CheckpointBlockSize(total) &&
            limits.WorkerCapacity(job, HostKey(new Uri(job.Url)), includeLearnedLimit: false) > 1;
        try
        {
            if (parallel)
            {
                long blockSize = CheckpointBlockSize(total);
                state = state with { ChunkSize = blockSize, Committed = 0, Positioned = true };
                using var target = new PositionedDownload(job, checked((int)((total - 1) / blockSize + 1)));
                await target.WriteAsync(seed.Prefix, 0, token);
                target.Commit(0, SHA256.HashData(seed.Prefix));
            }
            else
            {
                await using var target = new FileStream(job.PartPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read,
                    BufferSize, FileOptions.Asynchronous);
                await target.WriteAsync(seed.Prefix, token);
                target.Flush(true);
            }
            SaveTransfer(job, state);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            DownloadStorage.RemoveParts(job);
            token.ThrowIfCancellationRequested();
            return false;
        }

        if (job.UseServerName && seed.SuggestedName is { } name) job.FileName = name;
        if (!complete) return false;
        try { await VerifyAndPublishAsync(job, state, token, checkpoint); }
        catch (ChecksumMismatch)
        {
            job.IsProcessing = false;
            job.TransferStage = "";
            return false;
        }
        return true;
    }
}
