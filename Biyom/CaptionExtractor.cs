using Biyom.Bridge;
using System.Diagnostics;
using System.IO;

namespace Biyom;

internal static class CaptionExtractor
{
    internal static string Tool(string root)
    {
        string executable = Path.Combine(root, "Araclar", "CCExtractor", "ccextractorwinfull.exe");
        if (!File.Exists(executable))
            throw new FileNotFoundException("Gömülü altyazı için CCExtractor gerekli. YouTubeAraclariniKur.cmd ile medya araçlarını kurun.");
        return executable;
    }

    internal static async Task ExtractAsync(string root, string work, string input, string service, string output, CancellationToken token)
    {
        if (!StreamManifest.ValidCaptionService(service)) throw new InvalidDataException("Geçersiz CEA altyazı kanalı.");
        string extractor = Tool(root);
        string transport = Path.Combine(work, "caption-video.ts");
        File.Delete(transport);
        await DownloadEngine.RemuxStreamAsync(YoutubeTools.Tool(root, "ffmpeg"),
            ["-nostdin", "-v", "error", "-xerror", "-abort_on", "empty_output+empty_output_stream",
             "-protocol_whitelist", "file", "-i", input, "-map", "0:v:0", "-an", "-c:v", "copy", "-f", "mpegts", transport], _ => { }, token);
        string relativeDirectory = "cea-" + Guid.NewGuid().ToString("N");
        string workingOutput = Path.Combine(work, relativeDirectory);
        Directory.CreateDirectory(workingOutput);
        var start = new ProcessStartInfo(extractor)
        {
            WorkingDirectory = work, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        var args = new List<string> { "caption-video.ts", "--input", "ts", "--out", "srt", "-o", Path.Combine(relativeDirectory, "caption.srt") };
        if (service.StartsWith("CC", StringComparison.Ordinal))
        {
            args.Add(service[2] is '1' or '2' ? "-1" : "-2");
            if (service[2] is '2' or '4') args.Add("--cc2");
        }
        else args.AddRange(["--service", service["SERVICE".Length..]]);
        foreach (string argument in args) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException("CCExtractor başlatılamadı.");
        using var cancel = token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(true); }
            catch (InvalidOperationException) { }
        });
        var stdout = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, token);
        var stderr = process.StandardError.BaseStream.CopyToAsync(Stream.Null, token);
        await Task.WhenAll(stdout, stderr, process.WaitForExitAsync(token));
        token.ThrowIfCancellationRequested();

        if (process.ExitCode != 0)
            throw new MediaToolFailure("Seçilen CEA altyazısı çıkarılamadı.", "CCExtractor", process.ExitCode, null);
        string[] files = Directory.GetFiles(workingOutput, "*.srt").Where(path => new FileInfo(path).Length > 0).ToArray();
        if (files.Length != 1) throw new InvalidDataException("Seçilen CEA kanalında doğrulanabilir altyazı bulunamadı.");
        await SubtitleTimeline.WriteCeaSrtAsync(files[0], output, token);
    }
}
