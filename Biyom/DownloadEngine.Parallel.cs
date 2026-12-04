using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace Biyom;

public sealed partial class DownloadEngine
{
    private const long RetryRangeLimit = 32L * 1024 * 1024;
    private const int RangeRetryCount = 2;
    private static long CheckpointBlockSize(long total) => Math.Max(4L * 1024 * 1024, (total - 1) / 4096 + 1);
    private sealed class ParallelRange(int first, int end)
    {
        internal int First { get; private set; } = first;
        internal int RequestedEnd { get; private set; } = end;
        internal int End { get; set; } = end;
        internal int NextBlock { get; set; } = first;
        internal bool CanSplit { get; set; }

        internal void RestartAt(int first)
        {
            First = first;
            NextBlock = first;
            RequestedEnd = End;
            CanSplit = false;
        }
    }

    private async Task DownloadParallelAsync(DownloadJob job, TransferState state, TransferProgress progress,
        int? retryConnections, CancellationToken token, Action? checkpoint)
    {
        long total = state.Total!.Value;
        long chunkSize = state.ChunkSize;
        int count = checked((int)((total - 1) / chunkSize + 1));
        var parts = Enumerable.Range(0, count).Select(index =>
            new DownloadPart(index * chunkSize, Math.Min(total - 1, (index + 1L) * chunkSize - 1), 0, "Bekliyor")).ToArray();
        job.Parts = parts;
        using var positioned = state.Positioned ? new PositionedDownload(job, count) : null;
        if (positioned is null)
        {
            string folder = DownloadStorage.ChunkFolder(job);
            Directory.CreateDirectory(folder);
            DownloadStorage.EnsureRegularDirectory(folder);
            // An interrupted legacy assembly can be rebuilt from the durable chunks.
            File.Delete(job.PartPath);
        }
        long remaining = total;
        int missing = 0;
        var gaps = new List<(int First, int End)>();
        var pending = new PriorityQueue<(int First, int End), int>();
        int firstMissing = -1;
        long Offset(int index) => Math.Min(total, index * chunkSize);
        long Length(int index) => Math.Min(chunkSize, total - index * chunkSize);

        for (int index = 0; index <= count; index++)
        {
            if (index < count)
            {
                bool valid = positioned is null
                    ? await ValidStoredChunkAsync(DownloadStorage.ChunkPath(job, index), Length(index), token)
                    : await positioned.IsValidBlockAsync(index, Offset(index), Length(index), token);
                if (!valid)
                {
                    missing++;
                    if (firstMissing < 0) firstMissing = index;
                    continue;
                }
                remaining -= Length(index);
                parts[index] = parts[index] with { Received = Length(index), Status = "Hazır" };
            }
            if (firstMissing >= 0)
            {
                gaps.Add((firstMissing, index));
                firstMissing = -1;
            }
        }

        long requiredSpace = positioned is null ? checked(remaining + total) :
            Math.Max(0, total - (DownloadStorage.AllocatedBytes(job.PartPath) ?? total - remaining));
        DownloadStorage.RequireSpace(job.Folder, requiredSpace);
        SaveTransfer(job, state);
        job.ETag = state.Tag;
        progress.Begin(total - remaining, total);
        checkpoint?.Invoke();

        var sourceUri = new Uri(job.Url);
        string initialHost = HostKey(sourceUri);
        string responseHost = initialHost;
        // A previously validated direct transfer can request its missing blocks immediately.
        // Each response still has to pass the full byte range and validator checks.
        bool canResumeDirectly = missing < count && state.ResponseKey == UrlKey(sourceUri.AbsoluteUri);
        if (missing > 0 && !canResumeDirectly)
        {
            try
            {
                using var probe = await RequestAsync(job.Url, 0, 0, state.Tag, token, job.Cookie, job: job);
                EnsurePartialResponse(probe, state, 0, 0);
                CheckContent(probe, job);
                responseHost = HostKey(probe.RequestMessage!.RequestUri!);
                await CopyResponseAsync(probe, Stream.Null, 1, token, job, (_, _) => { });
                state = state with { Digests = CombineDigests(state.Digests, ReadDigests(probe, full: false)) };
                SaveTransfer(job, state);
            }
            catch (TemporaryFailure failure)
            {
                failure.DuringRangeProbe = true;
                throw;
            }
        }

        if (missing > 0)
        {
            job.ResumeSupported = true;
            job.Refresh();
        }
        using var group = CancellationTokenSource.CreateLinkedTokenSource(token);
        var gate = new object();
        var failures = new List<Exception>();
        var active = new List<ParallelRange>();
        TaskCompletionSource scheduleChanged = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int workerLimit = retryConnections ?? NetworkSettings.MaxConnections;
        // Plan for the configured limit so an active retry can use newly opened slots.
        int capacity = Math.Min(workerLimit, limits.WorkerCapacity(job, responseHost, includeLearnedLimit: false));
        // Split the remaining work into long requests sized for the available connection limit.
        // The smaller durable disk checkpoints are independent of the HTTP request size.
        int rangeCount = Math.Min(capacity, (missing + 1) / 2);
        int balancedSize = rangeCount == 0 ? 0 : (missing + rangeCount - 1) / rangeCount;
        int maxRetryBlocks = retryConnections.HasValue ? (int)Math.Max(1, RetryRangeLimit / chunkSize) : int.MaxValue;
        int blocksPerRange = Math.Min(balancedSize, maxRetryBlocks);
        if (gaps.Count == 1 && balancedSize <= maxRetryBlocks)
        {
            int first = gaps[0].First;
            int blocks = Math.DivRem(missing, rangeCount, out int extra);
            for (int index = 0; index < rangeCount; index++)
            {
                int length = blocks + (index < extra ? 1 : 0);
                pending.Enqueue((first, first + length), -length);
                first += length;
            }
        }
        else
        {
            foreach (var (first, end) in gaps) pending.Enqueue((first, end), first - end);
        }
        int minimumDonorTail = Math.Max(2, (blocksPerRange + 3) / 4);
        int splitsLeft = retryConnections.HasValue ? 0 : Math.Min(8, rangeCount / 2);
        int workers = Math.Min(workerLimit, missing);
        await Task.WhenAll(Enumerable.Range(0, workers).Select(_ => WorkAsync()));
        if (token.IsCancellationRequested || failures.Count > 0)
        {
            long durableBytes = 0;
            for (int index = 0; index < parts.Length; index++)
            {
                if (parts[index].Status == "Hazır") durableBytes += parts[index].Received;
                else parts[index] = parts[index] with { Received = 0, Status = "Bekliyor" };
            }
            job.Received = durableBytes;
        }
        token.ThrowIfCancellationRequested();
        if (failures.Count > 0)
        {
            // A rejected range invalidates the plan even if another worker saw a network error.
            var failure = failures.Find(error => error is RangeRejected) ??
                failures.Find(error => error is not TemporaryFailure) ??
                failures.OfType<TemporaryFailure>().OrderByDescending(error => error.RetryAfter).First();
            if (failure is TemporaryFailure transient) transient.RangeCapacity = capacity;
            ExceptionDispatchInfo.Capture(failure).Throw();
        }

        if (parts.Any(part => part.Status != "Hazır"))
            throw new IOException("Bir veya daha fazla parça doğrulanamadı. Dosya tamamlanmadı.");

        if (positioned is null)
        {
            DownloadStorage.RequireSpace(job.Folder, total);
            job.StopSpeedMeasurement();
            job.TransferStage = "Parçalar birleştiriliyor";
            job.IsProcessing = true;
            job.Refresh();
            await using var target = new FileStream(job.PartPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                BufferSize, FileOptions.Asynchronous);
            for (int index = 0; index < count; index++)
            {
                await using var part = File.OpenRead(DownloadStorage.ChunkPath(job, index));
                if (part.Length != Length(index))
                    throw new IOException("Parça boyutu doğrulanamadı. Dosya tamamlanmadı.");
                await part.CopyToAsync(target, BufferSize, token);
            }
            target.Flush(true);
        }
        else
        {
            positioned.Finish(total);
            positioned.Dispose();
        }
        await VerifyAndPublishAsync(job, state with { Committed = total }, token, checkpoint);

        void SignalScheduleChanged()
        {
            var previous = scheduleChanged;
            scheduleChanged = new(TaskCreationOptions.RunContinuationsAsynchronously);
            previous.TrySetResult();
        }

        ParallelRange? TakeRange()
        {
            if (pending.TryDequeue(out var interval, out _))
            {
                int end = Math.Min(interval.End, interval.First + blocksPerRange);
                if (end < interval.End) pending.Enqueue((end, interval.End), end - interval.End);
                return new ParallelRange(interval.First, end);
            }

            if (splitsLeft == 0) return null;
            ParallelRange? donor = null;
            // Keep a busy connection on small tails so moving a few blocks costs no extra request.
            int largestTail = minimumDonorTail - 1;
            foreach (var candidate in active)
            {
                int tail = candidate.End - candidate.NextBlock;
                if (!candidate.CanSplit || tail <= largestTail) continue;
                donor = candidate;
                largestTail = tail;
            }
            if (donor is null) return null;

            // The donor keeps its current block and stops reading at the new boundary.
            int pivot = donor.NextBlock + (largestTail + 1) / 2;
            var help = new ParallelRange(pivot, donor.End);
            donor.End = pivot;
            splitsLeft--;
            return help;
        }

        async Task WorkAsync()
        {
            try
            {
                while (!group.IsCancellationRequested)
                {
                    Task changed;
                    using (var lease = await limits.AcquireAsync(initialHost, job, group.Token))
                    {
                        ParallelRange? range;
                        lock (gate)
                        {
                            range = TakeRange();
                            changed = scheduleChanged.Task;
                            if (range is not null) active.Add(range);
                        }

                        if (range is not null)
                        {
                            bool received = false;
                            try
                            {
                                await ReceiveRangeWithRetryAsync(range, lease);
                                received = true;
                            }
                            finally
                            {
                                bool finished;
                                lock (gate)
                                {
                                    active.Remove(range);
                                    finished = received && active.Count == 0 && pending.Count == 0;
                                    SignalScheduleChanged();
                                }
                                if (finished) group.Cancel();
                            }
                            continue;
                        }
                    }
                    // A response may still be waiting for headers. Release the HTTP slot while waiting.
                    await changed.WaitAsync(group.Token);
                }
            }
            catch (OperationCanceledException) when (group.IsCancellationRequested) { }
            catch (Exception ex)
            {
                lock (gate) failures.Add(ex);
                group.Cancel();
            }
        }

        async Task ReceiveRangeWithRetryAsync(ParallelRange range, TransferLimits.Lease initialLease)
        {
            for (int attempt = 0; ; attempt++)
            {
                using (var lease = attempt == 0 ? initialLease : await limits.AcquireAsync(initialHost, job, group.Token))
                {
                    lock (gate)
                        parts[range.First] = parts[range.First] with { Status = "Bağlanıyor" };

                    try
                    {
                        await ReceiveRangeAsync(range, lease, allowSplit: attempt == 0);
                        return;
                    }
                    catch (TemporaryFailure failure) when (!group.IsCancellationRequested &&
                        failure.RetryAfter is null && !failure.IsServerOverload)
                    {
                        lock (gate)
                        {
                            int first = range.First;
                            while (first < range.End && parts[first].Status == "Hazır") first++;
                            if (first == range.End) return;

                            // Only the unfinished bytes of this range are discarded. The range stays
                            // reserved during the delay, so another worker cannot claim the same bytes.
                            for (int index = first; index < range.End; index++)
                            {
                                job.Received -= parts[index].Received;
                                parts[index] = parts[index] with { Received = 0, Status = "Bekliyor" };
                            }

                            if (attempt >= RangeRetryCount)
                            {
                                // Let the other ranges finish before retrying the download as a whole.
                                failures.Add(failure);
                                return;
                            }

                            range.RestartAt(first);
                            parts[first] = parts[first] with { Status = "Yeniden denenecek" };
                        }
                        job.Refresh();
                    }
                }

                await Task.Delay(TimeSpan.FromSeconds(1 << attempt), group.Token);
            }
        }

        async Task ReceiveRangeAsync(ParallelRange range, TransferLimits.Lease lease, bool allowSplit)
        {
            var rangeToken = group.Token;
            long start = Offset(range.First);
            long end = Offset(range.RequestedEnd) - 1;
            using var response = await RequestAsync(job.Url, start, end, state.Tag, rangeToken, job.Cookie, job: job,
                initialLease: lease);
            EnsurePartialResponse(response, state, start, end);
            CheckContent(response, job);

            // A digest for the whole response must be checked before exposing any of its blocks.
            // HTTP/1.x with an explicit length and no transfer coding has no trailer section.
            bool checkpointWhileReading = response.Version.Major == 1 && response.Content.Headers.ContentLength.HasValue &&
                response.Headers.TransferEncoding.Count == 0 && !response.Headers.Contains("Trailer") &&
                ReadContentDigests(response).Length == 0;
            SaveRepresentationDigests(response);
            string host = HostKey(response.RequestMessage!.RequestUri!);
            await using var source = await response.Content.ReadAsStreamAsync(rangeToken);
            using var sha256 = checkpointWhileReading ? null : IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using var sha512 = checkpointWhileReading ? null : IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
            var buffer = new byte[BufferSize];
            var staged = new List<(int Index, byte[] Hash)>();
            try
            {
                while (true)
                {
                    int index;
                    lock (gate)
                    {
                        if (range.NextBlock >= range.End) break;
                        index = range.NextBlock++;
                        if (index == range.First && checkpointWhileReading && allowSplit)
                        {
                            range.CanSplit = true;
                            SignalScheduleChanged();
                        }
                    }

                    string? temporary = positioned is null ? DownloadStorage.ChunkPath(job, index) + ".tmp" : null;
                    try
                    {
                        byte[] hash = await ReceiveBlockAsync(index, temporary);
                        staged.Add((index, hash));
                    }
                    catch
                    {
                        if (temporary is not null) File.Delete(temporary);
                        throw;
                    }

                    if (index + 1 == range.RequestedEnd)
                    {
                        if (await ReadResponseAsync(source, buffer.AsMemory(0, 1), rangeToken) != 0)
                            throw new IOException("Sunucu beklenenden fazla veri gönderdi.");
                        SaveRepresentationDigests(response);
                    }

                    if (checkpointWhileReading)
                    {
                        CommitBlock(index, staged[0].Hash);
                        staged.Clear();
                    }
                }

                if (!checkpointWhileReading)
                {
                    string contentSha256 = Convert.ToBase64String(sha256!.GetHashAndReset());
                    string contentSha512 = Convert.ToBase64String(sha512!.GetHashAndReset());
                    if (ReadContentDigests(response).Any(digest => digest.Value !=
                        (digest.Algorithm == "sha-256" ? contentSha256 : contentSha512)))
                        throw new ChecksumMismatch();
                    foreach (var (index, hash) in staged) CommitBlock(index, hash);
                }
            }
            finally
            {
                lock (gate) range.CanSplit = false;
                if (positioned is null)
                    foreach (var (index, _) in staged)
                        File.Delete(DownloadStorage.ChunkPath(job, index) + ".tmp");
            }

            async Task<byte[]> ReceiveBlockAsync(int index, string? path)
            {
                using var blockHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                if (path is not null) File.Delete(path); // Discard an unpublished legacy block.
                await using var target = path is null ? null : new FileStream(path, FileMode.CreateNew, FileAccess.Write,
                    FileShare.None, BufferSize, FileOptions.Asynchronous);
                long blockLength = Length(index);
                long bytesLeft = blockLength;
                while (bytesLeft > 0)
                {
                    int bytes = await ReadResponseAsync(source, buffer.AsMemory(0, (int)Math.Min(bytesLeft, buffer.Length)), rangeToken);
                    if (bytes == 0) throw new TemporaryFailure("Bağlantı dosya tamamlanmadan kapandı.", phase: FailurePhase.BodyEnded);
                    await limits.ThrottleAsync(host, job, bytes, rangeToken);
                    var data = buffer.AsMemory(0, bytes);
                    if (target is not null) await target.WriteAsync(data, rangeToken);
                    else await positioned!.WriteAsync(data, Offset(index) + blockLength - bytesLeft, rangeToken);
                    blockHash.AppendData(buffer, 0, bytes);
                    sha256?.AppendData(buffer, 0, bytes);
                    sha512?.AppendData(buffer, 0, bytes);
                    bytesLeft -= bytes;
                    lock (gate)
                    {
                        parts[index] = parts[index] with { Received = blockLength - bytesLeft, Status = "İndiriliyor" };
                        progress.Add(bytes);
                    }
                }
                target?.Flush(true);
                return blockHash.GetHashAndReset();
            }
        }

        void SaveRepresentationDigests(HttpResponseMessage response)
        {
            var digests = ReadDigests(response, full: false);
            if (digests.Length == 0) return;
            lock (gate)
            {
                var merged = CombineDigests(state.Digests, digests);
                if (merged.Length == state.Digests?.Length) return;
                var updated = state with { Digests = merged };
                SaveTransfer(job, updated);
                state = updated;
            }
        }

        void CommitBlock(int index, byte[] hash)
        {
            if (positioned is not null) positioned.Commit(index, hash);
            else
            {
                string piece = DownloadStorage.ChunkPath(job, index);
                // Publishing the checkpoint after the receipt leaves incomplete files out of resume.
                using (var receipt = File.Create(piece + ".hash"))
                {
                    receipt.Write(hash);
                    receipt.Flush(true);
                }
                File.Move(piece + ".tmp", piece, overwrite: true);
            }
            lock (gate)
                parts[index] = parts[index] with { Received = Length(index), Status = "Hazır" };
        }
    }

