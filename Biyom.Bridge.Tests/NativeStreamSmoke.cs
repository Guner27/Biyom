
using Biyom;
using Biyom.Bridge;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;

internal static class NativeStreamSmoke
{
    internal static async Task RunAsync(string root)
    {
        string tools = Path.Combine(root, "Uygulama");
        string ffmpeg = YoutubeTools.Tool(tools, "ffmpeg");
        string test = Path.Combine(Path.GetTempPath(), $"biyom-native-stream-test-{Guid.NewGuid():N}");
        foreach (var folder in new[] { "source", "source/ts", "source/fmp4", "source/dash", "source/dashlist", "downloads" })
            Directory.CreateDirectory(Path.Combine(test, folder));
        string source = Path.Combine(test, "source");
        string downloads = Path.Combine(test, "downloads");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token = timeout.Token;
        await Ffmpeg(["-f", "lavfi", "-i", "testsrc2=size=320x180:rate=25", "-f", "lavfi", "-i",
            "sine=frequency=440:sample_rate=48000", "-t", "5", "-map", "0:v", "-map", "1:a",
            "-c:v", "libx264", "-pix_fmt", "yuv420p", "-g", "25", "-sc_threshold", "0", "-c:a", "aac", "original.mp4"]);
        await Ffmpeg(["-i", "original.mp4", "-c", "copy", "-f", "hls", "-hls_time", "1", "-hls_list_size", "0",
            "-hls_segment_filename", "ts/part%d.ts", "ts/child.m3u8"]);
        await Ffmpeg(["-i", "original.mp4", "-c", "copy", "-f", "hls", "-hls_time", "1", "-hls_list_size", "0",
            "-hls_segment_type", "fmp4", "-hls_flags", "single_file", "fmp4/media.m3u8"]);
        await Ffmpeg(["-i", "original.mp4", "-c", "copy", "-f", "dash", "-seg_duration", "1",
            "-use_template", "1", "-use_timeline", "1", "dash/video.mpd"]);
        await Ffmpeg(["-i", "original.mp4", "-c", "copy", "-f", "dash", "-seg_duration", "1",
            "-use_template", "0", "-use_timeline", "0", "dashlist/video.mpd"]);
        await File.WriteAllTextAsync(Path.Combine(source, "ts/master.m3u8"),
            "#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=500000,RESOLUTION=320x180,FRAME-RATE=25,CODECS=\"avc1.64001f,mp4a.40.2\"\nchild.m3u8\n", token);
        string child = await File.ReadAllTextAsync(Path.Combine(source, "ts/child.m3u8"), token);
        await File.WriteAllTextAsync(Path.Combine(source, "ts/invalid.m3u8"), "#EXTM3U\n#EXT-X-TARGETDURATION:1\n#EXTINF:1,\ninvalid.ts\n#EXT-X-ENDLIST\n", token);
        await File.WriteAllBytesAsync(Path.Combine(source, "ts/invalid.ts"), new byte[512], token);
        await File.WriteAllTextAsync(Path.Combine(source, "ts/missing.m3u8"), child.Replace("part2.ts", "not-found.ts"), token);
        await File.WriteAllTextAsync(Path.Combine(source, "ts/no-sample.m3u8"), child.Replace("part0.ts", "not-found.ts"), token);
        await File.WriteAllTextAsync(Path.Combine(source, "ts/locked.m3u8"),
            child.Replace("#EXTM3U", "#EXTM3U\n#EXT-X-KEY:METHOD=AES-128,URI=\"key.bin\""), token);
        string mpd = await File.ReadAllTextAsync(Path.Combine(source, "dash/video.mpd"), token);
        await File.WriteAllTextAsync(Path.Combine(source, "dash/dynamic.mpd"), mpd.Replace("type=\"static\"", "type=\"dynamic\""), token);
        string dashListManifest = await File.ReadAllTextAsync(Path.Combine(source, "dashlist/video.mpd"), token);
        await File.WriteAllTextAsync(Path.Combine(source, "dashlist/no-height.mpd"),
            dashListManifest.Replace(" height=\"180\"", ""), token);
        string[] original = await FramesAsync("original.mp4");

        await using var server = new FixtureServer(source);
        using var engine = new DownloadEngine();
        var ts = Job("ts/master.m3u8", StreamManifest.Hls, "ts.mp4");
        ts.VideoHeight = 180;
        ts.HlsVideoPlaylist = server.Base + "ts/child.m3u8";
        ts.ConnectionLimit = 1;
        using (var pause = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            var downloading = engine.RunStreamAsync(ts, tools, pause.Token, () => { });
            while (server.Count("/ts/part1.ts") == 0 && !downloading.IsCompleted) await Task.Delay(10, token);
            Check(!downloading.IsCompleted, "Duraklatmadan önce beklenen parçaya ulaşılamadı.");
            var map = ts.MediaPartLanes.Single().Parts;
            Check(map[0].Status == "Hazır" && map[1].Status == "İndiriliyor" && map[2].Status == "Bekliyor",
                "Parça haritası hazır, etkin ve bekleyen parçaları ayırmadı.");
            await pause.CancelAsync();
            await ExpectAsync<OperationCanceledException>(() => downloading);
        }
        Check(ts.Status != "Tamamlandı" && !File.Exists(Path.Combine(downloads, "ts.mp4")), "Duraklatılan çıktı yayımlandı.");
        Check(ts.MediaPartLanes.Single().Parts[1].Status == "Bekliyor", "Duraklatılmış parça etkin kaldı.");
        Check(ts.Percent <= 99.9, "Duraklatılan çıktı tamamlanmış görünüyor.");
        await engine.RunStreamAsync(ts, tools, token, () => { });
        Check(server.Count("/ts/part0.ts") == 1 && server.Count("/ts/part1.ts") == 2, "Duraklatılan TS ilk parçayı yeniden istedi.");
        Check(ts.MediaPartLanes.Single().Parts.All(part => part.Status == "Hazır"), "Devam edildikten sonra harita tamamlanmadı.");
        await VerifyOutputAsync(ts);
        Console.WriteLine("PASS HLS MPEG-TS → MP4, duraklatma ve tamamlanan parçayı yeniden istemeden devam");

        var tsWithProbe = await InspectJob("ts/child.m3u8", StreamManifest.Hls, "ts-probed.mp4");
        Check(tsWithProbe.VideoHeight == 180, "TS örneğinden çözünürlük bulunamadı.");
        var noSample = await InspectJob("ts/no-sample.m3u8", StreamManifest.Hls, "ts-no-sample.mp4");
        Check(noSample.VideoHeight == 0, "Örneği alınamayan yayın için çözünürlük varsayıldı.");

        var fmp4 = await InspectJob("fmp4/media.m3u8", StreamManifest.Hls, "fmp4.mp4");
        Check(fmp4.VideoHeight == 180, "fMP4 başlangıç bölümünden çözünürlük bulunamadı.");
        await engine.RunStreamAsync(fmp4, tools, token, () => { });
        Check(server.Ranges > 1, "HLS fMP4 bayt aralıkları sunucuya gönderilmedi.");
        await VerifyOutputAsync(fmp4);
        Console.WriteLine("PASS HLS fMP4, başlangıç parçası ve HTTP bayt aralıkları");

        var dash = await InspectJob("dash/video.mpd", StreamManifest.Dash, "dash.mp4");
        var muxProgress = new List<double>();
        dash.PropertyChanged += (_, _) =>
        {
            if (dash.IsProcessing && !dash.IsProgressIndeterminate) muxProgress.Add(dash.Percent);
        };
        await engine.RunStreamAsync(dash, tools, token, () => { });
        Check(dash.MediaPartLanes.Select(lane => lane.Label).SequenceEqual(new[] { "Görüntü", "Ses" }) &&
            dash.MediaPartLanes.All(lane => lane.Parts.All(part => part.Status == "Hazır")), "DASH parça satırları veya durumları yanlış.");
        Check(muxProgress.Count > 1 && muxProgress[0] == 0 && muxProgress.Max() is > 0 and < 100,
            "FFmpeg birleştirme ilerlemesini tamamlanmadan bildirmedi.");
        Check(muxProgress.SequenceEqual(muxProgress.Order()), "Birleştirme ilerlemesi geriye gitti.");
        Check(server.Peak >= 2 && server.Peak <= 4, $"Paralel bağlantı sınırı hatalı: {server.Peak}");
        Check(server.Count("/dash/init-stream0.m4s") == 1 && server.Count("/dash/init-stream1.m4s") == 1,
            "DASH görüntü ve ses başlangıç parçaları bulunamadı.");
        await VerifyOutputAsync(dash);
        Console.WriteLine("PASS DASH SegmentTemplate, dört eşzamanlı bağlantı sınırı ve gerçek FFmpeg birleştirme ilerlemesi");

        var dashList = await InspectJob("dashlist/no-height.mpd", StreamManifest.Dash, "dash-list.mkv", "mkv");
        Check(dashList.VideoHeight == 180, "DASH başlangıç bölümünden çözünürlük bulunamadı.");
        await engine.RunStreamAsync(dashList, tools, token, () => { });
        await VerifyOutputAsync(dashList);
        Console.WriteLine("PASS DASH SegmentList ve MKV çıkışı. Manifestte eksik çözünürlük TS, fMP4 ve DASH örneklerinden doğrulandı");

        var invalid = await InspectJob("ts/invalid.m3u8", StreamManifest.Hls, "invalid.mp4");
        bool remuxFailed = false;
        try { await engine.RunStreamAsync(invalid, tools, token, () => { }); }
        catch (MediaToolFailure ex)
        {
            remuxFailed = true;
            Check(ex.Diagnostic.Contains("FFmpeg çıkış kodu") && ex.Diagnostic.Contains("parça", StringComparison.OrdinalIgnoreCase),
                "Bozuk akış için güvenli birleştirme ayrıntısı üretilmedi.");
        }
        Check(remuxFailed && !File.Exists(Path.Combine(downloads, "invalid.mp4")), "Bozuk akış yayımlandı.");
        Console.WriteLine("PASS Bozuk TS parçasında FFmpeg hata nedeni ve çıkış kodu üretildi");

        var missing = await InspectJob("ts/missing.m3u8", StreamManifest.Hls, "missing.mp4");
        await ExpectAsync<HttpRequestException>(() => engine.RunStreamAsync(missing, tools, token, () => { }));
        Check(missing.Status != "Tamamlandı" && !File.Exists(Path.Combine(downloads, "missing.mp4")), "Parçası eksik indirme yayımlandı.");
        await ExpectAsync<InvalidDataException>(() => StreamManifest.InspectAsync(server.Base + "ts/locked.m3u8", StreamManifest.Hls, "", token));
        await ExpectAsync<InvalidDataException>(() => StreamManifest.InspectAsync(server.Base + "dash/dynamic.mpd", StreamManifest.Dash, "", token));
        Check(server.Count("/ts/key.bin") == 0, "Şifreli yayında anahtar istendi.");
        Console.WriteLine("PASS 404 eksik parça, şifreli HLS ve canlı DASH tamamlanmış dosya üretmedi");

        DownloadJob Job(string name, string mime, string output) =>
            new() { Url = server.Base + name, StreamMime = mime, FileName = output, Folder = downloads, Container = "mp4" };

        async Task<DownloadJob> InspectJob(string name, string mime, string output, string container = "mp4")
        {
            var job = Job(name, mime, output);
            job.Container = container;
            var info = await InspectBridgeAsync(new("inspect-stream", job.Url, Mime:mime));
            Check(info.Ok, info.Message);
            var choice = info.Options!.Single(choice => choice.Container == container);
            job.VideoHeight = choice.Height;
            job.StreamKey = choice.StreamKey;
            var request = new BrowserRequest("download-stream", job.Url, Mime:mime, RequestId:Guid.NewGuid().ToString(),
                Container:container, Height:job.VideoHeight, StreamKey:job.StreamKey);
            Protocol.Validate(request);
            Check(StreamManifest.ValidKey(job.StreamKey), "Yerel kalite anahtarı geçersiz.");
            return job;
        }

        async Task<BridgeReply> InspectBridgeAsync(BrowserRequest request)
        {
            var start = new ProcessStartInfo(Path.Combine(tools, "Kopru", "Biyom.NativeHost.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true
            };
            start.ArgumentList.Add(ExtensionIdentity.Origin);
            using var process = Process.Start(start)!;
            await Protocol.WriteAsync(process.StandardInput.BaseStream, request, token);
            process.StandardInput.Close();
            var reply = await Protocol.ReadAsync<BridgeReply>(process.StandardOutput.BaseStream, token);
            await process.WaitForExitAsync(token);
            return reply;
        }

        async Task VerifyOutputAsync(DownloadJob job)
        {
            Check(job.Status == "Tamamlandı" && Path.Exists(job.FinalPath) && job.Percent == 100, "Çıktı tamamlanmadı.");
            var output = await FramesAsync(job.FinalPath);
            Check(original.SequenceEqual(output), "Video kareleri veya sayıları uyuşmuyor.");
            string audio = await Ffmpeg(["-i", job.FinalPath, "-map", "0:a:0", "-f", "framemd5", "-"]);
            Check(audio.Split('\n').Count(line => char.IsAsciiDigit(line.FirstOrDefault())) > 200, "Çıktı sesi eksik.");
        }

        async Task<string[]> FramesAsync(string file) =>
            (await Ffmpeg(["-i", file, "-map", "0:v:0", "-f", "framemd5", "-"])).Split('\n')
                .Where(line => char.IsAsciiDigit(line.FirstOrDefault())).Select(line => line.Split(',').Last().Trim()).ToArray();

        async Task<string> Ffmpeg(string[] arguments)
        {
            var start = new ProcessStartInfo(ffmpeg) { WorkingDirectory = source, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (string arg in (string[])["-hide_banner", "-loglevel", "error", "-nostdin", ..arguments]) start.ArgumentList.Add(arg);
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync(token);
            Check(process.ExitCode == 0, await error);
            return await output;
        }
    }

    private static async Task ExpectAsync<T>(Func<Task> action) where T : Exception
    {
        try { await action(); }
        catch (T) { return; }
        throw new Exception(typeof(T).Name + " bekleniyordu.");
    }

    private static void Check(bool value, string message)
    {
        if (!value) throw new Exception(message);
    }

    private sealed class FixtureServer : IAsyncDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource stop = new();
        private readonly ConcurrentDictionary<string, int> calls = new();
        private readonly List<Task> connections = [];
        private readonly Task accepting;
        private readonly string root;
        private int active;
        private int peak;
        private int ranges;

        internal FixtureServer(string root)
        {
            this.root = root;
            listener.Start();
            Base = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/";
            accepting = AcceptAsync();
        }

        internal string Base { get; }
        internal int Peak => peak;
        internal int Ranges => ranges;
        internal int Count(string path) => calls.GetValueOrDefault(path);

        private async Task AcceptAsync()
        {
            try
            {
                while (!stop.IsCancellationRequested)
                    connections.Add(HandleAsync(await listener.AcceptTcpClientAsync(stop.Token)));
            }
            catch (OperationCanceledException) { }
        }

        private async Task HandleAsync(TcpClient client)
        {
            using (client)
            try
            {
                using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, leaveOpen:true);
                var method = await reader.ReadLineAsync(stop.Token);
                if (method is null) return;
                string path = method.Split(' ')[1];
                string? range = null;
                while (await reader.ReadLineAsync(stop.Token) is { Length: > 0 } line)
                    if (line.StartsWith("Range: bytes=", StringComparison.OrdinalIgnoreCase)) range = line[13..];
                int count = calls.AddOrUpdate(path, 1, (_, old) => old + 1);
                string file = Path.Combine(root, path.TrimStart('/'));
                if (!File.Exists(file))
                {
                    await stream.WriteAsync("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), stop.Token);
                    return;
                }

                string type = Path.GetExtension(file) switch
                {
                    ".m3u8" => StreamManifest.Hls, ".mpd" => StreamManifest.Dash, _ => "application/octet-stream"
                };
                byte[] data = await File.ReadAllBytesAsync(file, stop.Token);
                int begin = 0, end = data.Length - 1;
                if (range is not null)
                {
                    Interlocked.Increment(ref ranges);
                    var fields = range.Split('-');
                    (begin, end) = (int.Parse(fields[0]), Math.Min(end, int.Parse(fields[1])));
                }
                bool dashSegment = path.StartsWith("/dash/") && path.EndsWith(".m4s");
                if (dashSegment)
                {
                    int current = Interlocked.Increment(ref active);
                    int previous;
                    do { previous = peak; }
                    while (current > previous && Interlocked.CompareExchange(ref peak, current, previous) != previous);
                }
                try
                {
                    if (dashSegment) await Task.Delay(75, stop.Token);
                    if (path == "/ts/part1.ts" && count == 1) await Task.Delay(5000, stop.Token);
                    string status = range is null ? "200 OK" : "206 Partial Content";
                    string rangeHeader = range is null ? "" : $"Content-Range: bytes {begin}-{end}/{data.Length}\r\n";
                    await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: {type}\r\n{rangeHeader}" +
                        $"Content-Length: {end - begin + 1}\r\nConnection: close\r\n\r\n"), stop.Token);
                    await stream.WriteAsync(data.AsMemory(begin, end - begin + 1), stop.Token);
                }
                finally { if (dashSegment) Interlocked.Decrement(ref active); }
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException) { }
        }

        public async ValueTask DisposeAsync()
        {
            await stop.CancelAsync();
            await accepting;
            listener.Stop();
            await Task.WhenAll(connections);
            stop.Dispose();
        }
    }
}
