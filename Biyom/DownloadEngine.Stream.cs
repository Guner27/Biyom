
using Biyom.Bridge;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace Biyom;

public sealed partial class DownloadEngine
{
    internal async Task RunStreamAsync(DownloadJob job, string toolsRoot, CancellationToken token, Action checkpoint)
    {
        job.TransferEngine = "Biyom";
        job.EstimatedTotal = null;
        if (job.Container is not ("mp4" or "mkv")) throw new ArgumentException("Medya çıktı biçimi geçersiz.");
        string ffmpeg = YoutubeTools.Tool(toolsRoot, "ffmpeg");
        string work = DownloadStorage.YoutubeFolder(job);
        Directory.CreateDirectory(work);
        DownloadStorage.EnsureRegularDirectory(work);
        job.TransferStage = "Kaynak bilgisi alınıyor";
        job.Error = "";
        job.Refresh();
        var plan = await StreamManifest.ResolveAsync(job.Url, job.StreamMime, job.StreamKey, job.VideoHeight, job.Container,
            job.HlsVideoPlaylist, job.HlsAudioPlaylist, FetchManifestAsync, token);

        // A changed manifest must never be assembled with pieces from an older version.
        var tracks = plan.Tracks.Select((track, index) =>
        {
            string layout = JsonSerializer.Serialize(track.Pieces);
            string prefix = $"track-{index}-{UrlKey(layout).Replace('/', '_').Replace('+', '-')}";
            var pieces = track.Pieces.Select((piece, n) =>
                new MediaPiece(n, piece, Path.Combine(work, $"{prefix}-{n:D5}." + (track.Hls && !track.Pieces[0].Initialization ? "ts" : "mp4")))).ToArray();
            return new MediaPieces(track, pieces);
        }).ToArray();
        job.MediaPartLanes = tracks.Select(track => new TransferPartLane(track.Track.Label, track.MapParts)).ToArray();
        var remaining = new Queue<(MediaPieces Track, MediaPiece Piece)>();
        int maxPieces = tracks.Max(track => track.Pieces.Length);
        for (int index = 0; index < maxPieces; index++)
            foreach (var track in tracks)
            {
                if (index >= track.Pieces.Length) continue;
                var piece = track.Pieces[index];
                var file = new FileInfo(piece.Path);
                if (file.Exists && (file.Attributes & FileAttributes.ReparsePoint) == 0 && file.Length > 0 &&
                    (!piece.Piece.Length.HasValue || file.Length == piece.Piece.Length))
                    track.Record(piece, file.Length);
                else remaining.Enqueue((track, piece));
            }

        job.Status = "İndiriliyor";
        job.TransferStage = "Medya indiriliyor";
        job.IsProcessing = false;
        job.Total = null;
        var gate = new object();
        var lastReport = Stopwatch.StartNew();
        Report();
        job.BeginSpeedMeasurement();
        checkpoint();
        using var group = CancellationTokenSource.CreateLinkedTokenSource(token);
        int capacity = Math.Min(8, limits.WorkerCapacity(job, HostKey(new Uri(job.Url))));
        var workers = Enumerable.Range(0, Math.Min(capacity, remaining.Count)).Select(_ => WorkerAsync()).ToArray();
        try { await Task.WhenAll(workers); }
        catch
        {
            token.ThrowIfCancellationRequested();
            var failure = workers.SelectMany(worker => worker.Exception?.InnerExceptions.AsEnumerable() ?? [])
                .FirstOrDefault();
            if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
            throw;
        }

        token.ThrowIfCancellationRequested();
        Report();
        job.StopSpeedMeasurement();
        job.IsProcessing = true;
        job.ProcessingPercent = null;
        job.TransferStage = "Akış parçaları hazırlanıyor";
        job.Refresh();
        string output = Path.Combine(work, "stream-output." + job.Container);
        File.Delete(output);
        for (int index = 0; index < tracks.Length; index++)
            if (!tracks[index].Track.Hls) File.Delete(Path.Combine(work, $"local-{index}.mp4"));
        long bytes = tracks.Sum(track => track.Bytes);
        // DASH inputs are assembled into one local fragmented MP4 per track before remuxing.
        long reserve = checked(bytes + tracks.Where(track => !track.Track.Hls).Sum(track => track.Bytes));
        DownloadStorage.RequireSpace(job.Folder, reserve);
        var inputs = new List<string>();
        for (int index = 0; index < tracks.Length; index++)
            inputs.Add(await PrepareStreamInputAsync(work, tracks[index], index, token));

        job.TransferStage = plan.RequiresAudio ? "Ses ve görüntü birleştiriliyor" : "Video biçimi hazırlanıyor";
        bool hasDuration = double.IsFinite(plan.DurationSeconds) && plan.DurationSeconds > 0;
        job.ProcessingPercent = hasDuration ? 0d : null;
        job.Refresh();
        var arguments = new List<string> { "-nostdin", "-hide_banner", "-loglevel", "error", "-xerror", "-abort_on", "empty_output",
            "-progress", "pipe:1", "-nostats" };
        foreach (string input in inputs)
            arguments.AddRange(["-protocol_whitelist", "file", "-i", input]);
        arguments.AddRange(plan.RequiresAudio ? ["-map", "0:v:0", "-map", "1:a:0"] : ["-map", "0:v:0", "-map", "0:a:0?"]);
        arguments.AddRange(["-c", "copy"]);
        if (job.Container == "mp4") arguments.AddRange(["-movflags", "+faststart"]);
        arguments.Add(output);
        await RemuxStreamAsync(ffmpeg, arguments, ReportMuxProgress, token);
        if (!File.Exists(output) || new FileInfo(output).Length == 0)
            throw new IOException("Beklenen medya dosyası bulunamadı veya boş.");

        token.ThrowIfCancellationRequested();
        YoutubeDownload.Publish(job, output, checkpoint);
        return;

        void ReportMuxProgress(long elapsedMicroseconds)
        {
            if (!hasDuration || token.IsCancellationRequested) return;
            double percent = Math.Clamp(elapsedMicroseconds / (plan.DurationSeconds * 10_000d), 0, 99.9);
            if (percent <= job.ProcessingPercent.GetValueOrDefault()) return;
            job.ProcessingPercent = percent;
            job.Refresh();
        }

        Task<HttpResponseMessage> FetchManifestAsync(Uri address, CancellationToken cancellation) =>
            RequestAsync(address.AbsoluteUri, null, null, null, cancellation, job: job, streamReferer: uri => StreamManifest.Referrer(job.SourcePage, uri));

        void Report()
        {
            job.UpdateMediaProgress(tracks.Select(track => track.Progress()).ToArray(),
                allTracksPresent: true, reportExactTotal: false);
            job.Refresh();
        }

        async Task WorkerAsync()
        {
            try
            {
                while (!group.IsCancellationRequested)
                {
                    (MediaPieces Track, MediaPiece Piece) item;
                    lock (gate)
                    {
                        if (!remaining.TryDequeue(out item)) break;
                        item.Track.SetPart(item.Piece, "İndiriliyor");
                    }
                    try { await DownloadMediaPieceAsync(job, item.Piece, group.Token); }
                    catch
                    {
                        lock (gate) item.Track.SetPart(item.Piece, "Bekliyor");
                        throw;
                    }
                    lock (gate)
                    {
                        item.Track.Record(item.Piece, new FileInfo(item.Piece.Path).Length);
                        if (lastReport.ElapsedMilliseconds >= 250)
                        {
                            Report();
                            lastReport.Restart();
                        }
                    }
                }
            }
            catch
            {
                await group.CancelAsync();
                throw;
            }
        }
    }