    private static async Task<bool> ValidStoredChunkAsync(string path, long length, CancellationToken token)
    {
        var piece = new FileInfo(path);
        var receipt = new FileInfo(path + ".hash");
        if (!piece.Exists || !receipt.Exists || piece.Length != length || receipt.Length != 32 ||
            ((piece.Attributes | receipt.Attributes) & FileAttributes.ReparsePoint) != 0)
            return false;
        var expected = Convert.ToBase64String(await File.ReadAllBytesAsync(receipt.FullName, token));
        return expected == await HashFileAsync(path, "sha-256", token);
    }

    private static void EnsurePartialResponse(HttpResponseMessage response, TransferState state, long start, long end)
    {
        if (response.StatusCode is HttpStatusCode.OK or HttpStatusCode.RequestedRangeNotSatisfiable or
            HttpStatusCode.Forbidden or HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented)
            throw new RangeRejected();
        EnsureSuccess(response);
        if (!ValidRange(response, start, end, state.Total!.Value, state.Tag!, state.ResponseKey, requireTag: true))
            throw new RangeRejected();
    }

    internal static long RestoreProgress(DownloadJob job)
    {
        var state = LoadTransfer(job);
        if (state?.ChunkSize > 0)
        {
            long received = 0;
            long total = state.Total!.Value;
            int count = (int)((total - 1) / state.ChunkSize + 1);
            var parts = new DownloadPart[count];
            var receipts = state.Positioned ? PositionedDownload.ReadReceipts(job, count) : [];
            var data = new FileInfo(job.PartPath);
            long presentLength = state.Positioned && data.Exists ? data.Length : 0;
            for (int index = 0; index < count; index++)
            {
                long start = index * state.ChunkSize;
                long length = Math.Min(state.ChunkSize, total - start);
                bool saved;
                if (state.Positioned)
                    saved = start + length <= presentLength && PositionedDownload.HasReceipt(receipts, index);
                else
                {
                    var part = new FileInfo(DownloadStorage.ChunkPath(job, index));
                    saved = part.Exists && part.Length == length && File.Exists(part.FullName + ".hash");
                }
                if (saved) received += length;
                parts[index] = new(start, start + length - 1, saved ? length : 0, saved ? "Kayıtlı" : "Bekliyor");
            }
            job.Parts = parts;
            return received;
        }
        long present = File.Exists(job.PartPath) ? new FileInfo(job.PartPath).Length : 0;
        if (state is not null) return Math.Min(present, state.Committed);
        return File.Exists(DownloadStorage.StatePath(job)) || File.Exists(DownloadStorage.BlockReceiptPath(job)) ? 0 : present;
    }

