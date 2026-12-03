using Biyom.Bridge;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;

namespace Biyom;

public sealed partial class DownloadEngine
{
    private async Task RecordHlsAsync(DownloadJob job, Uri playlist, string work, string output, string ffmpeg,
        CancellationToken token)
    {
        const int initialSegments = 2;
        const int maxSegments = 40_000;
        var files = new List<MediaPiece>();
        var clock = Stopwatch.StartNew();
        var noProgress = Stopwatch.StartNew();
        var window = await StreamManifest.ReadLiveHlsAsync(playlist, true, FetchAsync, token);
        playlist = window.Playlist;
        StreamPiece? initialization = null;
        long? next = null;
        double seconds = 0;
        while (seconds < job.RecordingSeconds)
        {
            token.ThrowIfCancellationRequested();
            long end = window.FirstSequence + window.Segments.Length;
            double before = seconds;
            if (window.Segments.Length > 0)
            {
                next ??= Math.Max(window.FirstSequence, end - initialSegments);
                if (window.FirstSequence > next)
                    throw new InvalidDataException("Canlı HLS listesinde beklenen parça artık yok. Kayıt tamamlanamadı.");

                var batch = new List<MediaPiece>();
                for (long sequence = next.Value; sequence < end && seconds < job.RecordingSeconds; sequence++)
                {
                    var segment = window.Segments[(int)(sequence - window.FirstSequence)];
                    var media = segment.Media;
                    if (files.Count == 0 && batch.Count == 0)
                    {
                        initialization = segment.Initialization;
                        if (initialization is not null) Add(initialization, "mp4");
                        media = media with { Discontinuity = false };
                    }
                    else if (media.Discontinuity || !Equals(initialization, segment.Initialization))
                        throw new NotSupportedException("Canlı yayın kayıt sırasında medya biçimini veya zaman çizelgesini değiştirdi.");

                    Add(media, initialization is null ? "ts" : "mp4");
                    next = sequence + 1;
                    seconds += media.Seconds;
                }

                if (batch.Count > 0)
                {
                    DownloadStorage.RequireSpace(work, job.Received);
                    int capacity = Math.Min(4, limits.WorkerCapacity(job, HostKey(playlist)));
                    await Parallel.ForEachAsync(batch, new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = capacity },
                        async (piece, cancellation) => await DownloadMediaPieceAsync(job, piece, cancellation));
                    files.AddRange(batch);
                    job.Received += batch.Sum(piece => new FileInfo(piece.Path).Length);
                    job.RecordedSeconds = Math.Min(seconds, job.RecordingSeconds);
                    job.Status = "İndiriliyor";
                    job.TransferStage = "Canlı yayın kaydediliyor";
                    job.Refresh();
                    noProgress.Restart();
                }

                void Add(StreamPiece piece, string extension)
                {
                    int index = files.Count + batch.Count;
                    if (index == maxSegments) throw new NotSupportedException("Canlı yayın çok fazla parça içeriyor.");
                    batch.Add(new(index, piece, Path.Combine(work, $"live-{index:D5}.{extension}"), ""));
                }
            }

            if (seconds >= job.RecordingSeconds) break;
            if (window.Ended)
                throw new InvalidDataException("Canlı yayın seçilen kayıt süresinden önce sona erdi.");
            if (noProgress.Elapsed.TotalSeconds > Math.Clamp(window.TargetSeconds * 3, 20, 90))
                throw new IOException("Canlı HLS yayını yeni parça göndermedi.");

            bool advanced = seconds > before;
            double wait = (advanced ? window.TargetSeconds : window.TargetSeconds / 2d) - clock.Elapsed.TotalSeconds;
            if (wait > 0) await Task.Delay(TimeSpan.FromSeconds(wait), token);
            clock.Restart();
            window = await StreamManifest.ReadLiveHlsAsync(playlist, false, FetchAsync, token);
        }

        job.StopSpeedMeasurement();
        job.TransferStage = "Canlı kayıt doğrulanıyor";
        job.Refresh();
        DownloadStorage.RequireSpace(job.Folder, job.Received);
        var track = new StreamTrack("Ses ve görüntü", files.Select(piece => piece.Piece).ToArray(), true);
        string input = await PrepareStreamInputAsync(work, new MediaPieces(track, files.ToArray()), 0, 0, seconds, token);
        await RemuxStreamAsync(ffmpeg,
            ["-nostdin", "-v", "error", "-xerror", "-abort_on", "empty_output+empty_output_stream",
             "-protocol_whitelist", "file", "-i", input, "-map", "0:v:0", "-map", "0:a?", "-c", "copy",
             "-t", job.RecordingSeconds.ToString(CultureInfo.InvariantCulture), "-f", "matroska", output],
            _ => { }, token, "Canlı HLS kaydı birleştirilemedi.");
        return;

        async Task<HttpResponseMessage> FetchAsync(Uri address, CancellationToken cancellation)
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    var response = await RequestAsync(address.AbsoluteUri, null, null, null, cancellation, job:job,
                        streamReferer:uri => StreamManifest.Referrer(job.SourcePage, uri), revalidate:true);
                    try { EnsureSuccess(response); return response; }
                    catch { response.Dispose(); throw; }
                }
                catch (TemporaryFailure ex) when (attempt < 2)
                {
                    await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(ex.RetryAfter?.TotalSeconds ?? attempt + 1, .25, 15)), cancellation);
                }
            }
        }
    }
}
