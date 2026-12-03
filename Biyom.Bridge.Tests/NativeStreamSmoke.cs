
using Biyom;
using Biyom.Bridge;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Globalization;
using System.Text.Json;

internal static class NativeStreamSmoke
{
    internal static async Task RunAsync(string root, bool youtubeFixture = false, bool ceaFixtures = false)
    {
        string tools = Path.Combine(root, "Uygulama");
        string ffmpeg = YoutubeTools.Tool(tools, "ffmpeg");
        string test = Path.Combine(Path.GetTempPath(), $"biyom-native-stream-test-{Guid.NewGuid():N}");
        foreach (var folder in new[] { "source", "source/ts", "source/fmp4", "source/dash", "source/dashlist", "source/selected", "downloads" })
            Directory.CreateDirectory(Path.Combine(test, folder));
        Environment.SetEnvironmentVariable("BIYOM_DATA_HOME", Path.Combine(test, "data"));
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
        var measured = await InspectBridgeAsync(new("inspect-stream", server.Base + "ts/child.m3u8", Mime:StreamManifest.Hls, Provider:"biyom"));
        Check(measured.Options!.Any(option => option.Height == 180 && Math.Abs(option.FrameRate - 25) < 0.1 && option.VideoCodec == "h264"),
            "HLS örneğinden FPS veya codec bulunamadı.");
        var noSample = await InspectJob("ts/no-sample.m3u8", StreamManifest.Hls, "ts-no-sample.mp4");
        Check(noSample.VideoHeight == 0, "Örneği alınamayan yayın için çözünürlük varsayıldı.");

        var fmp4 = await InspectJob("fmp4/media.m3u8", StreamManifest.Hls, "fmp4.mp4");
        Check(fmp4.VideoHeight == 180, "fMP4 başlangıç bölümünden çözünürlük bulunamadı.");
        await engine.RunStreamAsync(fmp4, tools, token, () => { });
        Check(server.Ranges > 1, "HLS fMP4 bayt aralıkları sunucuya gönderilmedi.");
        await VerifyOutputAsync(fmp4);
        Console.WriteLine("PASS HLS fMP4, başlangıç parçası ve HTTP bayt aralıkları");
        await VerifyLiveHlsAsync();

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

        var absent = await InspectBridgeAsync(new("inspect-stream", server.Base + "not-found.m3u8", Mime:StreamManifest.Hls, Provider:"biyom"));
        Check(!absent.Ok && absent.ProviderDiagnostic?.Contains("HTTP 404") == true, "Yerel yayın listesi hatasının nedeni dönmedi.");
        var locked = await InspectBridgeAsync(new("inspect-stream", server.Base + "ts/locked.m3u8", Mime:StreamManifest.Hls, Provider:"biyom"));
        Check(!locked.Ok && locked.ProviderDiagnostic == StreamManifest.ProtectedStream, "Korumalı yayın tanısı dönmedi.");
        var liveDiagnostic = await InspectBridgeAsync(new("inspect-stream",server.Base + "dash/dynamic.mpd",Mime:StreamManifest.Dash,Provider:"biyom"));
        Check(!liveDiagnostic.Ok && liveDiagnostic.ProviderDiagnostic == StreamManifest.LiveStream, "Canlı DASH tanısı dönmedi.");
        Console.WriteLine("PASS Biyom sağlayıcısı HTTP hatasını ve desteklenmeyen yayın listesini ayırır");
        await VerifySelectedTracksAsync();
        if (ceaFixtures) await VerifyEmbeddedCaptionsAsync();
        string caption = "WEBVTT\n\n00:00:00.250 --> 00:00:00.800\nTürkçe altyazı\n";
        string captionFile = Path.Combine(source, "page.vtt");
        await File.WriteAllTextAsync(captionFile, caption, token);
        await File.WriteAllTextAsync(Path.Combine(source, "page-fragment.vtt"),
            caption.Replace("WEBVTT", "WEBVTT\nX-TIMESTAMP-MAP=LOCAL:00:00:00.000,MPEGTS:126000"), token);
        int bytes = (int)new FileInfo(captionFile).Length;
        DownloadJob CaptionJob(string route, string file, int expected) => new()
        {
            Url = server.Base + route, SourcePage = server.Base + "watch", Folder = downloads, FileName = file,
            Container = "srt", SubtitleFormat = "vtt", SubtitleBytes = expected
        };
        var subtitle = CaptionJob("page.vtt", "page-complete.srt", bytes);
        Protocol.Validate(new("download-subtitle", subtitle.Url, Mime:"vtt", RequestId:Guid.NewGuid().ToString(),
            Container:"srt", SourcePage:subtitle.SourcePage, SubtitleBytes:bytes));
        await engine.RunPageSubtitleAsync(subtitle, tools, token, () => { });
        Check(subtitle.Status == "Tamamlandı" && (await File.ReadAllTextAsync(subtitle.FinalPath, token)).Contains("00:00:00,250"),
            "Oynatıcı altyazısı doğru zamanla SRT olarak kaydedilmedi.");
        foreach (var failing in new[] { CaptionJob("page.vtt", "page-short.srt", bytes + 10),
            CaptionJob("page-fragment.vtt", "page-fragment.srt", 0) })
        {
            await ExpectAsync<InvalidDataException>(() => engine.RunPageSubtitleAsync(failing, tools, token, () => { }));
            Check(failing.Status != "Tamamlandı" && failing.FinalPath == "" && !File.Exists(Path.Combine(downloads, failing.FileName)),
                "Eksik veya parçalı altyazı yayımlandı.");
        }
        Console.WriteLine("PASS Oynatıcı WebVTT dosyası SRT olarak kaydedilir, kısa dosya ve HLS parçası yayımlanmaz");
        if (File.Exists(Path.Combine(tools, "Araclar", "yt-dlp.exe")))
        {
            var request = new BrowserRequest("inspect-stream", server.Base + "ts/master.m3u8", Mime:StreamManifest.Hls);
            var native = await InspectBridgeAsync(request with { Provider = "biyom" });
            var external = await InspectBridgeAsync(request with { Provider = "yt-dlp" });
            Check(native.Ok && native.Options!.All(option => option.StreamKey.Length > 0 && option.VideoId == ""),
                "Biyom sorgusu yerel seçimi döndürmedi.");
            Check(external.Ok && external.Options!.All(option => option.VideoId.Length > 0 && option.StreamKey == ""), external.Message);
            Console.WriteLine("PASS Aynı HLS kaynağı Biyom ve yt-dlp ile bağımsız çözüldü");
        }

        async Task VerifySelectedTracksAsync()
        {
            await Ffmpeg(["-i", "original.mp4", "-map", "0:v:0", "-c", "copy", "-f", "hls", "-hls_time", "1",
                "-hls_list_size", "0", "selected/video.m3u8"]);
            foreach (var (name, tone) in new[] { ("tr", "440"), ("en", "660") })
                await Ffmpeg(["-f", "lavfi", "-i", $"sine=frequency={tone}:sample_rate=48000", "-t", "5",
                    "-c:a", "aac", "-f", "hls", "-hls_time", "1", "-hls_list_size", "0", "selected/audio-" + name + ".m3u8"]);
            var media = await ProbeAsync("selected/video.m3u8", "format=start_time");
            using (media)
            {
                double start = double.Parse(media.RootElement.GetProperty("format").GetProperty("start_time").GetString()!,
                    CultureInfo.InvariantCulture);
                Check(start > 1, "HLS senkron testi sıfırdan farklı yayın zamanıyla başlamalı.");
                long ticks = (long)Math.Round(start * 90000);
                foreach (string lang in new[] { "tr", "en" })
                {
                    string playlist = "#EXTM3U\n#EXT-X-TARGETDURATION:1\n#EXT-X-PLAYLIST-TYPE:VOD\n";
                    for (int index = 0; index < 5; index++)
                    {
                        string name = $"{lang}-{index}.vtt";
                        string entries = index switch
                        {
                            0 => $"00:00:00.250 --> 00:00:01.100\n{lang} bir\n\n",
                            1 => $"00:00:00.250 --> 00:00:01.100\n{lang} bir\n\n00:00:01.250 --> 00:00:01.800\n{lang} iki\n",
                            _ => ""
                        };
                        await WriteFixture(name, $"WEBVTT\nX-TIMESTAMP-MAP=LOCAL:00:00:00.000,MPEGTS:{ticks}\n\n" + entries);
                        playlist += "#EXTINF:1,\n" + name + "\n";
                    }
                    await WriteFixture(lang + ".m3u8", playlist + "#EXT-X-ENDLIST\n");
                    await WriteFixture("missing-" + lang + ".m3u8",
                        playlist.Replace(lang + "-1.vtt", lang + "-missing.vtt") + "#EXT-X-ENDLIST\n");
                }
            }
            string master = """
                #EXTM3U
                #EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="a",NAME="Türkçe",LANGUAGE="tr",DEFAULT=YES,URI="audio-tr.m3u8"
                #EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="a",NAME="English",LANGUAGE="en",URI="audio-en.m3u8"
                #EXT-X-MEDIA:TYPE=SUBTITLES,GROUP-ID="s",NAME="Türkçe",LANGUAGE="tr",URI="tr.m3u8"
                #EXT-X-MEDIA:TYPE=SUBTITLES,GROUP-ID="s",NAME="English",LANGUAGE="en",URI="en.m3u8"
                #EXT-X-STREAM-INF:BANDWIDTH=500000,RESOLUTION=320x180,CODECS="avc1.64001f,mp4a.40.2",AUDIO="a",SUBTITLES="s"
                video.m3u8
                """;
            await WriteFixture("master.m3u8", master);
            await Ffmpeg(["-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=2", "-c:a", "aac",
                "-pes_payload_size", "0", "-f", "mpegts", "selected/audio-duplicate.ts"]);
            string duplicateFile = Path.Combine(source, "selected", "audio-duplicate.ts");
            byte[] duplicate = await File.ReadAllBytesAsync(duplicateFile, token);
            int[] timestamps = Enumerable.Range(0, duplicate.Length / 188).Select(packet => packet * 188)
                .Where(offset => duplicate[offset] == 0x47 && (duplicate[offset + 1] & 0x40) != 0 && (duplicate[offset + 3] & 0x10) != 0)
                .Select(offset => offset + 4 + ((duplicate[offset + 3] & 0x20) != 0 ? 1 + duplicate[offset + 4] : 0))
                .Where(offset => offset + 14 < duplicate.Length && duplicate.AsSpan(offset, 3).SequenceEqual(new byte[] { 0, 0, 1 }) &&
                    (duplicate[offset + 3] & 0xe0) == 0xc0 && (duplicate[offset + 7] & 0xc0) == 0x80)
                .Take(2).Select(offset => offset + 9).ToArray();
            Check(timestamps.Length == 2, "Test için iki AAC zaman damgası bulunamadı.");
            Array.Copy(duplicate, timestamps[0], duplicate, timestamps[1], 5);
            await File.WriteAllBytesAsync(duplicateFile, duplicate, token);
            await WriteFixture("audio-duplicate.m3u8", "#EXTM3U\n#EXT-X-TARGETDURATION:2\n#EXTINF:2,\naudio-duplicate.ts\n#EXT-X-ENDLIST\n");
            await WriteFixture("master-duplicate.m3u8", master.Replace("URI=\"audio-tr.m3u8\"", "URI=\"audio-duplicate.m3u8\""));
            var corrected = Job("selected/master-duplicate.m3u8", StreamManifest.Hls, "duplicate-audio.mp4");
            corrected.VideoHeight = 180;
            corrected.HlsVideoPlaylist = server.Base + "selected/video.m3u8";
            corrected.HlsAudioPlaylist = server.Base + "selected/audio-duplicate.m3u8";
            bool retriedDts = false;
            corrected.PropertyChanged += (_, _) => retriedDts |= corrected.TransferStage == "Ses zaman damgaları düzenleniyor";
            await engine.RunStreamAsync(corrected, tools, token, () => { });
            Check(retriedDts && corrected.Status == "Tamamlandı" && File.Exists(corrected.FinalPath), "HLS ses DTS çakışması düzeltilmedi.");
            using (var repaired = await ProbeAsync(corrected.FinalPath, "stream=index,codec_type,codec_name:packet=stream_index,dts", packets:true))
            {
                var aac = repaired.RootElement.GetProperty("streams").EnumerateArray().Single(stream => stream.GetProperty("codec_type").GetString() == "audio");
                int index = aac.GetProperty("index").GetInt32();
                var dts = repaired.RootElement.GetProperty("packets").EnumerateArray().Where(packet => packet.GetProperty("stream_index").GetInt32() == index)
                    .Select(packet => packet.GetProperty("dts").GetInt64()).ToArray();
                Check(aac.GetProperty("codec_name").GetString() == "aac" && dts.Length >= 90 && dts.Zip(dts.Skip(1)).All(pair => pair.First < pair.Second),
                    "Düzeltilen sesin paketleri veya zaman sırası geçersiz.");
            }
            Console.WriteLine("PASS Aynı DTS taşıyan HLS AAC paketleri yeniden kodlanmadan MP4'e yazıldı");
            await WriteFixture("missing-master.m3u8", master.Replace("URI=\"en.m3u8\"", "URI=\"missing-en.m3u8\""));
            var hls = await SelectedJob("master.m3u8", StreamManifest.Hls, "hls-selected.mkv");
            await engine.RunStreamAsync(hls, tools, token, () => { });
            await AssertTracksAsync(hls, [0.25, 1.25]);
            await SeparateAsync("master.m3u8", StreamManifest.Hls);
            var missingHls = await SelectedJob("missing-master.m3u8", StreamManifest.Hls, "hls-subs-missing.mkv");
            await ExpectAsync<HttpRequestException>(() => engine.RunStreamAsync(missingHls, tools, token, () => { }));
            Check(missingHls.Status != "Tamamlandı" && missingHls.Percent < 100 && missingHls.FinalPath.Length == 0 &&
                !File.Exists(Path.Combine(downloads, missingHls.FileName)), "Eksik HLS altyazısı ile çıktı yayımlandı.");
            Console.WriteLine("PASS HLS iki ses, iki WebVTT parçası, MPEGTS zaman eşlemesi ve 404 altyazıda yayın engeli");
            var audioList = await File.ReadAllTextAsync(Path.Combine(source, "selected", "audio-tr.m3u8"), token);
            await WriteFixture("audio-rounded.m3u8", new System.Text.RegularExpressions.Regex(@"#EXTINF:[0-9.]+,")
                .Replace(audioList, "#EXTINF:4.500000,", 1));
            var sparse = await File.ReadAllTextAsync(Path.Combine(source, "selected", "tr.m3u8"), token);
            sparse = sparse[..sparse.IndexOf("#EXTINF:1,\ntr-2.vtt", StringComparison.Ordinal)] + "#EXT-X-ENDLIST\n";
            await WriteFixture("tr-sparse.m3u8", sparse);
            await WriteFixture("offset-master.m3u8", master.Replace("audio-tr.m3u8", "audio-rounded.m3u8").Replace("tr.m3u8\"", "tr-sparse.m3u8\""));
            await WriteFixture("page.vtt", "WEBVTT\n\n00:00:00.250 --> 00:00:00.800\nPage one\n\n00:00:01.250 --> 00:00:01.900\nPage two\n");
            foreach (string container in new[] { "mkv", "mp4" })
            {
                var job = await SelectedJob("offset-master.m3u8", StreamManifest.Hls, "offset." + container, container);
                string address = server.Base + "selected/page.vtt";
                var sidecar = new PageSubtitle("page:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(address))).ToLowerInvariant(),
                    address, "Page captions", "en");
                job.SelectedMediaTracks = job.SelectedMediaTracks! with
                { Subtitles = [job.SelectedMediaTracks!.Subtitles[0], sidecar.Id], External = [sidecar] };
                Protocol.Validate(new("download-stream", job.Url, Mime:job.StreamMime, Height:job.VideoHeight,
                    RequestId:Guid.NewGuid().ToString(), Container:container, StreamKey:job.StreamKey, MediaTracks:job.SelectedMediaTracks));
                await engine.RunStreamAsync(job, tools, token, () => { });
                if (container == "mkv") await AssertTracksAsync(job, [0.25, 1.25]);
                using var probe = await ProbeAsync(job.FinalPath, "stream=codec_type,codec_name");
                var captions = probe.RootElement.GetProperty("streams").EnumerateArray()
                    .Where(stream => stream.GetProperty("codec_type").GetString() == "subtitle").ToArray();
                Check(captions.Length == 2 && captions.All(item => item.GetProperty("codec_name").GetString() ==
                    (container == "mkv" ? "subrip" : "mov_text")), "İstenen biçimde altyazılar bulunamadı.");
            }
            Console.WriteLine("PASS HLS farklı liste süreleri, kısa WebVTT listesi ve oynatıcı altyazısı MKV ve MP4 olarak doğrulandı");

            await Ffmpeg(["-i", "original.mp4", "-f", "lavfi", "-i", "sine=frequency=660:sample_rate=48000",
                "-map", "0:v:0", "-map", "0:a:0", "-map", "1:a:0", "-t", "5", "-c:v", "copy", "-c:a", "aac",
                "-metadata:s:a:0", "language=tr", "-metadata:s:a:1", "language=en",
                "-f", "dash", "-seg_duration", "1", "-adaptation_sets", "id=0,streams=0 id=1,streams=1 id=2,streams=2",
                "selected/base.mpd"]);
            string manifest = await File.ReadAllTextAsync(Path.Combine(source, "selected/base.mpd"), token);
            string subtitles = """
                <AdaptationSet id="3" mimeType="text/vtt" lang="tr"><Label>Türkçe</Label><Representation id="tur-sub" bandwidth="1000"><BaseURL>dash-tr.vtt</BaseURL></Representation></AdaptationSet>
                <AdaptationSet id="4" mimeType="application/ttml+xml" lang="en"><Label>English</Label><Representation id="eng-sub" bandwidth="1000"><BaseURL>dash-en.ttml</BaseURL></Representation></AdaptationSet>
                """;
            await WriteFixture("tracks.mpd", manifest.Replace("</Period>", subtitles + "</Period>"));
            await WriteFixture("dash-tr.vtt", "WEBVTT\n\n00:00:00.250 --> 00:00:00.800\nbir\n\n00:00:01.250 --> 00:00:01.900\niki\n");
            await WriteFixture("dash-en.ttml", """
                <tt xmlns="http://www.w3.org/ns/ttml"><body><div>
                <p begin="250ms" end="800ms">one</p><p begin="1.250s" end="1.900s">two</p>
                </div></body></tt>
                """);
            var dash = await SelectedJob("tracks.mpd", StreamManifest.Dash, "dash-selected.mkv");
            await engine.RunStreamAsync(dash, tools, token, () => { });
            await AssertTracksAsync(dash, [0.25, 1.25]);
            await SeparateAsync("tracks.mpd", StreamManifest.Dash);
            await WriteFixture("tracks-missing.mpd", manifest.Replace("</Period>",
                subtitles.Replace("dash-en.ttml", "dash-missing.ttml") + "</Period>"));
            var missingDash = await SelectedJob("tracks-missing.mpd", StreamManifest.Dash, "dash-subs-missing.mkv");
            await ExpectAsync<HttpRequestException>(() => engine.RunStreamAsync(missingDash, tools, token, () => { }));
            Check(missingDash.Status != "Tamamlandı" && missingDash.Percent < 100 && missingDash.FinalPath == "" &&
                !File.Exists(Path.Combine(downloads, missingDash.FileName)), "Eksik DASH altyazısı ile çıktı yayımlandı.");
            Console.WriteLine("PASS DASH iki ses, WebVTT ve TTML altyazılarının MKV zaman damgaları ve 404 altyazıda yayın engeli");

            if (youtubeFixture)
            {
                string fakeTools = Path.Combine(root, "TestAraclar");
                string asset = Path.Combine(source, "selected", "youtube-av.mkv");
                await Ffmpeg(["-i", dash.FinalPath, "-map", "0:v", "-map", "0:a", "-c", "copy", asset]);
                Environment.SetEnvironmentVariable("BIYOM_YOUTUBE_TEST_MEDIA", asset);
                var youtube = YoutubeJob("BiyomSubs01");
                var catalog = await YoutubeTools.InspectAsync(fakeTools, youtube.Url, token);
                var group = catalog.TrackGroups!.Single(group => group.Id == "separate");
                Check(group.Subtitles.Select(track => track.Automatic).SequenceEqual([false, true]) &&
                    group.Subtitles.All(track => track.Language == "tr"), "YouTube otomatik altyazı etiketi kayboldu.");
                await YoutubeDownload.RunAsync(youtube, fakeTools, token, () => { });
                await AssertTracksAsync(youtube, [0.25, 1.25]);
                using var report = await ProbeAsync(youtube.FinalPath, "stream=codec_type:stream_tags=title");
                Check(report.RootElement.GetProperty("streams").EnumerateArray()
                    .Count(stream => stream.TryGetProperty("tags", out var tags) &&
                        tags.TryGetProperty("title", out var title) && title.GetString()!.Contains("Otomatik")) == 1,
                    "Otomatik altyazı dosya içinde etiketlenmedi.");
                var missing = YoutubeJob("BiyomSubs02");
                await ExpectAsync<InvalidDataException>(() => YoutubeDownload.RunAsync(missing, fakeTools, token, () => { }));
                Check(missing.FinalPath == "" && missing.Status != "Tamamlandı" && !File.Exists(Path.Combine(downloads, missing.FileName)),
                    "Eksik otomatik altyazıyla YouTube dosyası yayımlandı.");
                Console.WriteLine("PASS YouTube iki ses, aynı dilde normal/otomatik altyazı, MKV zaman damgaları ve eksik altyazı kontrolü");
            }

            async Task SeparateAsync(string playlist, string mime)
            {
                var sound = await SelectedJob(playlist, mime, "sound.mka");
                int before = server.Count("/selected/video0.ts");
                sound.Container = "mka";
                sound.SelectedMediaTracks = new([sound.SelectedMediaTracks!.Audio[1]], []);
                await VerifySeparateAsync(sound, "audio");
                if (mime == StreamManifest.Hls)
                    Check(server.Count("/selected/video0.ts") == before, "Ayrı ses indirilirken video parçası istendi.");
                var caption = await SelectedJob(playlist, mime, "caption.srt");
                caption.Container = "srt";
                caption.SelectedMediaTracks = new([], [caption.SelectedMediaTracks!.Subtitles[0]]);
                await VerifySeparateAsync(caption, "subtitle");
                var text = await File.ReadAllTextAsync(caption.FinalPath, token);
                Check(text.Contains("00:00:00,250") && text.Contains("00:00:01,250"), "Ayrı altyazı zaman çizgisi kaydı.");
                Console.WriteLine("PASS Ayrı MKA ses ve senkronlu SRT altyazı: " + mime);
            }

            async Task VerifySeparateAsync(DownloadJob job, string kind)
            {
                Protocol.Validate(new("download-stream", job.Url, Mime:job.StreamMime, Height:job.VideoHeight, Container:job.Container,
                    RequestId:Guid.NewGuid().ToString(), StreamKey:job.StreamKey, MediaTracks:job.SelectedMediaTracks));
                await engine.RunStreamAsync(job, tools, token, () => { });
                using var report = await ProbeAsync(job.FinalPath, "stream=codec_type");
                Check(job.Status == "Tamamlandı" && report.RootElement.GetProperty("streams").EnumerateArray().Single()
                    .GetProperty("codec_type").GetString() == kind, "Ayrı dosyada beklenen parça yok.");
            }

            DownloadJob YoutubeJob(string id) => new()
            {
                Youtube = true, Url = "https://www.youtube.com/watch?v=" + id, Folder = downloads,
                FileName = id + ".mkv", Container = "mkv", VideoHeight = 180, VideoId = "video", AudioId = "audio-tr",
                SelectedMediaTracks = new(["audio-tr", "audio-en"], ["manual:tr", "auto:tr"])
            };

            Task WriteFixture(string name, string content) =>
                File.WriteAllTextAsync(Path.Combine(source, "selected", name), content, token);

            async Task<DownloadJob> SelectedJob(string name, string mime, string output, string container = "mkv")
            {
                var job = Job("selected/" + name, mime, output);
                job.Container = container;
                var reply = await InspectBridgeAsync(new("inspect-stream", job.Url, Mime:mime));
                Check(reply.Ok, reply.Message);
                var option = reply.Options!.First(option => option.Container == container && option.TrackGroup.Length > 0);
                var group = reply.TrackGroups!.Single(group => group.Id == option.TrackGroup);
                Check(group.Audio.Length == 2 && group.Subtitles.Length == 2, "Ses veya altyazı listesi eksik.");
                job.VideoHeight = option.Height;
                job.StreamKey = option.StreamKey;
                job.SelectedMediaTracks = new(group.Audio.Select(track => track.Id).ToArray(), group.Subtitles.Select(track => track.Id).ToArray());
                Protocol.Validate(new("download-stream", job.Url, Mime:mime, Height:job.VideoHeight,
                    RequestId:Guid.NewGuid().ToString(), Container:container, StreamKey:job.StreamKey, MediaTracks:job.SelectedMediaTracks));
                return job;
            }
        }

        async Task AssertTracksAsync(DownloadJob job, double[] times)
        {
            await VerifyOutputAsync(job);
            using var probe = await ProbeAsync(job.FinalPath,
                "stream=index,codec_type:stream_tags=language,title:packet=stream_index,pts_time", packets: true);
            var streams = probe.RootElement.GetProperty("streams").EnumerateArray().ToArray();
            string Language(JsonElement stream) => stream.GetProperty("tags").GetProperty("language").GetString()!;
            Check(streams.Where(stream => stream.GetProperty("codec_type").GetString() == "audio")
                .Select(Language).Order().SequenceEqual(new[] { "eng", "tur" }), "Ses dil etiketleri eksik.");
            var captions = streams.Where(stream => stream.GetProperty("codec_type").GetString() == "subtitle").ToArray();
            Check(captions.Length == 2, "Altyazı parçaları dosyaya gömülmedi.");
            var packets = probe.RootElement.GetProperty("packets").EnumerateArray().ToArray();
            int video = streams.Single(stream => stream.GetProperty("codec_type").GetString() == "video").GetProperty("index").GetInt32();
            double videoStart = packets.Where(packet => packet.GetProperty("stream_index").GetInt32() == video)
                .Min(packet => double.Parse(packet.GetProperty("pts_time").GetString()!, CultureInfo.InvariantCulture));
            foreach (var caption in captions)
            {
                int index = caption.GetProperty("index").GetInt32();
                double[] actual = packets.Where(packet => packet.GetProperty("stream_index").GetInt32() == index)
                    .Select(packet => double.Parse(packet.GetProperty("pts_time").GetString()!, CultureInfo.InvariantCulture) - videoStart).ToArray();
                Check(actual.Length == times.Length && actual.Zip(times).All(pair => Math.Abs(pair.First - pair.Second) <= .025),
                    $"{Language(caption)} altyazı zamanları: {string.Join(", ", actual)}.");
            }
        }

        async Task<JsonDocument> ProbeAsync(string file, string entries, bool packets = false)
        {
            var start = new ProcessStartInfo(YoutubeTools.Tool(tools, "ffprobe")) { WorkingDirectory = source,
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (string argument in (string[])["-v", "error", "-show_entries", entries, ..(packets ? new[] { "-show_packets" } : []),
                "-of", "json", file]) start.ArgumentList.Add(argument);
            using var process = Process.Start(start)!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync(token);
            Check(process.ExitCode == 0, await stderr);
            return JsonDocument.Parse(await stdout);
        }

        async Task VerifyLiveHlsAsync()
        {
            foreach (var (folder, manifest) in new[] { ("ts", "child.m3u8"), ("fmp4", "media.m3u8") })
            {
                string[] sourceLines = await File.ReadAllLinesAsync(Path.Combine(source, folder, manifest), token);
                var segments = sourceLines.Select((line, index) => (line, index))
                    .Where(item => item.line.StartsWith("#EXTINF:", StringComparison.Ordinal))
                    .Select(item =>
                    {
                        int end = Array.FindIndex(sourceLines, item.index + 1, line => !line.StartsWith('#') && line.Length > 0);
                        return string.Join('\n', sourceLines[item.index..(end + 1)]);
                    }).ToArray();
                string? header = sourceLines.FirstOrDefault(line => line.StartsWith("#EXT-X-MAP:", StringComparison.Ordinal));
                int before = server.Ranges;
                int[] previous = Enumerable.Range(0, 5).Select(index => server.Count($"/ts/part{index}.ts")).ToArray();
                string live = $"/{folder}/record-live.m3u8";
                server.SetPlaylist(live, Window(0, 0), Window(0, 2), Window(1, 2), Window(2, 2), Window(3, 2, ended:true));

                string browserAddress = live[1..];
                if (folder == "ts")
                {
                    browserAddress = "ts/live-master.m3u8";
                    await File.WriteAllTextAsync(Path.Combine(source, browserAddress), """
                        #EXTM3U
                        #EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="langs",NAME="Turkish",URI="unused-audio.m3u8"
                        #EXT-X-STREAM-INF:BANDWIDTH=1100000,RESOLUTION=1280x720,AUDIO="langs"
                        unused-hd.m3u8
                        #EXT-X-STREAM-INF:BANDWIDTH=450000,RESOLUTION=320x180
                        record-live.m3u8
                        """, token);
                }

                var job = LiveJob(browserAddress, $"live-{folder}.mkv");
                await engine.RunLiveRecordingAsync(job, tools, token, () => { });
                await VerifyOutputAsync(job);
                Check(server.Count(live) == 5, "Yayın penceresi beklenen sırada yenilenmedi.");
                Check(server.Count($"/{folder}/future-part.m4s") == 0, "Henüz tamamlanmamış LL-HLS parçası istendi.");
                if (folder == "ts")
                {
                    Check(server.Count("/ts/unused-hd.m3u8") == 0 && server.Count("/ts/unused-audio.m3u8") == 0,
                        "Ayrı sesli HLS kalitesi seçildi.");
                    Check(Enumerable.Range(0, 5).All(index => server.Count($"/ts/part{index}.ts") - previous[index] == 1),
                        "Kayan listede aynı medya parçası yeniden istendi.");
                }
                else Check(server.Ranges - before == 6, "fMP4 başlangıç parçası veya medya aralığı yeniden istendi.");

                string gap = $"/{folder}/record-gap.m3u8";
                server.SetPlaylist(gap, Window(0, 2), Window(3, 2, ended:true));
                var lost = LiveJob(gap[1..], $"live-gap-{folder}.mkv");
                await ExpectAsync<InvalidDataException>(() => engine.RunLiveRecordingAsync(lost, tools, token, () => { }));
                Check(lost.Status != "Tamamlandı" && lost.FinalPath.Length == 0, "Sıra atlayan kayıt yayımlandı.");

                string early = $"/{folder}/record-early.m3u8";
                server.SetPlaylist(early, Window(0, 2), Window(1, 2, ended:true));
                var shortJob = LiveJob(early[1..], $"live-short-{folder}.mkv");
                await ExpectAsync<InvalidDataException>(() => engine.RunLiveRecordingAsync(shortJob, tools, token, () => { }));
                Check(shortJob.Status != "Tamamlandı" && shortJob.FinalPath.Length == 0, "Erken biten canlı kayıt yayımlandı.");

                Console.WriteLine($"PASS Canlı HLS {folder}, kayan liste, tekil parçalar ve eksik kayıt denetimi");

                string Window(int start, int count, bool ended = false) =>
                    "#EXTM3U\n#EXT-X-VERSION:9\n#EXT-X-TARGETDURATION:1\n#EXT-X-MEDIA-SEQUENCE:" + (700 + start) + "\n" +
                    (header is null ? "" : header + "\n") + string.Join('\n', segments.Skip(start).Take(count)) + "\n" +
                    (ended ? "#EXT-X-ENDLIST\n" : "#EXT-X-PART:DURATION=0.333,URI=\"future-part.m4s\"\n");
            }

            DownloadJob LiveJob(string path, string file)
            {
                var job = Job(path, StreamManifest.Hls, file);
                job.Container = "mkv";
                job.RecordingSeconds = 5;
                return job;
            }
        }

        async Task VerifyEmbeddedCaptionsAsync()
        {
            const string master = """
                #EXTM3U
                #EXT-X-VERSION:7
                #EXT-X-MEDIA:TYPE=CLOSED-CAPTIONS,GROUP-ID="cc",NAME="English",LANGUAGE="en",INSTREAM-ID="CC1"
                #EXT-X-MEDIA:TYPE=CLOSED-CAPTIONS,GROUP-ID="cc",NAME="Digital",LANGUAGE="en",INSTREAM-ID="SERVICE1"
                #EXT-X-MEDIA:TYPE=CLOSED-CAPTIONS,GROUP-ID="cc",NAME="Missing service",LANGUAGE="en",INSTREAM-ID="SERVICE63"
                #EXT-X-MEDIA:TYPE=CLOSED-CAPTIONS,GROUP-ID="other",NAME="Unlinked",INSTREAM-ID="CC4"
                #EXT-X-STREAM-INF:BANDWIDTH=700000,RESOLUTION=320x180,FRAME-RATE=25,CODECS="avc1.64001f",CLOSED-CAPTIONS="cc"
                %PLAYLIST%
                """;
            foreach (string kind in new[] { "608", "708" })
            {
                string segment = $"reference-{kind}.ts";
                File.Copy(Path.Combine(root, segment), Path.Combine(source, "selected", segment));
                string child = $"cea-{kind}-child.m3u8";
                await File.WriteAllTextAsync(Path.Combine(source, "selected", child),
                    $"#EXTM3U\n#EXT-X-TARGETDURATION:120\n#EXTINF:120,\n{segment}\n#EXT-X-ENDLIST\n", token);
                string name = $"cea-{kind}.m3u8";
                await File.WriteAllTextAsync(Path.Combine(source, "selected", name), master.Replace("%PLAYLIST%", child), token);
                var job = Job("selected/" + name, StreamManifest.Hls, $"closed-{kind}.srt");
                job.Container = "srt";
                var reply = await InspectBridgeAsync(new("inspect-stream", job.Url, Mime:StreamManifest.Hls, Provider:"biyom"));
                Check(reply.Ok, reply.Message);
                var option = reply.Options!.First();
                var tracks = reply.TrackGroups!.Single(group => group.Id == option.TrackGroup).Subtitles;
                Check(tracks.Length == 3 && tracks.All(track => track.StandaloneOnly && track.Language == "en"),
                    "HLS CEA bildirimleri yanlış eşleştirildi.");
                job.StreamKey = option.StreamKey;
                job.VideoHeight = option.Height;
                string service = kind == "608" ? "CC1" : "SERVICE1";
                job.SelectedMediaTracks = new([], [tracks.Single(track => track.Label.EndsWith(" " + service)).Id]);
                await engine.RunStreamAsync(job, tools, token, () => { });
                string result = await File.ReadAllTextAsync(job.FinalPath, token);
                Check(job.Status == "Tamamlandı" && result.Contains(" --> "), $"CEA-{kind} çıktısı oluşmadı.");

                var missing = Job("selected/" + name, StreamManifest.Hls, $"missing-cea-{kind}.srt");
                missing.Container = "srt"; missing.StreamKey = option.StreamKey; missing.VideoHeight = option.Height;
                missing.SelectedMediaTracks = new([], [tracks.Single(track => track.Label.EndsWith(" SERVICE63")).Id]);
                bool failed = false;
                try { await engine.RunStreamAsync(missing, tools, token, () => { }); }
                catch (IOException) { failed = true; }
                catch (InvalidDataException) { failed = true; }
                Check(failed && missing.Status != "Tamamlandı" && missing.FinalPath == "", "Boş CEA kanalı yayımlandı.");
                Console.WriteLine($"PASS CEA-{kind} {service} ayrı SRT olarak çıkarıldı, boş kanal yayımlanmadı");

                string dash = $"selected/cea-{kind}.mpd";
                await Ffmpeg(["-i", "selected/" + segment, "-map", "0:v:0", "-c:v", "copy", "-tag:v", "avc1",
                    "-init_seg_name", $"cea-{kind}-init.m4s", "-media_seg_name", $"cea-{kind}-$Number$.m4s",
                    "-f", "dash", "-seg_duration", "2", dash]);
                string dashPath = Path.Combine(source, dash);
                var manifest = System.Xml.Linq.XDocument.Load(dashPath);
                var ns = manifest.Root!.Name.Namespace;
                manifest.Descendants(ns + "AdaptationSet").Single().AddFirst(new System.Xml.Linq.XElement(ns + "Accessibility",
                    new System.Xml.Linq.XAttribute("schemeIdUri", $"urn:scte:dash:cc:cea-{kind}:2015"),
                    new System.Xml.Linq.XAttribute("value", kind == "608" ? "CC1=eng" : "1=lang:eng")));
                manifest.Save(dashPath);
                var dashJob = Job(dash, StreamManifest.Dash, $"dash-closed-{kind}.srt");
                dashJob.Container = "srt";
                var dashReply = await InspectBridgeAsync(new("inspect-stream", dashJob.Url, Mime:StreamManifest.Dash, Provider:"biyom"));
                Check(dashReply.Ok, dashReply.Message);
                var dashOption = dashReply.Options!.First();
                var dashTrack = dashReply.TrackGroups!.Single(group => group.Id == dashOption.TrackGroup).Subtitles.Single();
                Check(dashTrack.StandaloneOnly && dashTrack.Language == "eng" && dashTrack.Label.EndsWith(" " + service),
                    "DASH CEA bildirimi eşleştirilmedi.");
                dashJob.StreamKey = dashOption.StreamKey;
                dashJob.VideoHeight = dashOption.Height;
                dashJob.SelectedMediaTracks = new([], [dashTrack.Id]);
                await engine.RunStreamAsync(dashJob, tools, token, () => { });
                string dashResult = await File.ReadAllTextAsync(dashJob.FinalPath, token);
                Check(dashJob.Status == "Tamamlandı" && dashResult.Contains(" --> "), $"DASH CEA-{kind} çıktısı oluşmadı.");
                Console.WriteLine($"PASS DASH CEA-{kind} {service} ayrı SRT olarak çıkarıldı");
            }
        }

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
        private readonly ConcurrentDictionary<string, string[]> playlists = new();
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
        internal void SetPlaylist(string path, params string[] windows) => playlists[path] = windows;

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
                bool live = playlists.TryGetValue(path, out var windows);
                if (!live && !File.Exists(file))
                {
                    await stream.WriteAsync("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), stop.Token);
                    return;
                }

                string type = Path.GetExtension(file) switch
                {
                    ".m3u8" => StreamManifest.Hls, ".mpd" => StreamManifest.Dash, _ => "application/octet-stream"
                };
                byte[] data = live ? Encoding.UTF8.GetBytes(windows![Math.Min(count - 1, windows.Length - 1)]) :
                    await File.ReadAllBytesAsync(file, stop.Token);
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