    private static TransferState? LoadTransfer(DownloadJob job)
    {
        string path = DownloadStorage.StatePath(job);
        if (!File.Exists(path)) return null;
        try
        {
            var state = JsonSerializer.Deserialize<TransferState>(File.ReadAllText(path));
            if (state is null || state.SourceKey != UrlKey(job.Url) || state.Committed < 0 || state.Total < state.Committed ||
                state.ResponseKey is not { Length: 44 } ||
                state.ChunkSize < 0 || state.Positioned && state.ChunkSize == 0 || (state.ChunkSize > 0 &&
                (state.Total is not (> 0 and <= long.MaxValue / 2) || (state.Total.Value - 1) / state.ChunkSize >= 4096 || StrongTag(state.Tag) is null)))
                return null;
            return state;
        }
        catch (JsonException) { return null; }
    }

    private static void SaveTransfer(DownloadJob job, TransferState state)
    {
        string path = DownloadStorage.StatePath(job);
        string temporary = path + ".tmp";
        using (var stream = File.Create(temporary))
        {
            JsonSerializer.Serialize(stream, state);
            stream.Flush(true);
        }
        File.Move(temporary, path, overwrite: true);
    }

    private static async Task PublishBrowserImageAsync(DownloadJob job, CancellationToken token, Action? checkpoint)
    {
        var saved = LoadTransfer(job);
        if (saved?.Ready == true && await TryPublishAsync(job, saved, token, checkpoint)) return;
        if (!File.Exists(job.PartPath)) throw new IOException("Tarayıcı görseli artık kullanılamıyor.");
        string key = UrlKey(job.Url);
        long size = job.BrowserImageLength;
        job.Total = job.Received = size;
        await VerifyAndPublishAsync(job, new TransferState(key, key, null, size, size), token, checkpoint);
    }

