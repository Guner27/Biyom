using System.Windows.Automation;
using System.IO;
using System.Net.Http;
using Biyom.Bridge;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

string root = Path.GetFullPath(args.First());
if (args.Contains("--startup-preparation")) { await StartupPreparationSmoke.RunAsync(root); return; }
if (args.Contains("--measure-youtube-startup")) { await StartupPreparationSmoke.MeasureYoutubeAsync(root); return; }
if (args.Contains("--mp3-tags")) { await Mp3TagSmoke.RunAsync(root); return; }
if (args.Contains("--window-focus")) { WindowFocusSmoke.Run(root); return; }
if (args.Contains("--stream-fixtures"))
{
    await NativeStreamSmoke.RunAsync(root, args.Contains("--selected-youtube"), args.Contains("--cea-fixtures"));
    return;
}
string host = Path.Combine(root, "Uygulama", "Kopru", "Biyom.NativeHost.exe");
string app = Path.Combine(root, "Uygulama", "Biyom.exe");
string testRoot = Path.Combine(root, "Biyom.Bridge.Tests", "test-data", Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(testRoot);
string state = Path.Combine(testRoot, "state"), downloads = Path.Combine(testRoot, "downloads");
int passed = 0;
void Check(bool value, string message) { if (!value) throw new Exception(message); }
async Task Verify(string name, Func<Task> run) { await run(); passed++; Console.WriteLine("PASS " + name); }
await Verify("Dil dosyaları uygulama paketinde bulunur", () =>
{
    string languages = Path.Combine(root, "Uygulama", "Languages");
    foreach (string code in new[] { "tr", "en", "de", "fr", "es" })
        Check(File.Exists(Path.Combine(languages, code + ".json")), $"Dil dosyası paketlenmedi: {code}");
    using var translations = File.OpenRead(Path.Combine(languages, "en.json"));
    using var dictionary = JsonDocument.Parse(translations);
    Check(dictionary.RootElement.GetProperty("strings").GetProperty("Güncellemeleri denetle").GetString() == "Check for updates",
        "İngilizce güncelleme metni eksik.");
    return Task.CompletedTask;
});
async Task<BridgeReply> Native(BrowserRequest? request = null, string? origin = null, byte[]? raw = null, int waitSeconds = 22, byte[]? image = null)
{
    var start = new ProcessStartInfo(host) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
    start.ArgumentList.Add(origin ?? ExtensionIdentity.Origin);
    start.Environment["AKIS_DATA_HOME"] = state; start.Environment["AKIS_DOWNLOAD_HOME"] = downloads;
    using var process = Process.Start(start)!;
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(waitSeconds));
    if (raw != null) await process.StandardInput.BaseStream.WriteAsync(raw, timeout.Token);
    else await Protocol.WriteAsync(process.StandardInput.BaseStream, request ?? new("ping"), timeout.Token);
    if (image is not null)
    {
        foreach (var chunk in image.Chunk(BrowserImage.ChunkBytes))
            await Protocol.WriteAsync(process.StandardInput.BaseStream, new BrowserImageChunk(chunk), timeout.Token);
    }
    process.StandardInput.Close();
    var reply = await Protocol.ReadAsync<BridgeReply>(process.StandardOutput.BaseStream, timeout.Token);
    await process.WaitForExitAsync(timeout.Token);
    Check(process.ExitCode == 0, "Native host beklenmeyen çıkış kodu.");
    return reply;
}

async Task<AutomationElement> FindControl(string id)
{
    for (int attempt = 0; attempt < 100; attempt++)
    {
        foreach (var candidate in Process.GetProcessesByName("Biyom"))
        {
            using (candidate)
            {
                if (candidate.HasExited || !string.Equals(candidate.MainModule?.FileName, app, StringComparison.OrdinalIgnoreCase)) continue;
                var pid = new PropertyCondition(AutomationElement.ProcessIdProperty, candidate.Id);
                var selector = new PropertyCondition(AutomationElement.AutomationIdProperty, id);
                foreach (AutomationElement window in AutomationElement.RootElement.FindAll(TreeScope.Children, pid))
                {
                    var control = window.FindFirst(TreeScope.Element | TreeScope.Descendants, selector);
                    if (control?.Current.IsEnabled == true) return control;
                }
            }
        }
        await Task.Delay(100);
    }
    throw new Exception("İndirme penceresi denetimi bulunamadı: " + id);
}

async Task ClickControl(string id) =>
    ((InvokePattern)(await FindControl(id)).GetCurrentPattern(InvokePattern.Pattern)).Invoke();

if (args.Length == 3 && args[1] == "--browser-dialog" && args[2] is "ConfirmDownload" or "CancelDownload")
{
    await ClickControl(args[2]);
    return;
}

AutomationElement? ApplicationWindow(int pid, string id)
{
    var selector = new AndCondition(new PropertyCondition(AutomationElement.ProcessIdProperty, pid),
        new PropertyCondition(AutomationElement.AutomationIdProperty, id));
    return AutomationElement.RootElement.FindFirst(TreeScope.Children, selector);
}

void CloseTransferWindows(int pid)
{
    foreach (string id in new[] { "TransferProgressWindow", "DownloadCompletedWindow" })
        while (ApplicationWindow(pid, id) is { } window)
            ((WindowPattern)window.GetCurrentPattern(WindowPattern.Pattern)).Close();
}

async Task<BridgeReply> Approve(BrowserRequest request)
{
    var pending = Native(request);
    await ClickControl("ConfirmDownload");
    return await pending;
}
await Verify("Chrome/Edge native mesaj çerçevesi ve ping", async () => Check((await Native()).Ok, "Köprü hazır değil."));
await Verify("Önceki Biyom uzantısı yerel köprüye bağlanabilir", async () =>
    Check((await Native(origin: ExtensionIdentity.LegacyOrigin)).Ok, "Eski uzantı kimliği kayboldu."));
await Verify("Başka eklenti kimliğini reddetme", async () => Check(!(await Native(origin: "chrome-extension://not-allowed/")).Ok, "İzinsiz origin kabul edildi."));
await Verify("Büyük native iletiyi reddetme", async () => Check(!(await Native(raw: [255,255,255,127])).Ok, "Büyük çerçeve kabul edildi."));
await Verify("Eksik native çerçeveyi reddetme", async () => Check(!(await Native(raw: [20,0,0,0,123])).Ok, "Eksik çerçeve kabul edildi."));
await Verify("Yerel dosya indirme isteğini reddetme", async () =>
    Check(!(await Native(new("download", "file:///C:/test.webm", "test", "video/webm", Guid.NewGuid().ToString()))).Ok, "Yerel dosya URL kabul edildi."));
await Verify("HLS isteğini reddetme", async () =>
    Check(!(await Native(new("download", "https://example.test/video.m3u8", "test", "video/mp4", Guid.NewGuid().ToString()))).Ok, "HLS kabul edildi."));

