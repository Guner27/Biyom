using Biyom;
using Biyom.Bridge;
using System.Diagnostics;
using System.IO;
using System.Text.Json;

internal static class StartupPreparationSmoke
{
    internal static async Task RunAsync(string root)
    {
        string work = MakeWork(root);
        using var token = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        using var engine = new DownloadEngine();
        await using var server = new MediaServer();
        Check(!new DownloadPreferences().PrefetchHttpBeforeApproval, "Prefetch should default to off.");
        var job = new DownloadJob { Folder = work, Url = server.Url + "prefetch-range.bin", FileName = "range.bin", GeneralFile = true };
        job.HttpPreparation = engine.BeginHttpPreparation(job);
        var first = await job.HttpPreparation.TakeAsync(token.Token);
        Check(first?.Prefix.Length == DownloadEngine.PrefetchLimit && !Directory.EnumerateFiles(work, "*", SearchOption.AllDirectories).Any(),
            "Expected only bounded in-memory data before confirmation.");
        Check(server.PrefetchRanges.ToArray().SequenceEqual([0L]), "Expected one request for the prefix.");
        await engine.RunAsync(job, token.Token);
        Check(job.Status == "Tamamlandı" && File.ReadAllBytes(job.FinalPath).SequenceEqual(server.PrefetchData), "File bytes changed.");
        Check(job.ResumeSupported == true && job.ResumeSupportText == "Evet", "Verified range support was not reported.");
        Check(server.PrefetchRanges.Count > 1 && server.PrefetchRanges.Count(offset => offset == 0) == 1 &&
            server.PrefetchRanges.Contains(DownloadEngine.PrefetchLimit), "Confirmed download did not reuse its first block.");

        var cancelled = new DownloadJob { Folder = work, Url = server.Url + "prefetch-range.bin", FileName = "cancel.bin", GeneralFile = true };
        using (var pending = engine.BeginHttpPreparation(cancelled))
            Check(await pending.TakeAsync(token.Token) is not null, "Cancellation fixture did not fetch a prefix.");
        Check(!File.Exists(cancelled.PartPath) && !File.Exists(Path.Combine(work, cancelled.FileName)), "Cancelled prefix reached disk.");

        var unsupported = new DownloadJob { Folder = work, Url = server.Url + "no-range.bin", FileName = "ordinary.bin", GeneralFile = true };
        unsupported.HttpPreparation = engine.BeginHttpPreparation(unsupported);
        Check(await unsupported.HttpPreparation.TakeAsync(token.Token) is null, "Server HTTP 200 must not generate a prefix.");
        await engine.RunAsync(unsupported, token.Token);
        Check(unsupported.Status == "Tamamlandı" && File.ReadAllBytes(unsupported.FinalPath).SequenceEqual(server.Data), "Fallback download failed.");

        var mp3 = new DownloadJob { Youtube = true, Url = "https://www.youtube.com/watch?v=aqz-KE-bpKQ", Container = "mp3", AudioBitrate = 128 };
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var hint = new MediaSourceEstimate(600000, now, 90);
        Check(YoutubePreparation.FromHint(mp3, hint, now) is { SourceBytes: 600000, Mp3Bytes: 1440000, Format: "ba/b" },
            "Fresh panel estimate was lost.");
        Check(YoutubePreparation.FromHint(mp3, hint with { ObservedAt = now - YoutubePreparation.LifetimeMs - 1 }, now) is null &&
            YoutubePreparation.FromHint(mp3, hint with { DurationSeconds = null }, now) is null, "Stale or incomplete hint was accepted.");
        Console.WriteLine("PASS HTTP 206/ETag prefetch, verified prefix reuse, pre-confirmation disk isolation, cancellation, HTTP 200 fallback and yt-dlp freshness.");
    }

    internal static async Task MeasureYoutubeAsync(string root)
    {
        const string url = "https://www.youtube.com/watch?v=aqz-KE-bpKQ";
        string work = MakeWork(root);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var token = timeout.Token;
        var panel = await YoutubeTools.InspectAsync(root, url, token);
        if (panel.Mp3SourceBytes is not long bytes || panel.DurationSeconds is not double duration)
            throw new InvalidDataException("The test source does not supply the exact audio length and duration.");
        var hint = new MediaSourceEstimate(bytes, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), duration);

        foreach (var mode in new[] { "baseline", "panel", "early_probe" })
        {
            var job = new DownloadJob { Youtube = true, Url = url, Folder = work, FileName = mode + ".mp3", Container = "mp3", AudioBitrate = 128 };
            if (mode != "baseline")
                job.YoutubePreparation = YoutubePreparation.Begin(root, job, mode == "panel" ? hint : null);
            if (mode == "early_probe")
            {
                await Task.Delay(TimeSpan.FromSeconds(3), token);
                Check(job.Received == 0 && !File.Exists(job.PartPath) && !Directory.Exists(DownloadStorage.YoutubeFolder(job)),
                    "Media transfer started during the confirmation wait.");
            }
            var timer = Stopwatch.StartNew();
            double? firstProgress = null;
            job.PropertyChanged += (_, _) =>
            {
                if (job.Received > 0 && firstProgress is null) firstProgress = timer.Elapsed.TotalSeconds;
            };
            await YoutubeDownload.RunAsync(job, root, token, () => {});
            Check(firstProgress.HasValue && job.Status == "Tamamlandı" && File.Exists(job.FinalPath), "Benchmark transfer failed.");
            Console.WriteLine(JsonSerializer.Serialize(new { mode, firstProgressSeconds = Math.Round(firstProgress!.Value, 2) }));
        }
    }

    private static string MakeWork(string root)
    {
        string work = Path.Combine(root, "Biyom.Bridge.Tests", "test-data", "startup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        Environment.SetEnvironmentVariable("BIYOM_DATA_HOME", Path.Combine(work, "state"));
        return work;
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new Exception(message);
    }
}