    private static async Task VerifyAndPublishAsync(DownloadJob job, TransferState state,
        CancellationToken token, Action? checkpoint)
    {
        job.StopSpeedMeasurement();
        job.TransferStage = "Dosya doğrulanıyor";
        job.IsProcessing = true;
        job.Refresh();
        if (new FileInfo(job.PartPath).Length != state.Total)
            throw new IOException("Dosya boyutu beklenen değerle eşleşmedi.");
        string hash;
        try
        {

            hash = await HashFileAsync(job.PartPath, "sha-256", token);
            var digests = state.Digests ?? [];
            if (digests.Any(digest => digest.Algorithm == "sha-256" && digest.Value != hash))
                throw new ChecksumMismatch();
            await VerifyDigestsAsync(job.PartPath, digests.Where(digest => digest.Algorithm != "sha-256").ToArray(), token);
        }
        catch (ChecksumMismatch)
        {
            DownloadStorage.RemoveParts(job);
            job.ETag = null;
            job.Received = 0;
            throw;
        }
        var ready = state with { Ready = true, PublishedHash = hash };
        await TryPublishAsync(job, ready, token, checkpoint, verified: true);
    }

    private static async Task<bool> TryPublishAsync(DownloadJob job, TransferState state,
        CancellationToken token, Action? checkpoint, bool verified = false)
    {
        if (!File.Exists(job.PartPath))
        {
            // Recover a move that completed before the main download list was saved.
            if (state.Destination is not { } previous || Path.GetDirectoryName(previous) != Path.GetFullPath(job.Folder).TrimEnd('\\', '/') ||
                !File.Exists(previous) || new FileInfo(previous).Length != state.Total ||
                await HashFileAsync(previous, "sha-256", token) != state.PublishedHash)
                return false;
            Complete(job, previous, checkpoint);
            return true;
        }
        if (!verified && (new FileInfo(job.PartPath).Length != state.Total ||
            await HashFileAsync(job.PartPath, "sha-256", token) != state.PublishedHash))
        {
            File.Delete(job.PartPath);
            return false;
        }

        string name = SafeName(job.FileName);
        for (int n = 0; ; n++)
        {
            token.ThrowIfCancellationRequested();
            string file = n == 0 ? name : $"{Path.GetFileNameWithoutExtension(name)} ({n}){Path.GetExtension(name)}";
            string destination = Path.GetFullPath(Path.Combine(job.Folder, file));
            if (File.Exists(destination) || Directory.Exists(destination)) continue;
            SaveTransfer(job, state with { Destination = destination });
            try { File.Move(job.PartPath, destination, overwrite: false); }
            catch (IOException) when (File.Exists(destination) || Directory.Exists(destination)) { continue; }
            Complete(job, destination, checkpoint);
            return true;
        }
    }