await Verify("YouTube kalite listesini filtreleme ve sıralama", () => {
    var options=YoutubeTools.ParseOptions("""{"formats":[{"height":360,"vcodec":"avc1"},{"height":1080,"vcodec":"vp9"},{"height":1080,"vcodec":"av01"},{"height":2160,"vcodec":"av01","has_drm":true},{"height":720,"vcodec":"none"}]}""");
    Check(options.Video.Select(o=>o.Height).SequenceEqual(new[]{1080,360}),"Kalite listesi yanlış.");
    return Task.CompletedTask;
});
await Verify("MP3 seçenekleri açık bir ses kaynağı olduğunda listelenir", () => {
    var available = YoutubeTools.ParseOptions("""{"formats":[{"vcodec":"none","acodec":"opus"}]}""");
    var unavailable = YoutubeTools.ParseOptions("""{"formats":[{"vcodec":"none","acodec":"opus","has_drm":true},{"height":720,"vcodec":"vp9","acodec":"none"}]}""");
    Check(available.Video.Length == 0 && available.AudioBitrates.SequenceEqual([320, 256, 128]), "Sadece ses kaynağı listelenmedi.");
    Check(unavailable.AudioBitrates.Length == 0, "İndirilebilir ses yokken MP3 seçeneği oluşturuldu.");
    return Task.CompletedTask;
});
await Verify("YouTube Music orijinal sesi ve parça bilgilerini ayırır", () =>
{
    const string url = "https://music.youtube.com/watch?v=BiyomSong01";
    var result = YoutubeTools.ParseOptions("""
        {"title":"Video başlığı","track":"Parça","artist":"Sanatçı","album":"Albüm","release_year":2024,
         "thumbnail":"https://lh3.googleusercontent.com/cover",
         "formats":[
            {"format_id":"139","ext":"m4a","vcodec":"none","acodec":"mp4a.40.5","abr":48},
            {"format_id":"140","ext":"m4a","vcodec":"none","acodec":"mp4a.40.2","abr":129.7,"filesize":100000},
            {"format_id":"251","ext":"webm","vcodec":"none","acodec":"opus","abr":132},
            {"format_id":"999","ext":"webm","vcodec":"none","acodec":"opus","abr":300,"has_drm":true},
            {"format_id":"43","ext":"webm","vcodec":"vp9","acodec":"opus","height":360}]}
        """, music: true);
    Check(result.Video.Length == 0 && result.AudioBitrates.SequenceEqual([320, 256, 128]), "Müzik panelinde ses seçenekleri eksik.");
    VerifyMusic(result.Music);
    Check(result.SourceAudio is { Length: 2 } && result.SourceAudio.Any(a => a is { Container: "m4a", AudioId: "140", Bitrate: 130, Bytes: 100000 }) &&
        result.SourceAudio.Any(a => a is { Container: "webm", AudioId: "251", Codec: "Opus" }), "Özgün ses listesi hatalı.");
    var original = new BrowserRequest("download-youtube", url, RequestId: Guid.NewGuid().ToString(), Container: "webm", AudioId: "251");
    Protocol.Validate(original);
    var mp3 = original with { Container = "mp3", AudioBitrate = 320, AudioId = "", Music = result.Music };
    Protocol.Validate(mp3);
    Check(YoutubeTools.FormatSelector(0, "webm", audioId: "251") == """ba[format_id="251"][ext=webm]""",
        "Seçilen özgün sesin biçimi değişti.");
    foreach (var invalid in new[] { original with { VideoId = "43" }, original with { AudioBitrate = 320 },
        original with { Url = url.Replace("music.", "www.") }, original with { AudioId = "251/140" },
        original with { AudioId = "" }, original with { Height = 360 }, original with { Music = result.Music },
        mp3 with { Music = result.Music! with { Artwork = "https://i.ytimg.com.example.test/cover" } },
        mp3 with { Music = result.Music! with { Year = 10000 } }, mp3 with { Url = url.Replace("music.", "www.") } })
    {
        try { Protocol.Validate(invalid); }
        catch (ArgumentException) { continue; }
        throw new Exception("Geçersiz özgün ses seçimi kabul edildi.");
    }
    return Task.CompletedTask;
});
void VerifyMusic(YoutubeMusicInfo? music) =>
    Check(music is { Title: "Parça", Artist: "Sanatçı", Album: "Albüm", Year: 2024,
        Artwork: "https://lh3.googleusercontent.com/cover" }, "Parça bilgisi eksik.");
