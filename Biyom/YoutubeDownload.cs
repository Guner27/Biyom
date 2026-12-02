using Biyom.Bridge;
using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace Biyom;

public static class YoutubeDownload
{
    private static bool MissingFragment(string line) =>
        line.Contains("[download]", StringComparison.Ordinal) && line.Contains("Skipping fragment", StringComparison.OrdinalIgnoreCase) ||
        line.StartsWith("ERROR:", StringComparison.Ordinal) && line.Contains("fragment", StringComparison.OrdinalIgnoreCase) &&
            line.Contains("not found, unable to continue", StringComparison.OrdinalIgnoreCase) ||
        line.StartsWith("[hls @", StringComparison.Ordinal) &&
            line.Contains("failed too many times, skipping", StringComparison.OrdinalIgnoreCase) ||
        line.StartsWith("[dash @", StringComparison.Ordinal) && line.Contains("Failed to open fragment", StringComparison.OrdinalIgnoreCase);

    public static async Task RunAsync(DownloadJob job, CancellationToken token, Action checkpoint)
    {
        job.TransferEngine = "yt-dlp";
        job.EstimatedTotal = null;
        if (!YoutubeTools.IsVideoPage(job.Url) && !YoutubeTools.IsManifest(job.Url, job.StreamMime))
            throw new IOException("Geçersiz medya adresi.");
        string root = AppContext.BaseDirectory;
        string ffmpeg = YoutubeTools.Tool(root, "ffmpeg");
        string format = YoutubeTools.FormatSelector(job.VideoHeight, job.Container, job.AudioBitrate, job.VideoId, job.AudioId);
        string work = DownloadStorage.YoutubeFolder(job);
        Directory.CreateDirectory(work);

        DownloadStorage.RequireSpace(job.Folder, 0);
        job.Received = 0;
        job.Total = null;
        job.MediaTracks = [];
        job.MediaPartLanes = [];
        job.StopSpeedMeasurement();
        SetStage("Kaynak bilgisi alınıyor");
        (long? sourceBytes, long? mp3Bytes) estimate;
        using (var lookup = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            lookup.CancelAfter(TimeSpan.FromSeconds(45));
            try { estimate = await YoutubeTools.EstimateSizeAsync(root, job.Url, format, job.AudioBitrate, lookup.Token, job.StreamMime, job.SourcePage); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            { throw new IOException("Medya boyutu sorgusu zaman aşımına uğradı. Devam Et ile yeniden deneyin."); }
        }
        long existing = DownloadStorage.WorkBytes(work);
        long outputReserve = (estimate.mp3Bytes ?? estimate.sourceBytes) is long size ? checked(size + size / 20) : existing;
        long sourceRemaining = Math.Max(0, (estimate.sourceBytes ?? 0) - existing);
        DownloadStorage.RequireSpace(job.Folder, checked(sourceRemaining + outputReserve));

        // MPEG-2 MP3 audio tops out at 160 kbps. Use a sample rate supported by MPEG-1 for both output choices.
        string[] outputOptions = job.Container == "mp3"
            ? ["--extract-audio", "--audio-format", "mp3", "--audio-quality", job.AudioBitrate.ToString(CultureInfo.InvariantCulture) + "K",
                "--postprocessor-args", "ExtractAudio+ffmpeg_o:-ar 48000"]
            : ["--merge-output-format", job.Container, "--remux-video", job.Container];

        string[] args = [
            "--ffmpeg-location", Path.GetDirectoryName(ffmpeg)!, "-f", format,
            ..YoutubeTools.ExtractorArgs(job.StreamMime, job.Url, job.SourcePage),
            "--continue", "--abort-on-unavailable-fragments", "--fragment-retries", "3",
            "--downloader-args", "ffmpeg_i:-xerror",
            ..outputOptions,
            "--newline", "--progress", "--progress-delta", "0.5",
            "--progress-template", "download:BIYOM-PROGRESS:%(progress.downloaded_bytes)s|%(progress.total_bytes)s|%(info.vcodec)s|%(info.acodec)s|%(progress.status)s|%(info.format_id)s|%(progress.fragment_index)s|%(progress.fragment_count)s|%(progress.total_bytes_estimate)s",
            "--progress-template", "postprocess:BIYOM-POST:%(progress.postprocessor)s",
            "--print", "after_move:filepath", "-o", Path.Combine(work.Replace("%", "%%"), "video.%(ext)s"), "--", job.Url
        ];
        using var process = Process.Start(YoutubeTools.StartInfo(root, args))!;
        using var cancel = token.Register(StopProcess);
        job.Status = "İndiriliyor";
        job.Error = "";
        job.EstimatedTotal = estimate.sourceBytes;
        SetStage(job.Container == "mp3" ? "Ses indiriliyor" : "Medya indiriliyor");
        checkpoint();

        string? result = null;
        IOException? spaceError = null;
        bool incomplete = false;
        string? toolReason = null;
        var lastSpaceCheck = Stopwatch.StartNew();
        var tracks = new Dictionary<string, MediaTrackProgress>();
        await Task.WhenAll(ReadOutputAsync(process.StandardOutput, reportsFinalPath: true),
            ReadOutputAsync(process.StandardError, reportsFinalPath: false), process.WaitForExitAsync());
        token.ThrowIfCancellationRequested();
        if (spaceError is not null) throw spaceError;
        if (incomplete)
        {
            // A downloader that reached the end with a missing segment may already have written an output.
            if (result is not null && result.StartsWith(Path.GetFullPath(work) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                File.Delete(result);
            throw new IOException("Yayının bir parçası alınamadı. Devam Et ile yeniden deneyin.");
        }
        if (process.ExitCode != 0)
            throw new MediaToolFailure(F("Medya indirmesi tamamlanamadı (araç çıkış kodu: {0}).", process.ExitCode),
                "yt-dlp", process.ExitCode, toolReason);
        if (result is null || !result.StartsWith(Path.GetFullPath(work) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase) || !File.Exists(result) || new FileInfo(result).Length == 0 ||
                !string.Equals(Path.GetExtension(result), "." + job.Container, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Beklenen medya dosyası bulunamadı veya boş.");

        Publish(job, result, checkpoint);

        void SetStage(string stage, bool processing = false)
        {
            if (stage == job.TransferStage && processing == job.IsProcessing) return;
            job.TransferStage = stage;
            job.IsProcessing = processing;
            job.Refresh();
        }

        void ReportProgress(string[] values)
        {
            if (values.Length is not (8 or 9) || values[4] is not ("downloading" or "finished")) return;
            bool finished = values[4] == "finished";
            bool audioOnly = job.Container == "mp3" || values[2] == "none";
            bool videoOnly = !audioOnly && values[3] == "none";
            string label = audioOnly ? "Ses" : videoOnly ? "Görüntü" : "Ses ve görüntü";
            string trackId = values[5] is "" or "NA" ? label : values[5];
            tracks.TryGetValue(trackId, out var previous);
            long? total = MediaTrackProgress.ParseBytes(values[1]) ?? previous?.Total;
            long? approximate = values.Length == 9 ? MediaTrackProgress.ParseBytes(values[8]) ?? previous?.EstimatedTotal : null;
            long received = MediaTrackProgress.ParseBytes(values[0]) ?? (finished ? total : previous?.Received) ?? 0;
            if (finished) total = received > 0 ? received : total;
            else if (total < received) total = null;
            long fragmentCount = MediaTrackProgress.ParseBytes(values[7]) ?? previous?.FragmentCount ?? 0;
            long fragmentIndex = finished && fragmentCount > 0 ? fragmentCount :
                MediaTrackProgress.ParseBytes(values[6]) ?? previous?.FragmentIndex ?? 0;
            tracks[trackId] = new(label, received, total, finished, fragmentIndex, fragmentCount, approximate);
            bool allTracksPresent = tracks.Count > 1 || !videoOnly && !audioOnly || job.Container == "mp3";
            job.UpdateMediaProgress(tracks.Values.ToArray(), allTracksPresent, estimate.sourceBytes);
            // The first report for a track can include bytes resumed from disk.
            if (previous is null) job.BeginSpeedMeasurement();
            else job.SampleSpeed();
            if (!job.IsProcessing)
                SetStage(F(finished ? "{0} alındı" : "{0} indiriliyor", T(label)));
            job.Refresh();
        }

        void StopProcess()
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
        }

        async Task ReadOutputAsync(StreamReader reader, bool reportsFinalPath)
        {
            while (await reader.ReadLineAsync() is { } line)
            {
                if (!reportsFinalPath) toolReason ??= MediaToolFailure.Classify(line);
                if (MissingFragment(line))
                    incomplete = true;
                else if (line.StartsWith("BIYOM-PROGRESS:", StringComparison.Ordinal))
                {
                    ReportProgress(line["BIYOM-PROGRESS:".Length..].Split('|'));
                    if (lastSpaceCheck.ElapsedMilliseconds < 500 || spaceError is not null) continue;
                    lastSpaceCheck.Restart();
                    try
                    {
                        long written = DownloadStorage.WorkBytes(work);
                        DownloadStorage.RequireSpace(job.Folder, Math.Max(outputReserve, written));
                    }
                    catch (IOException ex)
                    {
                        spaceError = ex;
                        StopProcess();
                    }
                }
                else if (line.StartsWith("BIYOM-POST:", StringComparison.Ordinal))
                {
                    job.StopSpeedMeasurement();
                    if (line.Contains("ExtractAudio", StringComparison.Ordinal)) SetStage("MP3 oluşturuluyor", processing: true);
                    else if (line.Contains("Merger", StringComparison.Ordinal)) SetStage("Ses ve görüntü birleştiriliyor", processing: true);
                    else if (line.Contains("Remux", StringComparison.Ordinal)) SetStage("Video biçimi hazırlanıyor", processing: true);
                    else if (!job.IsProcessing) SetStage("Dosya hazırlanıyor", processing: true);
                }
                else if (reportsFinalPath && Path.IsPathFullyQualified(line) && File.Exists(line))
                {
                    result = Path.GetFullPath(line);
                }
            }
        }
    }

    internal static void Publish(DownloadJob job, string result, Action checkpoint)
    {
        string stem = Path.GetFileNameWithoutExtension(DownloadEngine.SafeName(job.FileName));
        string destination = Path.Combine(job.Folder, stem + "." + job.Container);
        for (int number = 1; ; number++)
        {
            try { File.Move(result, destination, overwrite: false); break; }
            catch (IOException) when (File.Exists(destination) || Directory.Exists(destination))
            { destination = Path.Combine(job.Folder, $"{stem} ({number}).{job.Container}"); }
        }
        job.FinalPath = destination;
        job.FileName = Path.GetFileName(destination);
        job.Received = new FileInfo(destination).Length;
        job.Total = job.Received;
        job.EstimatedTotal = null;
        job.StopSpeedMeasurement();
        job.TransferStage = "";
        job.IsProcessing = false;
        job.ProcessingPercent = null;
        job.Status = "Tamamlandı";
        job.Refresh();
        checkpoint();

        try { DownloadStorage.RemoveYoutubeParts(job); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { DownloadStorage.Log(job, ex, "youtube-cleanup"); }
    }
}