    private static void Complete(DownloadJob job, string destination, Action? checkpoint)
    {
        job.FinalPath = destination;
        job.FileName = Path.GetFileName(destination);
        job.Total = job.Received = new FileInfo(destination).Length;
        job.Status = "Tamamlandı";
        job.TransferStage = "";
        job.IsProcessing = false;
        job.StopSpeedMeasurement();
        job.Error = "";
        job.Refresh();
        checkpoint?.Invoke();
        // Keep the small publication receipt so an interrupted list save cannot cause a duplicate.
        DownloadStorage.TryCleanupCompleted(job);
    }

    private sealed class ChecksumMismatch : IOException
    {
        public ChecksumMismatch() : base("Dosyanın sağlama toplamı eşleşmedi. Dosya kaydedilmedi.") { }
    }

    private static FileDigest[] CombineDigests(FileDigest[]? first, FileDigest[] second) =>
        (first ?? []).Concat(second).Distinct().ToArray();

    private static FileDigest[] ReadDigests(HttpResponseMessage response, bool full) =>
        CombineDigests(ParseDigests(response, "Repr-Digest"),
            full ? CombineDigests(ReadContentDigests(response), ParseDigests(response, "Digest")) : []);

    private static FileDigest[] ReadContentDigests(HttpResponseMessage response) => ParseDigests(response, "Content-Digest");