await Verify("Geçersiz MP3 bit hızı veya karışık ses ve video seçimi köprüde reddedilir", async () => {
    var request = new BrowserRequest("download-youtube", "https://www.youtube.com/watch?v=BaW_jenozKc",
        RequestId: Guid.NewGuid().ToString(), Container: "mp3", AudioBitrate: 320);
    Check(!(await Native(request with { AudioBitrate = 192 })).Ok, "Geçersiz bit hızı kabul edildi.");
    Check(!(await Native(request with { Height = 720 })).Ok, "MP3 için görüntü seçimi kabul edildi.");
    Check(!(await Native(request with { Height = 720, Container = "mp4" })).Ok, "MP4 için MP3 bit hızı kabul edildi.");
});
await Verify("YouTube sayfa adresi güvenlik sınırı", () => {
    Check(YoutubeTools.IsVideoPage("https://www.youtube.com/watch?v=BaW_jenozKc"),"YouTube kabul edilmedi.");
    Check(!YoutubeTools.IsVideoPage("https://youtube.com.evil.test/watch?v=BaW_jenozKc"),"Sahte alan adı kabul edildi.");
    return Task.CompletedTask;
});
await Verify("DASH için video ve ses parçası, codec, dil ve çıktı biçimi", () =>
{
    var options = YoutubeTools.ParseOptions("""
        {"formats":[{"format_id":"a-1","ext":"m4a","vcodec":"none","acodec":"mp4a.40.2","language":"tr","filesize":524288},
        {"format_id":"v-1","ext":"mp4","height":720,"fps":60,"vcodec":"avc1","acodec":"none","filesize":1572864},
        {"format_id":"korumali","height":2160,"has_drm":true}]}
        """);
    var mp4 = options.Video.Single(option => option.Container == "mp4");
    Check(mp4 is { Height: 720, VideoId: "v-1", AudioId: "a-1" } && mp4.Label.Contains("60 FPS") &&
        mp4.Label.Contains("Türkçe ses") && mp4.Label.Contains("2 MB") && mp4.Label.Contains("H.264 · AAC") &&
        mp4.FrameRate == 60 && mp4.VideoCodec == "avc1" && mp4.HasAudio, "Medya bilgisi veya parça seçimi eksik.");
    Check(YoutubeTools.FormatSelector(720, "mp4", videoId: mp4.VideoId, audioId: mp4.AudioId) ==
        "bv*[format_id=\"v-1\"]+ba[format_id=\"a-1\"]", "Ses ve görüntü seçim komutu yanlış.");
    return Task.CompletedTask;
});
await Verify("Manifest isteğinde referans başlığı kaynakla sınırlı", () =>
{
    const string mime = "application/vnd.apple.mpegurl";
    const string source = "https://player.test/course?id=2#video";
    Check(YoutubeTools.ExtractorArgs(mime, "https://player.test/video/index.m3u8", source)[^1] ==
        "https://player.test/course?id=2", "Aynı sitede referans eksik.");
    Check(YoutubeTools.ExtractorArgs(mime, "https://cdn.test/video/index.m3u8", source)[^1] ==
        "https://player.test/", "Farklı siteye sayfa yolu aktarıldı.");
    Check(!YoutubeTools.ExtractorArgs(mime, "http://cdn.test/video/index.m3u8", source).Contains("--referer"),
        "HTTPS referansı güvensiz bağlantıya aktarıldı.");
    return Task.CompletedTask;
});
await Verify("MP4 Referer alanı ve tarayıcı HLS seçimi protokolde doğrulanır", () =>
{
    var request = new BrowserRequest("download", "https://cdn.test/video.mp4", "Video", "video/mp4",
        Guid.NewGuid().ToString(), Referer:"https://player.test/watch");
    Protocol.Validate(request);
    var preview = new BrowserRequest("download-stream", "https://cdn.test/master.m3u8", "Video", "application/vnd.apple.mpegurl",
        Guid.NewGuid().ToString(), Height:720, Container:"mp4", HlsVideoPlaylist:"https://cdn.test/high.m3u8");
    Protocol.Validate(preview);
    foreach (var invalid in new[] {request with { Referer = "file:///etc/private" },
        request with { Url = "http://cdn.test/video.mp4" }, request with { Mime = "video/webm" },
        preview with { VideoId = "mixed" }, preview with { HlsAudioPlaylist = "file:///etc/private" }})
    {
        try { Protocol.Validate(invalid); throw new Exception("Geçersiz tarayıcı alanı kabul edildi."); }
        catch (ArgumentException) { }
    }
    return Task.CompletedTask;
});
await Verify("MKV/MP4 seçiminde seçilen çözünürlük", () => {
    Check(YoutubeTools.FormatSelector(1080,"mkv").Contains("height=1080"),"Kalite tavanı yok.");
    Check(YoutubeTools.FormatSelector(720,"mp4").Contains("ext=m4a"),"MP4 ses uyumluluğu yok.");
    return Task.CompletedTask;
});
await Verify("Dosya aktarımında oturum aynı HTTPS adresiyle sınırlı", async () =>
{
    var otherSite = await Native(new("offer-file", "https://download.test/a.zip", RequestId: Guid.NewGuid().ToString(),
        SourcePage: "https://other.test/page", Cookie: "fixture=test"));
    var insecure = await Native(new("offer-file", "http://download.test/a.zip", RequestId: Guid.NewGuid().ToString(),
        SourcePage: "http://download.test/page", Cookie: "fixture=test"));
    Check(!otherSite.Ok && !insecure.Ok, "Oturum farklı veya güvensiz adrese kabul edildi.");
});
await using var server = new MediaServer();
if (args.Contains("--dashboard"))
{
    try
    {
        string completedFile = DashboardSmoke.Prepare(state, downloads, server.Url);
        await DashboardSmoke.Run(root, state, downloads, completedFile);
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine(ex);
        Environment.ExitCode = 1;
    }
    return;
}
Process? desktop = null;
try
{
    bool prefetchWindow = args.Contains("--http-prefetch-window");
    if (prefetchWindow)
    {
        Directory.CreateDirectory(state);
        File.WriteAllText(Path.Combine(state, "preferences.json"),
            """{"PrefetchHttpBeforeApproval":true,"OpenProgressOnStart":false,"ShowDownloadCompletion":false}""");
    }
    var start = new ProcessStartInfo(app) { UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden };
    start.Environment["AKIS_DATA_HOME"] = state; start.Environment["AKIS_DOWNLOAD_HOME"] = downloads;
    desktop = Process.Start(start)!;
    await Task.Delay(500);
    if (prefetchWindow)
    {
        string url = server.Url + "prefetch-range.bin";
        foreach (var (name, button) in new[] { ("cancel.bin", "CancelDownload"), ("later.bin", "LaterButton"), ("confirm.bin", "ConfirmDownload") })
        {
            var pending = Native(new BrowserRequest("offer-file", url, RequestId: Guid.NewGuid().ToString(), FileName: name));
            await FindControl("ConfirmDownload");
            int expected = name == "cancel.bin" ? 1 : name == "later.bin" ? 2 : 3;
            for (int n = 0; n < 40 && server.PrefetchRanges.Count < expected; n++) await Task.Delay(100);
            Check(server.PrefetchRanges.Count == expected && server.PrefetchRanges.All(offset => offset == 0),
                "Onaydan önce yalnızca ilk aralık hazırlanmıyor.");
            Check(!Directory.Exists(Path.Combine(state, "Transfers")), "Onaydan önce geçici dosya oluşturuldu.");
            await ClickControl(button);
            var accepted = await pending;
            Check(accepted.Ok == (button != "CancelDownload"), "İndirme onay durumu tutarsız.");
        }
        string path = Path.Combine(downloads, "confirm.bin");
        for (int n = 0; n < 80 && !File.Exists(path); n++) await Task.Delay(100);
        Check(File.Exists(path) && File.ReadAllBytes(path).SequenceEqual(server.PrefetchData) &&
            server.PrefetchRanges.Count(offset => offset == 0) == 3 && server.PrefetchRanges.Contains(Biyom.DownloadEngine.PrefetchLimit),
            "Onaylanan indirme hazır baytları koruyarak tamamlanmadı.");
        Check(!File.Exists(Path.Combine(downloads, "cancel.bin")) && !File.Exists(Path.Combine(downloads, "later.bin")),
            "İptal veya Sonra İndir dosyası yayımlandı.");
        Console.WriteLine("PASS HTTP onay penceresinde ön indirme, İptal, Sonra İndir ve İndir.");
        return;
    }
    var request = new BrowserRequest("download", server.Url + "video.webm", "Test video", "video/webm", Guid.NewGuid().ToString());
    BridgeReply? response = null;
    await Verify("Native host > named pipe > gerçek masaüstü indirme", async () =>
    {
        response = await Approve(request); Check(response.Ok, response.Message);
        var path = Path.Combine(downloads, "Video", "video.webm");
        for (int n = 0; n < 100 && !File.Exists(path); n++) await Task.Delay(100);
        Check(File.Exists(path), "Masaüstü indirme dosyası oluşmadı.");
        Check(SHA256.HashData(File.ReadAllBytes(path)).SequenceEqual(SHA256.HashData(server.Data)), "İndirilen video hash eşleşmedi.");
    });
    await Verify("Aynı isteği ikinci kez indirmeme", async () =>
    {
        var duplicate = await Native(request);
        Check(duplicate.Ok && duplicate.JobId == response!.JobId, "İstek tekrarlandı.");
        Check(Directory.GetFiles(Path.Combine(downloads, "Video"), "*.webm").Length == 1, "Çift dosya oluştu.");
    });
    await Verify("Video yerine dönen HTML yanıtını reddetme", async () =>
    {
        var reply = await Approve(new("download", server.Url + "login.webm", "login", "video/webm", Guid.NewGuid().ToString()));
        Check(reply.Ok, reply.Message);
        for (int n = 0; n < 60; n++)
        {
            var file = Path.Combine(state, "downloads.json");
            if (File.Exists(file) && File.ReadAllText(file).Contains("\"Hata\"")) break;
            await Task.Delay(100);
        }
        Check(!File.Exists(Path.Combine(downloads, "Video", "login.webm")), "HTML video adıyla kaydedildi.");
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(state, "downloads.json")));
        Check(json.RootElement.EnumerateArray().Any(j => j.GetProperty("Status").GetString() == "Hata"), "HTML için hata durumu yok.");
    });
    if(args.Contains("--fake-youtube")) {
        await Verify("YouTube ses ve görüntü toplam ilerlemesi ve birleştirme sonrası bitiş", async () =>
        {
            CloseTransferWindows(desktop.Id);
            const string url = "https://www.youtube.com/watch?v=BiyoMTest01";
            var offer = new BrowserRequest("download-youtube", url, "medya-ilerleme",
                RequestId: Guid.NewGuid().ToString(), Height: 720, Container: "mp4");
            Check((await Approve(offer)).Ok, "Medya görevi eklenmedi.");
            var progress = await FindControl("TransferProgressWindow");
            var overall = await FindControl("OverallProgress");
            await WaitFor(() => overall.TryGetCurrentPattern(RangeValuePattern.Pattern, out var range) &&
                ((RangeValuePattern)range).Current.Value is > 19 and < 21, "Görüntü adımında toplam yüzde ilerlemedi.");
            var parts = await FindControl("TransferPartRows");
            await WaitFor(() => parts.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.NameProperty, "2 / 8 bölüm")) is not null,
                "Medya kaynağının bölüm sayısı gösterilmedi.");
            await WaitFor(() => overall.TryGetCurrentPattern(RangeValuePattern.Pattern, out var range) &&
                ((RangeValuePattern)range).Current.Value is > 79 and < 81, "Görüntü bittiğinde iş erken tamamlandı.");
            var stage = await FindControl("TransferStage");
            await WaitFor(() => stage.Current.Name == "Ses ve görüntü birleştiriliyor", "Birleştirme aşaması gösterilmedi.");
            Check(progress.Current.IsEnabled && ApplicationWindow(desktop.Id, "DownloadCompletedWindow") is null,
                "Bitiş penceresi birleştirme tamamlanmadan açıldı.");
            await FindControl("DownloadCompletedWindow");
            Check(ApplicationWindow(desktop.Id, "TransferProgressWindow") is null, "İlerleme penceresi bitişte kapanmadı.");
            var source = (ValuePattern)(await FindControl("CompletedSource")).GetCurrentPattern(ValuePattern.Pattern);
            var saved = (ValuePattern)(await FindControl("CompletedFile")).GetCurrentPattern(ValuePattern.Pattern);
            Check(source.Current.IsReadOnly && source.Current.Value == url && saved.Current.IsReadOnly &&
                saved.Current.Value == Path.Combine(downloads, "Video", "medya-ilerleme.mp4") && File.Exists(saved.Current.Value),
                "Bitiş penceresinde kaynak veya çıktı yolu eksik.");
            await ClickControl("CloseCompletedDownload");

            async Task WaitFor(Func<bool> condition, string message)
            {
                for (int n = 0; n < 80; n++)
                {
                    if (condition()) return;
                    await Task.Delay(50);
                }
                throw new Exception(message);
            }
        });
        await Verify("YouTube kalite çözümleme - sahte CLI sözleşmesi",async()=>{
            var info=await Native(new("inspect-youtube","https://www.youtube.com/watch?v=BaW_jenozKc"));
            Check(info.Ok && info.Options!.Select(o=>o.Height).SequenceEqual(new[]{720,360}) &&
                info.AudioBitrates!.SequenceEqual([320, 256, 128]), "YouTube seçenekleri hatalı.");
        });
        async Task<string?> ReadMediaOutputAsync(string path)
        {
            for (int attempt = 0; attempt < 80; attempt++)
            {
                try { if (File.Exists(path)) return await File.ReadAllTextAsync(path); }
                catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33) { }
                await Task.Delay(100);
            }
            return null;
        }
        await Verify("YouTube MP3 320, 256 ve 128 kbps ayrı dosyalar ve Müzik klasörü", async () => {
            foreach (int bitrate in new[] { 320, 256, 128 })
            {
                string title = $"audio-{bitrate}";
                var request = new BrowserRequest("download-youtube", "https://www.youtube.com/watch?v=BaW_jenozKc",
                    title, RequestId: Guid.NewGuid().ToString(), Container: "mp3", AudioBitrate: bitrate);
                var reply = await Approve(request);
                Check(reply.Ok, reply.Message);
                string file = Path.Combine(downloads, "Müzik", title + ".mp3");
                Check(await ReadMediaOutputAsync(file) == $"FAKE-MP3-TEST-ONLY-{bitrate}K", "MP3 isteği veya kayıt yeri yanlış.");
            }
        });
        await Verify("YouTube Music iki özgün biçimi Müzik klasörüne aktarıyor", async () =>
        {
            const string url = "https://music.youtube.com/watch?v=BiyomSong01";
            var info = await Native(new("inspect-youtube", url));
            Check(info.Ok && info.SourceAudio is { Length: 2 } && info.AudioBitrates!.SequenceEqual([320, 256, 128]), "Müzik köprü yanıtı eksik.");
            VerifyMusic(info.Music);
            foreach (var (extension, id) in new[] { ("m4a", "140"), ("webm", "251") })
            {
                string title = "orijinal-" + extension;
                var request = new BrowserRequest("download-youtube", url, title, RequestId: Guid.NewGuid().ToString(), Container: extension, AudioId: id);
                Check((await Approve(request)).Ok, "Orijinal ses görevi oluşturulamadı.");
                string file = Path.Combine(downloads, "Müzik", title + "." + extension);
                Check(await ReadMediaOutputAsync(file) == "ORIGINAL-AUDIO-" + id, "Orijinal ses çıktı veya kayıt yeri yanlış.");
            }
        });
        await Verify("YouTube MKV kuyruğu - sahte CLI sözleşmesi",async()=>{
            var request=new BrowserRequest("download-youtube","https://www.youtube.com/watch?v=BaW_jenozKc","youtube-contract",RequestId:Guid.NewGuid().ToString(),Height:720,Container:"mkv");
            var reply=await Approve(request);Check(reply.Ok,reply.Message);
            string file=Path.Combine(downloads, "Video", "youtube-contract.mkv");
            Check(await ReadMediaOutputAsync(file) == "FAKE-MERGE-TEST-ONLY", "CLI çıktısı kuyruğa aktarılmadı.");
        });
    }
    if (args.Contains("--fake-youtube")) {
        await Verify("YouTube ses ve görüntü birleştirme alanı için disk ön kontrolü", async () =>
        {
            var request = new BrowserRequest("download-youtube", "https://www.youtube.com/watch?v=D1skFull_01",
                "disk-on-kontrol", RequestId: Guid.NewGuid().ToString(), Height: 720, Container: "mkv");
            var reply = await Approve(request);
            Check(reply.Ok, reply.Message);
            bool rejected = false;
            string dataFile = Path.Combine(state, "downloads.json");
            for (int n = 0; n < 60; n++)
            {
                if (File.Exists(dataFile))
                {
                    using var data = JsonDocument.Parse(File.ReadAllText(dataFile));
                    rejected = data.RootElement.EnumerateArray().Any(item =>
                        item.GetProperty("BrowserRequestId").GetString() == request.RequestId &&
                        item.GetProperty("Status").GetString() == "Hata" &&
                        item.GetProperty("Error").GetString()!.Contains("boş alan"));
                }
                if (rejected) break;
                await Task.Delay(100);
            }
            Check(rejected && !File.Exists(Path.Combine(downloads, "Video", "disk-on-kontrol.mkv")),
                "Yetersiz disk alanına rağmen medya çıktısı oluşturuldu.");
        });
    }
    if (args.Contains("--browser-image"))
    {
        await Verify("Parçalı blob ve data aktarımı özgün SVG baytlarını ve çalışma klasörünü korur", async () =>
        {
            var image = Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\"><!--" + new string('p', 80000) + "--></svg>");
            var offer = new BrowserRequest("offer-image", "blob:", Mime: "image/svg+xml",
                RequestId: Guid.NewGuid().ToString(), ImageLength: image.Length);
            Check(!(await Native(offer with { Mime = "text/html" })).Ok, "Görsel olmayan MIME kabul edildi.");
            Check(!(await Native(offer with { ImageLength = BrowserImage.MaxBytes + 1 })).Ok, "Boyut sınırı atlandı.");
            Check(!(await Native(offer, image: new byte[80])).Ok, "Eksik görsel kabul edildi.");
            var pending = Native(offer, image: image);
            var name = (ValuePattern)(await FindControl("NameBox")).GetCurrentPattern(ValuePattern.Pattern);
            Check(name.Current.Value == "görsel.svg" && !pending.IsCompleted, "Görsel biçimi veya onay akışı yanlış.");
            await ClickControl("ConfirmDownload");
            var reply = await pending;
            Check(reply.Ok, reply.Message);
            string expected = Path.Combine(downloads, "Görüntü", "görsel.svg");
            string receipt = Path.Combine(state, "Transfers", $".{Guid.Parse(reply.JobId!):N}.biyom-state");
            for (int attempt = 0; attempt < 100 && (!File.Exists(expected) || File.Exists(receipt)); attempt++)
                await Task.Delay(50);
            Check(File.Exists(expected) && File.ReadAllBytes(expected).SequenceEqual(image), "SVG içeriği değişti.");
            Check(!File.Exists(receipt) && !Directory.EnumerateFiles(Path.GetDirectoryName(expected)!, ".*.biyom-*").Any(),
                "İndirme tamamlandıktan sonra çalışma verisi kaldı.");
            CloseTransferWindows(desktop.Id);

            pending = Native(offer with { Url = "data:", RequestId = Guid.NewGuid().ToString() }, image: image);
            await ClickControl("CancelDownload");
            Check(!(await pending).Ok && !Directory.EnumerateFiles(Path.Combine(state, "BrowserImages")).Any(),
                "İptal edilen tarayıcı aktarımı diskte kaldı.");
        });
    }
    if (args.Contains("--image-offer"))
    {
        await Verify("Uzantısız görsel MIME ile adlandırılır ve Görüntü klasörüne kaydedilir", async () =>
        {
            var offer = new BrowserRequest("offer-file", server.Url + "image-no-ext", Mime: "image/*",
                RequestId: Guid.NewGuid().ToString(), SourcePage: server.Url + "gallery");
            var reply = await Approve(offer);
            Check(reply.Ok, reply.Message);
            string expected = Path.Combine(downloads, "Görüntü", "image-no-ext.png");
            for (int n = 0; n < 80 && !File.Exists(expected); n++) await Task.Delay(100);
            Check(File.Exists(expected) && File.ReadAllBytes(expected).AsSpan().SequenceEqual(server.Png),
                "Görsel özgün baytlarla veya doğru adla kaydedilmedi.");
        });
    }
    if (args.Contains("--file-dialog"))
    {
        await Verify("Video dosyası onaydan önce başlamaz, iptal görevi kaydetmez", async () =>
        {
            var offer = new BrowserRequest("download", server.Url + "before-approval.webm", "Deneme",
                "video/webm", Guid.NewGuid().ToString());
            var pending = Native(offer);
            var name = (ValuePattern)(await FindControl("NameBox")).GetCurrentPattern(ValuePattern.Pattern);
            Check(name.Current.Value == "before-approval.webm", "Ön ayar dosya adını göstermedi.");
            var address = await FindControl("DownloadSourceUrl");
            Check(address.Current.Name == offer.Url && !pending.IsCompleted, "Kaynak veya onay akışı yanlış.");
            var window = (WindowPattern)(await FindControl("NewDownloadWindow")).GetCurrentPattern(WindowPattern.Pattern);
            Check(window.Current.IsTopmost && !window.Current.IsModal, "İndirme penceresi bağımsız ve üstte açılmadı.");
            var category = await FindControl("CategoryBox");
            var options = (ExpandCollapsePattern)category.GetCurrentPattern(ExpandCollapsePattern.Pattern);
            options.Expand();
            AutomationElement? item = null;
            var label = new PropertyCondition(AutomationElement.NameProperty, "Müzik");
            for (int n = 0; n < 30 && item is null; n++)
            {
                item = category.FindFirst(TreeScope.Descendants, label);
                if (item is null) await Task.Delay(80);
            }
            Check(item is not null, "Kategori menüsü açılamadı.");
            ((SelectionItemPattern)item!.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
            options.Collapse();
            var folder = (ValuePattern)(await FindControl("FolderBox")).GetCurrentPattern(ValuePattern.Pattern);
            Check(folder.Current.Value == Path.Combine(downloads, "Müzik"), "Kategori seçimi kayıt yolunu güncellemedi.");
            await ClickControl("CancelDownload");
            Check(!(await pending).Ok && !File.ReadAllText(Path.Combine(state, "downloads.json")).Contains(offer.RequestId) &&
                !File.Exists(Path.Combine(downloads, "Video", "before-approval.webm")), "İptal edilen görev oluşturuldu.");
        });
        await Verify("Onaylı indirme ilerlemesinden durdurma, sürdürme ve iptal", async () =>
        {
            var offer = new BrowserRequest("download", server.Url + "slow-live.webm", "İlerleme denemesi",
                "video/webm", Guid.NewGuid().ToString());
            var pending = Native(offer);
            var name = (ValuePattern)(await FindControl("NameBox")).GetCurrentPattern(ValuePattern.Pattern);
            name.SetValue("secilen-ad.webm");
            await ClickControl("ConfirmDownload");
            var result = await pending;
            Check(result.Ok, result.Message);
            string jobId = Guid.Parse(result.JobId!).ToString("N");
            await ClickControl("PauseDownload-" + jobId);
            await ClickControl("ResumeDownload-" + jobId);
            await ClickControl("CancelTransfer-" + jobId);
            var matchingButton = new AndCondition(new PropertyCondition(AutomationElement.ProcessIdProperty, desktop!.Id),
                new PropertyCondition(AutomationElement.AutomationIdProperty, "CancelTransfer-" + jobId));
            for (int n = 0; n < 50; n++)
            {
                using var data = JsonDocument.Parse(File.ReadAllText(Path.Combine(state, "downloads.json")));
                var item = data.RootElement.EnumerateArray().Single(row => row.GetProperty("BrowserRequestId").GetString() == offer.RequestId);
                Check(item.GetProperty("FileName").GetString() == "secilen-ad.webm", "Düzenlenen dosya adı kayboldu.");
                if (item.GetProperty("Status").GetString() == "İptal edildi" &&
                    AutomationElement.RootElement.FindFirst(TreeScope.Descendants, matchingButton) is null) return;
                await Task.Delay(100);
            }
            throw new Exception("İptal edilen aktarımın durumu kaydedilmedi.");

        });
    }
    if (args.Contains("--file-dialog"))
    {
        await Verify("Tarayıcı dosyası Windows kayıt penceresinden kuyruğa alınır ve başlatılır", async () =>
        {
            var request = new BrowserRequest("offer-file", server.Url + "general-file.zip", RequestId: Guid.NewGuid().ToString(),
                FileName: "browser.zip", SourcePage: server.Url);
            var offer = Native(request);
            await InvokeControl("Kuyruğa Ekle", byName: true);
            var reply = await offer;
            Check(reply.Ok, reply.Message);
            var saved = Path.Combine(state, "downloads.json");
            string final = Path.Combine(downloads, "Arşiv", "browser.zip");
            using (var list = JsonDocument.Parse(File.ReadAllText(saved)))
            {
                var job = list.RootElement.EnumerateArray().Single(item => item.GetProperty("BrowserRequestId").GetString() == request.RequestId);
                Check(job.GetProperty("Status").GetString() == "Bekletiliyor" && !File.Exists(final),
                    "Kuyruğa eklenen dosya erken başladı.");
            }
            await InvokeControl("Kuyruğu Başlat", byName: true);
            for (int n = 0; n < 60 && !File.Exists(final); n++) await Task.Delay(100);
            Check(File.Exists(final) && File.ReadAllBytes(final).SequenceEqual(server.Data), "Kuyruk dosyayı indirmedi.");
            using var settings = JsonDocument.Parse(File.ReadAllText(Path.Combine(state, "preferences.json")));
            Check(settings.RootElement.GetProperty("Folders").GetProperty("Arşiv").GetString() == Path.Combine(downloads, "Arşiv"),
                "Kategori klasörü diske yazılmadı.");

            async Task InvokeControl(string label, bool byName = false)
            {
                var pid = new PropertyCondition(AutomationElement.ProcessIdProperty, desktop.Id);
                var button = new PropertyCondition(byName ? AutomationElement.NameProperty : AutomationElement.AutomationIdProperty, label);
                for (int n = 0; n < 80; n++)
                {
                    var candidates = AutomationElement.RootElement.FindAll(TreeScope.Children, pid).Cast<AutomationElement>();
                    var control = candidates.Select(element => element.FindFirst(TreeScope.Descendants, button)).FirstOrDefault(element => element != null);
                    if (control?.Current.IsEnabled == true && control.TryGetCurrentPattern(InvokePattern.Pattern, out var pattern))
                    {
                        ((InvokePattern)pattern).Invoke();
                        return;
                    }
                    await Task.Delay(100);
                }
                var visible = AutomationElement.RootElement.FindAll(TreeScope.Children, pid).Cast<AutomationElement>()
                    .Select(element => element.Current.Name).ToArray();
                if (offer.IsCompleted) Console.Error.WriteLine("Tarayıcı yanıtı: " + (await offer).Message);
                throw new Exception("Kayıt veya kuyruk penceresi kontrolü bulunamadı: " + label + ". Test pencereleri: " + string.Join(", ", visible));
            }
        });
    }
    if (args.Contains("--file-dialog"))
    {
        await Verify("Tarayıcı toplu isteği ayrı dosyaları seçilebilir kuyruk kayıtları olarak ekler", async () =>
        {
            var request = new BrowserRequest("offer-batch", RequestId: Guid.NewGuid().ToString(), SourcePage: server.Url,
                Links: [server.Url + "batch-one.zip", server.Url + "batch-two.pdf", server.Url + "batch-one.zip#repeat"]);
            var replyTask = Native(request);
            var process = new PropertyCondition(AutomationElement.ProcessIdProperty, desktop.Id);
            var approve = new PropertyCondition(AutomationElement.NameProperty, "Seçilenleri Kuyruğa Ekle");
            bool clicked = false;
            for (int n = 0; n < 80 && !clicked; n++)
            {
                foreach (AutomationElement window in AutomationElement.RootElement.FindAll(TreeScope.Children, process))
                {
                    var button = window.FindFirst(TreeScope.Descendants, approve);
                    if (button?.Current.IsEnabled == true && button.TryGetCurrentPattern(InvokePattern.Pattern, out var pattern))
                    {
                        ((InvokePattern)pattern).Invoke();
                        clicked = true;
                        break;
                    }
                }
                if (!clicked) await Task.Delay(100);
            }
            Check(clicked, "Toplu dosya seçim penceresi açılamadı.");
            var reply = await replyTask;
            Check(reply.Ok, reply.Message);
            using var data = JsonDocument.Parse(File.ReadAllText(Path.Combine(state, "downloads.json")));
            var batch = data.RootElement.EnumerateArray().Where(item => item.GetProperty("FileName").GetString()!.StartsWith("batch-")).ToArray();
            Check(batch.Length == 2 && batch.All(item => item.GetProperty("Status").GetString() == "Bekletiliyor"),
                "Toplu liste tekrar ayıklamadı veya kuyrukta bekletmedi.");
            Check(batch.Any(item => item.GetProperty("Folder").GetString() == Path.Combine(downloads,"Arşiv")) &&
                batch.Any(item => item.GetProperty("Folder").GetString() == Path.Combine(downloads,"Belge")),
                "Toplu dosyalar beklenen kayıt klasörlerine ayrılmadı.");
        });
    }
    if (args.Contains("--file-dialog"))
    {
        await Verify("Seçili Müzik kategorisi ve kayıt yolunu hatırlama tercihi", async () =>
        {
            string musicFolder = Path.Combine(downloads, "Müzik");
            string temporaryFolder = Path.Combine(downloads, "Tek seferlik");
            string rememberedFolder = Path.Combine(downloads, "Özel müzik");
            string settingsPath = Path.Combine(state, "preferences.json");
            string? previousFolder = StoredMusicFolder();

            await QueueMusic("tek-seferlik.mp3", temporaryFolder, remember: false);
            Check(StoredMusicFolder() == previousFolder, "İşaretsiz kutu kategori klasörünü değiştirdi.");
            await QueueMusic("hatirla.mp3", rememberedFolder, remember: true);
            Check(StoredMusicFolder() == rememberedFolder, "İşaretli kutu klasörü hatırlamadı.");

            var pending = Native(new("download-youtube", "https://www.youtube.com/watch?v=BaW_jenozKc",
                "Bekleyen ses", RequestId: Guid.NewGuid().ToString(), Container: "mp3", AudioBitrate: 320));
            await CheckMusicSelection();
            var folder = (ValuePattern)(await FindControl("FolderBox")).GetCurrentPattern(ValuePattern.Pattern);
            Check(folder.Current.Value == rememberedFolder, "Yeni ses indirmesi hatırlanan klasörü göstermedi.");
            await ClickControl("CancelDownload");
            Check(!(await pending).Ok, "İptal edilen ses indirmesi eklendi.");

            string? StoredMusicFolder()
            {
                using var settings = JsonDocument.Parse(File.ReadAllText(settingsPath));
                return settings.RootElement.GetProperty("Folders").TryGetProperty("Müzik", out var value) ? value.GetString() : null;
            }

            async Task<TogglePattern> CheckMusicSelection()
            {
                var category = (SelectionPattern)(await FindControl("CategoryBox")).GetCurrentPattern(SelectionPattern.Pattern);
                Check(category.Current.GetSelection().SingleOrDefault()?.Current.Name == "Müzik", "Algılanan Müzik kategorisi seçili değil.");
                var checkbox = await FindControl("RememberCategoryFolder");
                var toggle = (TogglePattern)checkbox.GetCurrentPattern(TogglePattern.Pattern);
                Check(toggle.Current.ToggleState == ToggleState.On && checkbox.Current.Name.Contains("Müzik"),
                    "Kategoriye özel kutu varsayılan işaretli açılmadı.");
                return toggle;
            }

            async Task QueueMusic(string name, string destination, bool remember)
            {
                var request = new BrowserRequest("offer-file", server.Url + name, RequestId: Guid.NewGuid().ToString(), FileName: name);
                var pending = Native(request);
                var toggle = await CheckMusicSelection();
                var folder = (ValuePattern)(await FindControl("FolderBox")).GetCurrentPattern(ValuePattern.Pattern);
                Check(folder.Current.Value == (previousFolder ?? musicFolder), "Önceki kategori klasörü gösterilmedi.");
                folder.SetValue(destination);
                if (!remember) toggle.Toggle();
                await ClickControl("LaterButton");
                var result = await pending;
                Check(result.Ok, result.Message);
                using var data = JsonDocument.Parse(File.ReadAllText(Path.Combine(state, "downloads.json")));
                var job = data.RootElement.EnumerateArray().Single(item => item.GetProperty("BrowserRequestId").GetString() == request.RequestId);
                Check(job.GetProperty("Folder").GetString() == destination && job.GetProperty("Status").GetString() == "Bekletiliyor",
                    "Kayıt tercihi kuyruğa eklenen dosyanın kendi klasörünü değiştirdi.");
            }
        });
    }
    if (args.Contains("--file-dialog"))
    {
        await Verify("Bağımsız ilerleme penceresi ve bitiş iletişim kutusu tercihi", async () =>
        {
            CloseTransferWindows(desktop.Id);
            var request = new BrowserRequest("offer-file", server.Url + "slow-live.webm", RequestId: Guid.NewGuid().ToString(),
                FileName: "sessiz.webm");
            Check((await Approve(request)).Ok, "Deneme indirmesi başlamadı.");
            var progress = (WindowPattern)(await FindControl("TransferProgressWindow")).GetCurrentPattern(WindowPattern.Pattern);
            await Task.Delay(250);
            Check(!progress.Current.IsModal && !progress.Current.IsTopmost, "İlerleme penceresi kalıcı olarak üstte.");
            var toggle = (TogglePattern)(await FindControl("ShowDownloadCompletion")).GetCurrentPattern(TogglePattern.Pattern);
            Check(toggle.Current.ToggleState == ToggleState.On, "Bitiş kutusu varsayılan açık değil.");
            toggle.Toggle();
            string final = Path.Combine(downloads, "Video", "sessiz.webm");
            for (int n = 0; n < 150 && ApplicationWindow(desktop.Id, "TransferProgressWindow") is not null; n++) await Task.Delay(100);
            Check(File.Exists(final) && ApplicationWindow(desktop.Id, "TransferProgressWindow") is null &&
                ApplicationWindow(desktop.Id, "DownloadCompletedWindow") is null, "Kapatılan bitiş tercihi uygulanmadı.");
            using var prefs = JsonDocument.Parse(File.ReadAllText(Path.Combine(state, "preferences.json")));
            Check(!prefs.RootElement.GetProperty("ShowDownloadCompletion").GetBoolean(), "Bitiş tercihi kaydedilmedi.");
        });
    }
    CloseTransferWindows(desktop.Id);
    if (args.Contains("--daily"))
    {
        await Verify("Ayarlar, tepsiye gizleme ve mevcut pencereyi yeniden açma", async () =>
        {
            await UseControl("Ayarlar", InvokePattern.Pattern, p => ((InvokePattern)p).Invoke());
            await UseControl("Arka plan", SelectionItemPattern.Pattern, p => ((SelectionItemPattern)p).Select());
            await UseControl("Pencereyi kapatınca sistem tepsisinde çalışmaya devam et", TogglePattern.Pattern, p => ((TogglePattern)p).Toggle());
            await UseControl("Ayarları kapat", InvokePattern.Pattern, p => ((InvokePattern)p).Invoke());
            await Task.Delay(250);
            desktop.Refresh();
            Check(desktop.CloseMainWindow(), "Ana pencereye kapatma isteği gönderilemedi.");
            await Task.Delay(250);
            desktop.Refresh();
            Check(!desktop.HasExited && desktop.MainWindowHandle == 0, "Pencere tepsiye gizlenmedi.");
            var restart = new ProcessStartInfo(app) { UseShellExecute = false };
            restart.Environment["AKIS_DATA_HOME"] = state;
            restart.Environment["AKIS_DOWNLOAD_HOME"] = downloads;
            using var second = Process.Start(restart)!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await second.WaitForExitAsync(timeout.Token);
            Check(second.ExitCode == 0, "İkinci başlangıç sona ermedi.");
            await UseControl("Ayarlar", InvokePattern.Pattern, p => ((InvokePattern)p).Invoke());
            await UseControl("Arka plan", SelectionItemPattern.Pattern, p => ((SelectionItemPattern)p).Select());
            await UseControl("Pencereyi kapatınca sistem tepsisinde çalışmaya devam et", TogglePattern.Pattern, p => ((TogglePattern)p).Toggle());
            await UseControl("Ayarları kapat", InvokePattern.Pattern, p => ((InvokePattern)p).Invoke());
            await Task.Delay(250);

            async Task UseControl(string name, AutomationPattern pattern, Action<object> action)
            {
                var pid = new PropertyCondition(AutomationElement.ProcessIdProperty, desktop.Id);
                for (int n = 0; n < 60; n++)
                {
                    foreach (AutomationElement window in AutomationElement.RootElement.FindAll(TreeScope.Children, pid))
                    {
                        var element = window.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.NameProperty, name));
                        if (element?.Current.IsEnabled == true && element.TryGetCurrentPattern(pattern, out var handler))
                        {
                            action(handler);
                            return;
                        }
                    }
                    await Task.Delay(100);
                }
                throw new Exception("Günlük kullanım kontrolü bulunamadı: " + name +
                    (desktop.HasExited ? " · Biyom çıkış kodu " + desktop.ExitCode : ""));
            }
        });
    }
    if (args.Contains("--wait-dialog"))
    {
        await Verify("İndirme onayı 95 saniye bekledikten sonra kabul edilebilir", async () =>
        {
            var request = new BrowserRequest("offer-file", server.Url + "bekleyen.zip", RequestId: Guid.NewGuid().ToString(), FileName: "bekleyen.zip");
            var pending = Native(request, waitSeconds: 120);
            await FindControl("NewDownloadWindow");
            Console.WriteLine("İndirme onayı açık, süre sınırı testi sürüyor.");
            await Task.Delay(TimeSpan.FromSeconds(95));
            Check(!pending.IsCompleted, "Köprü indirme onayını erkenden kapattı.");
            await ClickControl("LaterButton");
            Check((await pending).Ok, "Gecikmeli onay kabul edilmedi.");
            Check(!File.Exists(Path.Combine(downloads, "Arşiv", "bekleyen.zip")), "Bekletilen dosya indirmeye başladı.");
        });
    }
    CloseTransferWindows(desktop.Id);
    desktop.CloseMainWindow();
    using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8))) await desktop.WaitForExitAsync(timeout.Token);
    Check(desktop.ExitCode == 0, "Masaüstü uygulaması düzgün kapanmadı.");
    desktop.Dispose(); desktop = null;
    await Verify("Uygulama kapalıyken host üzerinden otomatik başlatma", async () =>
    {
        var offer = Native(new("download", server.Url + "cold.webm", "cold", "video/webm", Guid.NewGuid().ToString()));
        var dialog = await FindControl("NewDownloadWindow");
        int pid = dialog.Current.ProcessId;
        var mainWindowSelector = new AndCondition(new PropertyCondition(AutomationElement.ProcessIdProperty, pid),
            new PropertyCondition(AutomationElement.NameProperty, "Biyom · İndirme Yöneticisi"));
        Check(AutomationElement.RootElement.FindFirst(TreeScope.Children, mainWindowSelector) is null,
            "Tarayıcıdan açılan onay ana pencereyi de gösterdi.");
        await ClickControl("ConfirmDownload");
        var cold = await offer;
        Check(cold.Ok, cold.Message);
        for (int n = 0; n < 80 && !File.Exists(Path.Combine(downloads, "Video", "cold.webm")); n++) await Task.Delay(100);
        Check(File.Exists(Path.Combine(downloads, "Video", "cold.webm")), "Kapalı uygulama başlatılarak indirme yapılmadı.");
        Check(SHA256.HashData(File.ReadAllBytes(Path.Combine(downloads, "Video", "cold.webm"))).SequenceEqual(SHA256.HashData(server.Data)), "Soğuk başlangıç hash hatası.");
        desktop = Process.GetProcessById(pid);
        Check((await Native(new("show"))).Ok, "Ana pencere açılamadı.");
        var mainWindow = AutomationElement.RootElement.FindFirst(TreeScope.Children, mainWindowSelector);
        Check(mainWindow is not null, "Ana pencere tarayıcı başlangıcından sonra görünmedi.");
        ((WindowPattern)mainWindow!.GetCurrentPattern(WindowPattern.Pattern)).Close();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        await desktop.WaitForExitAsync(timeout.Token);
        Check(desktop.ExitCode == 0, "Otomatik başlatılan uygulama kapanış hatası.");
    });
}
finally
{
    if (desktop != null) { if (!desktop.HasExited) { desktop.CloseMainWindow(); if (!desktop.WaitForExit(3000)) desktop.Kill(); } desktop.Dispose(); }
}
Console.WriteLine($"SONUÇ: {passed} köprü ve masaüstü testi başarılı. Test profili: {testRoot}");

