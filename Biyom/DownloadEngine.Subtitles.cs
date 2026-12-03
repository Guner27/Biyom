using Biyom.Bridge;
using System.IO;

namespace Biyom;

public sealed partial class DownloadEngine
{
    internal async Task RunPageSubtitleAsync(DownloadJob job, string toolsRoot, CancellationToken token, Action checkpoint)
    {
        if (job.SubtitleFormat is not ("vtt" or "srt" or "ttml") || job.Container != "srt" ||
            job.SubtitleBytes is < 0 or > 4 * 1024 * 1024 || !Protocol.TryFileUri(job.Url, out var uri))
            throw new InvalidDataException("Altyazı kaynağı geçersiz.");
        DownloadStorage.PrepareArtifacts(job);
        string work = DownloadStorage.YoutubeFolder(job);
        Directory.CreateDirectory(work);
        DownloadStorage.EnsureRegularDirectory(work);
        string input = Path.Combine(work, "subtitle-source." + job.SubtitleFormat);
        string output = Path.Combine(work, "subtitle-output.srt");
        File.Delete(output);
        job.TransferEngine = "Biyom";
        job.Status = "İndiriliyor";
        job.TransferStage = "Altyazı indiriliyor";
        job.Refresh();
        checkpoint();
        await DownloadMediaPieceAsync(job, new(0, new(uri!), input, job.SubtitleFormat, job.SubtitleBytes), token);
        job.TransferStage = "Altyazı doğrulanıyor";
        job.IsProcessing = true;
        job.Refresh();
        string mediaInput = await SubtitleTimeline.PreparePageSubtitleAsync(input, job.SubtitleFormat, work, token);
        await RemuxStreamAsync(YoutubeTools.Tool(toolsRoot, "ffmpeg"),
            ["-nostdin", "-v", "error", "-xerror", "-abort_on", "empty_output+empty_output_stream",
             "-protocol_whitelist", "file", "-i", mediaInput, "-map", "0:s:0", "-c:s", "srt", output], _ => { }, token);
        await MediaMux.ValidateStandaloneAsync(toolsRoot, output, "subtitle", token);
        token.ThrowIfCancellationRequested();
        YoutubeDownload.Publish(job, output, checkpoint);
    }
}