    private static FileDigest[] ParseDigests(HttpResponseMessage response, string header)
    {
        var result = new List<FileDigest>();
        foreach (var headers in new[] { response.Headers as System.Net.Http.Headers.HttpHeaders,
            response.Content.Headers, response is LeasedResponse leased ? leased.Original.TrailingHeaders : response.TrailingHeaders })
        {
            if (!headers.TryGetValues(header, out var values)) continue;
            foreach (var entry in string.Join(",", values).Split(','))
            {
                var fields = entry.Split('=', 2, StringSplitOptions.TrimEntries);
                if (fields.Length != 2) continue;
                string algorithm = fields[0].ToLowerInvariant();
                int size = algorithm switch { "sha-256" => 32, "sha-512" => 64, _ => 0 };
                if (size == 0) continue;
                var bytes = new byte[size];
                if (!Convert.TryFromBase64String(fields[1].Trim(':', '"'), bytes, out int written) || written != size)
                    throw new IOException("Sunucu geçersiz bir sağlama toplamı gönderdi.");
                result.Add(new FileDigest(algorithm, Convert.ToBase64String(bytes)));
            }
        }
        return result.Distinct().ToArray();
    }

    private static async Task VerifyDigestsAsync(string path, FileDigest[]? digests, CancellationToken token)
    {
        if (digests is null) return;
        foreach (var group in digests.GroupBy(digest => digest.Algorithm))
        {
            string actual = await HashFileAsync(path, group.Key, token);
            if (group.Any(digest => digest.Value != actual)) throw new ChecksumMismatch();
        }
    }

    private static async Task<string> HashFileAsync(string path, string algorithm, CancellationToken token)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        byte[] hash = algorithm switch
        {
            "sha-256" => await SHA256.HashDataAsync(stream, token),
            "sha-512" => await SHA512.HashDataAsync(stream, token),
            _ => throw new IOException("Sağlama toplamı algoritması geçersiz.")
        };
        return Convert.ToBase64String(hash);
    }
}







