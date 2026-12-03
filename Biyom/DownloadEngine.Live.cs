using Biyom.Bridge;
using System.Globalization;
using System.IO;

namespace Biyom;

public sealed partial class DownloadEngine
{
    internal async Task RunLiveRecordingAsync(DownloadJob job, string toolsRoot, CancellationToken token, Action checkpoint)
    {
        bool hls = LiveRecordingSource.TryHls(job.Url, out var source);
        if (job.Container != "mkv" || job.RecordingSeconds is < LiveRecordingSource.MinSeconds or > LiveRecordingSource.MaxSeconds ||
            !hls && !LiveRecordingSource.TryParse(job.Url, out source))
            throw new ArgumentException("Canlı kayıt adresi veya süresi geçersiz.");

        string ffmpeg = YoutubeTools.Tool(toolsRoot, "ffmpeg");
        _ = YoutubeTools.Tool(toolsRoot, "ffprobe");

        DownloadStorage.PrepareArtifacts(job);
        var work = Directory.CreateDirectory(DownloadStorage.YoutubeFolder(job));
        DownloadStorage.EnsureRegularDirectory(work.FullName);
        string output = Path.Combine(work.FullName, "live-recording.mkv");
        File.Delete(output);

        job.TransferEngine = "Biyom";
        job.Status = "Bağlanıyor";
        job.TransferStage = "Canlı yayına bağlanılıyor";
        job.Error = "";
        job.Received = 0;
        job.Total = null;
        job.EstimatedTotal = null;
        job.RecordedSeconds = 0;
        job.Refresh();
        checkpoint();
        job.BeginSpeedMeasurement();

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(job.RecordingSeconds + 45));
        try
        {
            if (hls) await RecordHlsAsync(job, source!, work.FullName, output, ffmpeg, deadline.Token);
            else await RecordDirectStreamAsync(job, source!, output, ffmpeg, deadline.Token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new IOException("Canlı kayıt zamanında tamamlanamadı.");
        }

        token.ThrowIfCancellationRequested();
        job.StopSpeedMeasurement();
        job.TransferStage = "Canlı kayıt doğrulanıyor";
        job.Refresh();
        await MediaMux.ValidateAsync(toolsRoot, output, null, 0, token);
        if (await MediaMux.DurationAsync(toolsRoot, output, token) + .25 < job.RecordingSeconds)
            throw new InvalidDataException("Canlı yayın seçilen kayıt süresinden önce sona erdi.");
        token.ThrowIfCancellationRequested();
        YoutubeDownload.Publish(job, output, checkpoint);
    }

    private static async Task RecordDirectStreamAsync(DownloadJob job, Uri source, string output, string ffmpeg,
        CancellationToken token)
    {
        bool srt = source.Scheme == "srt";
        string protocols = source.Scheme switch { "srt" => "srt", "rtmps" => "rtmps,tls,tcp", _ => "rtmp,tcp" };
        string[] options = source.Scheme switch
        {
            "srt" => ["-timeout", "15000000"],
            "rtmps" => ["-rtmp_live", "live", "-tls_verify", "1"],
            _ => ["-rtmp_live", "live"]
        };
        string[] arguments =
        [
            "-nostdin", "-v", "error", "-xerror", "-abort_on", "empty_output+empty_output_stream",
            "-rw_timeout", "15000000", "-protocol_whitelist", protocols, ..options,
            "-f", srt ? "mpegts" : "flv", "-i", source.AbsoluteUri,
            "-map", "0:v:0", "-map", "0:a?", "-c", "copy", "-t", job.RecordingSeconds.ToString(CultureInfo.InvariantCulture),
            "-progress", "pipe:1", "-nostats", "-f", "matroska", output
        ];
        await RemuxStreamAsync(ffmpeg, arguments, time =>
        {
            job.RecordedSeconds = Math.Clamp(time / 1_000_000d, job.RecordedSeconds, job.RecordingSeconds);
            var file = new FileInfo(output);
            if (file.Exists) job.Received = file.Length;
            job.Status = "İndiriliyor";
            job.TransferStage = "Canlı yayın kaydediliyor";
            job.Refresh();
        }, token, "Canlı yayın kaydedilemedi.");
    }
}