sealed class MediaServer : IAsyncDisposable
{
    readonly TcpListener listener = new(IPAddress.Loopback, 0);
    readonly CancellationTokenSource stop = new();
    readonly Task accept;
    readonly List<Task> pending = [];
    public byte[] Png { get; } = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+/lX8AAAAASUVORK5CYII=");
    public byte[] Data { get; } = Enumerable.Range(0, 65536).Select(i => (byte)(i % 251)).ToArray();
    private readonly Lazy<byte[]> prefetchData = new(() => Enumerable.Range(0, 20 * 1024 * 1024).Select(i => (byte)(i % 251)).ToArray());
    public byte[] PrefetchData => prefetchData.Value;
    public System.Collections.Concurrent.ConcurrentQueue<long> PrefetchRanges { get; } = new();
    public string Url { get; }
    public MediaServer() { listener.Start(); Url = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/"; accept = Accept(); }
    async Task Accept()
    {
        try { while (!stop.IsCancellationRequested) { var c = await listener.AcceptTcpClientAsync(stop.Token); pending.Add(Handle(c)); } }
        catch (OperationCanceledException) { }
    }
    async Task Handle(TcpClient client)
    {
        using (client)
        try
        {
            using var stream = client.GetStream(); using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, true);
            var first = await reader.ReadLineAsync() ?? "";
            bool imageReferer = false;
            string range = "";
            while (await reader.ReadLineAsync() is { Length: > 0 } line)
            {
                imageReferer |= line.Equals("Referer: " + Url + "gallery", StringComparison.OrdinalIgnoreCase);
                if (line.StartsWith("Range: bytes=", StringComparison.OrdinalIgnoreCase)) range = line["Range: bytes=".Length..];
            }
            if (first.Contains("/prefetch-range.bin "))
            {
                byte[] file = PrefetchData;
                string[] bounds = range.Split('-');
                int from = int.TryParse(bounds[0], out int start) ? start : 0;
                int to = bounds.Length == 2 && int.TryParse(bounds[1], out int end) ? Math.Min(end, file.Length - 1) : file.Length - 1;
                PrefetchRanges.Enqueue(from);
                string status = range.Length == 0 ? "200 OK" : "206 Partial Content";
                string contentRange = range.Length == 0 ? "" : $"Content-Range: bytes {from}-{to}/{file.Length}\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: application/octet-stream\r\n{contentRange}Content-Length: {to - from + 1}\r\nETag: \"prefetch-test\"\r\nConnection: close\r\n\r\n"), stop.Token);
                if (!first.StartsWith("HEAD ", StringComparison.Ordinal))
                    await stream.WriteAsync(file.AsMemory(from, to - from + 1), stop.Token);
                return;
            }
            bool image = first.Contains("/image-no-ext ");
            bool html = first.Contains("login.webm");
            bool slow = first.Contains("slow-live.webm");
            byte[] data = image && imageReferer ? Png : html ? Encoding.UTF8.GetBytes("<html>login required</html>") : slow ? new byte[4 * 1024 * 1024] : Data;
            string type = image && imageReferer ? "image/png" : html ? "text/html" : "video/webm";
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: {type}\r\nContent-Length: {data.Length}\r\nETag: \"test1\"\r\nConnection: close\r\n\r\n"), stop.Token);
            if (first.StartsWith("HEAD ", StringComparison.Ordinal)) return;
            if (!slow) await stream.WriteAsync(data, stop.Token);
            else for (int offset = 0; offset < data.Length; offset += 32768)
            {
                await stream.WriteAsync(data.AsMemory(offset, 32768), stop.Token);
                await Task.Delay(65, stop.Token);
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException) { }
    }
    public async ValueTask DisposeAsync() { stop.Cancel(); listener.Stop(); await accept; await Task.WhenAll(pending); stop.Dispose(); }
}