    private async Task DownloadMediaPieceAsync(DownloadJob job, MediaPiece entry, CancellationToken token)
    {
        var piece = entry.Piece;
        string partial = entry.Path + ".part";
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                File.Delete(partial);
                long? end = piece.Offset + piece.Length - 1;
                using var response = await RequestAsync(piece.Address.AbsoluteUri, piece.Offset, end, null, token,
                    job: job, streamReferer: uri => StreamManifest.Referrer(job.SourcePage, uri));
                EnsureSuccess(response);
                var headers = response.Content.Headers;
                var range = headers.ContentRange;
                if (piece.Offset.HasValue &&
                    (response.StatusCode != HttpStatusCode.PartialContent || range?.Unit != "bytes" ||
                        range.From != piece.Offset || range.To != end))
                    throw new IOException("Sunucu yayın parçası için istenen bayt aralığını döndürmedi.");
                if (!piece.Offset.HasValue && response.StatusCode != HttpStatusCode.OK)
                    throw new IOException("Sunucu yayın parçasının tamamını döndürmedi.");
                var type = headers.ContentType?.MediaType?.ToLowerInvariant();
                if (type is not null && (type.StartsWith("text/") || type.EndsWith("/json") || type.EndsWith("+json") ||
                    type.EndsWith("/xml") || type.EndsWith("+xml") || type.Contains("mpegurl") || type == StreamManifest.Dash) ||
                    headers.ContentEncoding.Any(value => !value.Equals("identity", StringComparison.OrdinalIgnoreCase)))
                    throw new IOException("Sunucu yayın parçası yerine beklenmeyen bir içerik döndürdü.");

                long? expected = piece.Length ?? headers.ContentLength;
                if (expected == 0 || piece.Length.HasValue && headers.ContentLength is { } length && length != expected)
                    throw new IOException("Yayın parçasının boyutu beklenen aralıkla eşleşmiyor.");
                long written = 0;
                await using (var target = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, useAsync: true))
                {
                    await CopyResponseAsync(response, target, expected, token, job, (_, count) => written += count);
                    if (written == 0) throw new TemporaryFailure("Yayının bir parçası boş alındı.");
                    target.Flush(true);
                }
                token.ThrowIfCancellationRequested();
                File.Move(partial, entry.Path, overwrite: true);
                return;
            }
            catch (Exception ex) when (attempt < 2 && IsTransferRetryable(ex))
            {
                TimeSpan wait = (ex as TemporaryFailure)?.RetryAfter ?? TimeSpan.FromSeconds(attempt + 1);
                await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(wait.TotalSeconds, 0.25, 60)), token);
            }
            finally { File.Delete(partial); }
        }

        static bool IsTransferRetryable(Exception ex) => ex is TemporaryFailure or HttpIOException or
            HttpRequestException { StatusCode: null };
    }

    private static async Task<string> PrepareStreamInputAsync(string work, MediaPieces track, int index, CancellationToken token)
    {
        if (track.Track.Hls)
        {
            string manifest = Path.Combine(work, $"local-{index}.m3u8");
            int longest = (int)Math.Ceiling(track.Pieces.Max(item => item.Piece.Seconds));
            var lines = new List<string> { "#EXTM3U", "#EXT-X-VERSION:7", $"#EXT-X-TARGETDURATION:{longest}", "#EXT-X-PLAYLIST-TYPE:VOD" };
            foreach (var entry in track.Pieces)
            {
                string name = Path.GetFileName(entry.Path);
                if (entry.Piece.Initialization) { lines.Add($"#EXT-X-MAP:URI=\"{name}\""); continue; }
                if (entry.Piece.Discontinuity) lines.Add("#EXT-X-DISCONTINUITY");
                lines.Add("#EXTINF:" + entry.Piece.Seconds.ToString("0.######", CultureInfo.InvariantCulture) + ",");
                lines.Add(name);
            }
            lines.Add("#EXT-X-ENDLIST");
            File.Delete(manifest);
            await File.WriteAllLinesAsync(manifest, lines, new UTF8Encoding(false), token);
            return manifest;
        }

        string input = Path.Combine(work, $"local-{index}.mp4");
        await using var destination = new FileStream(input, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, useAsync: true);
        foreach (var entry in track.Pieces)
        {
            await using var fragment = new FileStream(entry.Path, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, useAsync: true);
            await fragment.CopyToAsync(destination, token);
        }
        return input;
    }

    private static async Task RemuxStreamAsync(string ffmpeg, IEnumerable<string> arguments, Action<long> onProgress, CancellationToken token)
    {
        var start = new ProcessStartInfo(ffmpeg)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException("FFmpeg başlatılamadı.");
        using var cancellation = token.Register(() => { try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { } });
        var error = process.StandardError.ReadToEndAsync();
        while (await process.StandardOutput.ReadLineAsync() is { } line)
        {
            const string prefix = "out_time_us=";
            if (line.StartsWith(prefix, StringComparison.Ordinal) &&
                long.TryParse(line.AsSpan(prefix.Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out long time))
                onProgress(time);
        }
        await process.WaitForExitAsync();
        token.ThrowIfCancellationRequested();
        var diagnostic = await error;
        if (process.ExitCode != 0 || diagnostic.Length > 0)
        {
            string? reason = MediaToolFailure.Classify(diagnostic);
            string message = "Akış seçilen biçime birleştirilemedi.";
            if (reason is not null) message += " " + reason;
            throw new MediaToolFailure(message + " Yayın parçaları sonraki deneme için saklandı.", "FFmpeg", process.ExitCode, reason);
        }
    }

    private sealed record MediaPiece(int Index, StreamPiece Piece, string Path);
    private sealed class MediaPieces(StreamTrack track, MediaPiece[] pieces)
    {
        public StreamTrack Track { get; } = track;
        public MediaPiece[] Pieces { get; } = pieces;
        public DownloadPart[] MapParts { get; } = pieces.Select(piece =>
            new DownloadPart(piece.Index, piece.Index, 0, "Bekliyor")).ToArray();
        public int Count { get; } = pieces.Count(entry => !entry.Piece.Initialization);
        private readonly double totalSeconds = pieces.Sum(entry => entry.Piece.Seconds);
        private readonly long? knownBytes = pieces.All(entry => entry.Piece.Length is > 0)
            ? SumKnownBytes(pieces) : null;
        private int finished;
        private long mediaBytes;
        private double completedSeconds;
        public long Bytes { get; private set; }

        public void SetPart(MediaPiece entry, string status) =>
            MapParts[entry.Index] = MapParts[entry.Index] with { Status = status };

        public void Record(MediaPiece entry, long bytes)
        {
            SetPart(entry, "Hazır");
            Bytes += bytes;
            if (entry.Piece.Initialization) return;
            finished++;
            mediaBytes += bytes;
            completedSeconds += entry.Piece.Seconds;
        }

        public MediaTrackProgress Progress() => new(Track.Label, Bytes, null, finished == Count, finished, Count,
            knownBytes ?? MediaTrackProgress.EstimateFromFragments(mediaBytes, Bytes - mediaBytes, finished, Count, completedSeconds, totalSeconds));

        private static long? SumKnownBytes(IEnumerable<MediaPiece> entries)
        {
            decimal sum = entries.Sum(entry => (decimal)entry.Piece.Length!.Value);
            return sum <= long.MaxValue ? (long)sum : null;
        }
    }
}
