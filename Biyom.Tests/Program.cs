using Biyom;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Collections.Concurrent;
using System.Text.Json;

var root = Path.Combine(AppContext.BaseDirectory, "test-data", Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
Environment.SetEnvironmentVariable("AKIS_DATA_HOME", Path.Combine(root, "diagnostics"));
await using var server = new TestServer();
using var engine = new DownloadEngine();
int passed = 0;
void Check(bool value, string message) { if (!value) throw new Exception(message); }
async Task Verify(string name, Func<Task> test)
{
    await test(); passed++; Console.WriteLine("PASS " + name);
}
DownloadJob Job(string route)
{
    var job = new DownloadJob { Url = server.Url + route, Folder = root, FileName = "test.bin" };
    DownloadStorage.PrepareArtifacts(job);
    return job;
}
void EqualFile(DownloadJob job, byte[] expected)
{
    using var file = File.OpenRead(job.FinalPath);
    Check(SHA256.HashData(file).SequenceEqual(SHA256.HashData(expected)), "Dosya hash eşleşmedi.");
}
IEnumerable<(long Start, long End)> DataRanges(string path, int skip = 0) => server.Hits.Skip(skip)
    .Where(hit => hit.Path == path && hit.Range is not ("" or "bytes=0-0"))
    .Select(hit =>
    {
        string[] bounds = hit.Range["bytes=".Length..].Split('-');
        return (long.Parse(bounds[0]), long.Parse(bounds[1]));
    });
await Verify("İndirme hızı kısa dalgalanmaları son beş saniyeye yayar", () =>
{
    var clock = new TransferTestClock();
    var rate = new TransferRate(10_000, clock);
    clock.Advance(0.5);
    Check(rate.Observe(10_500) is null, "Hız bir saniyeden önce değişti.");
    clock.Advance(0.5);
    Check(rate.Observe(11_000) == 1000, "Başlangıç veya devam hızı yanlış.");
    for (int second = 2; second <= 5; second++)
    {
        clock.Advance(1);
        rate.Observe(11_000 + (second - 1) / 2 * 1000);
    }
    clock.Advance(1);
    Check(rate.Observe(13_000) == 400, "Son beş saniyenin ortalaması yanlış.");
    clock.Advance(5);
    Check(rate.Observe(13_000) == 0, "Veri gelmeyince eski hız ekranda kaldı.");
    clock.Advance(1);
    Check(rate.Observe(2_000) == 0, "Baştan başlayan aktarımın eski ölçümleri tutuldu.");
    clock.Advance(1);
    Check(rate.Observe(2_500) == 500, "Baştan başlayan aktarımın hızı yanlış.");
    return Task.CompletedTask;
});
await Verify("Kayan hız ortalaması düzensiz ölçüm aralıklarını hesaba katar", () =>
{
    var clock = new TransferTestClock();
    var rate = new TransferRate(0, clock);
    clock.Advance(1.25);
    Check(rate.Observe(2500) == 2000, "İlk örneğin süresi yanlış.");
    clock.Advance(2.5);
    rate.Observe(5000);
    clock.Advance(2.5);
    Check(rate.Observe(7500) == 1000, "Beş saniye önceki tam örnek yanlış.");
    clock.Advance(1.25);
    Check(rate.Observe(10000) == 1250, "Beş saniyelik sınırdaki kısmi örnek yanlış.");
    return Task.CompletedTask;
});
await Verify("Kalan süre yalnızca aktarım sırasında ve boyut biliniyorsa gösterilir", () =>
{
    var job = new DownloadJob { Status = "İndiriliyor", Total = 101, Received = 100, Speed = 50 };
    Check(job.RemainingText == "00:00:01", "Son bayt için kalan süre erken sıfırlandı.");
    job.Total = 4_500_100;
    Check(job.RemainingText == "25:00:00", "Kalan süre 24 saatten sonra başa sardı.");
    job.Total = null;
    Check(job.RemainingText == "—" && job.SpeedText != "—", "Boyutu bilinmeyen işin göstergeleri yanlış.");
    job.Total = 101;
    job.IsProcessing = true;
    Check(job.RemainingText == "—" && job.SpeedText == "—", "Birleştirmede eski hız veya süre kaldı.");
    job.IsProcessing = false;
    job.Status = "Duraklatılıyor";
    Check(job.RemainingText == "—" && job.SpeedText == "—", "Duraklatmada eski hız veya süre kaldı.");
    return Task.CompletedTask;
});
await Verify("Kalan süre dosya ilerlemesinin her bildirimiyle değişmez", () =>
{
    var clock = new TransferTestClock();
    var job = new DownloadJob { Status = "İndiriliyor", Total = 1000 };
    job.BeginSpeedMeasurement(clock);
    clock.Advance(1);
    job.Received = 100;
    Check(job.SampleSpeed() && job.RemainingText == "00:00:09", "İlk kalan süre ölçümü yanlış.");
    clock.Advance(0.25);
    job.Received = 250;
    Check(!job.SampleSpeed() && job.RemainingText == "00:00:09", "Anlık ilerleme kalan süreyi oynattı.");
    clock.Advance(0.75);
    job.Received = 300;
    Check(job.SampleSpeed() && job.RemainingText == "00:00:05", "Sonraki kalan süre ölçümü yanlış.");
    return Task.CompletedTask;
});
await Verify("Parçalı akış süreden ve güvenilir örneklerden toplam boyutu tahmin eder", () =>
{
    Check(MediaTrackProgress.EstimateFromFragments(300, 20, 3, 12, 16, 100) is null,
        "Yetersiz örnekten tahmin üretildi.");
    Check(MediaTrackProgress.EstimateFromFragments(300, 20, 4, 12, 30, 100) == 1020,
        "HLS süresi ve başlangıç verisi yanlış hesaba katıldı.");
    Check(MediaTrackProgress.EstimateFromFragments(320, 20, 4, 12, 0, 0) == 980,
        "Süresi bilinmeyen parçaların oranı yanlış hesaplandı.");
    return Task.CompletedTask;
});
await Verify("Görüntü ve ses ayrı tahmin edilir, kesin boyut gelince tahmin etiketi kalkar", () =>
{
    var job = new DownloadJob { StreamKey = "fixture", Status = "İndiriliyor", Speed = 50 };
    var video = new MediaTrackProgress("Görüntü", 200, null, false, 4, 20, 1000);
    var unknownAudio = new MediaTrackProgress("Ses", 10, null, false, 1, 10);
    job.UpdateMediaProgress([video, unknownAudio], allTracksPresent: true);
    Check(!job.SizeIsEstimated && job.RemainingText == "—" && job.ProgressText != "—",
        "Ses verisi yetersizken birleşik boyut tahmin edildi.");
    var audio = unknownAudio with { Received = 40, FragmentIndex = 4, EstimatedTotal = 100 };
    job.UpdateMediaProgress([video, audio], allTracksPresent: true);
    Check(job.Total is null && job.EstimatedTotal == 1100 && job.SizeIsEstimated && job.TransferSizeText == DownloadJob.Format(1100),
        "Akışların boyutları ayrı tahmin edilmedi.");
    Check(job.RemainingText == "≈ 00:00:18", "Tahmini kalan süre gösterilmedi.");
    job.IsProcessing = true;
    Check(job.RemainingText == "—" && job.SizeIsEstimated, "Birleştirme süresine transfer hızı uygulandı.");
    job.IsProcessing = false;
    job.Total = 1200;
    Check(!job.SizeIsEstimated && job.TransferSizeText == DownloadJob.Format(1200) && job.RemainingText == "00:00:20",
        "Kesin toplam tahmini boyutun yerine geçmedi.");
    return Task.CompletedTask;
});
await Verify("Tahmini kalan süre örnekleme hızına uyar ve tahmin kayıt dosyasına yazılmaz", () =>
{
    var clock = new TransferTestClock();
    var job = new DownloadJob { Status = "İndiriliyor", Received = 200, EstimatedTotal = 1000, TransferEngine = "Biyom" };
    job.BeginSpeedMeasurement(clock);
    clock.Advance(1);
    job.Received = 300;
    Check(job.SampleSpeed() && job.RemainingText == "≈ 00:00:07", "İlk tahmini süre yanlış.");
    job.EstimatedTotal = 1300;
    clock.Advance(0.25);
    Check(!job.SampleSpeed() && job.RemainingText == "≈ 00:00:07", "Tahmini süre anlık değişti.");
    job.Status = "Duraklatıldı";
    Check(job.RemainingText == "—", "Duraklatılmış işe kalan süre gösterildi.");
    string persisted = JsonSerializer.Serialize(job);
    Check(!persisted.Contains("EstimatedTotal") && !persisted.Contains("TransferEngine"), "Geçici tahmin veya motor diske yazıldı.");
    return Task.CompletedTask;
});
await Verify("İndirme tarihi kaydedilir ve eski tarihsiz kayıtlar açılır", () =>
{
    var added = new DateTimeOffset(2026, 11, 30, 10, 15, 0, TimeSpan.Zero);
    var job = new DownloadJob { FileName = "örnek.zip", DateAdded = added };
    var restored = JsonSerializer.Deserialize<DownloadJob>(JsonSerializer.Serialize(job));
    var legacy = JsonSerializer.Deserialize<DownloadJob>("""{"FileName":"eski.zip"}""");
    Check(restored?.DateAdded == added, "İndirme tarihi değişti.");
    Check(legacy is { DateAdded: null, DateAddedText: "—" }, "Eski kayda tarih atandı.");
    return Task.CompletedTask;
});
await Verify("Tam indirme ve boyut doğrulaması", async () =>
{
    var j = Job("range"); await engine.RunAsync(j, CancellationToken.None);
    Check(j.Status == "Tamamlandı" && j.Received == server.Data.Length, "Tamamlanma hatası"); EqualFile(j, server.Data);
});
await Verify("Duraklatma ve Range + If-Range ile devam", async () =>
{
    var j = Job("slow");
    using var stop = new CancellationTokenSource();
    try { await engine.RunAsync(j, stop.Token, () => stop.CancelAfter(100)); throw new Exception("İndirme durmadı"); }
    catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    long partial = new FileInfo(j.PartPath).Length;
    Check(partial > 0 && partial < server.Data.Length, "Kısmi dosya oluşmadı");
    await engine.RunAsync(j, CancellationToken.None); EqualFile(j, server.Data);
    Check(server.Hits.Any(h => h.Path == "/slow" && h.Range == $"bytes={partial}-" && h.Validator == "\"v1\""), "Devam başlıkları eksik");
});
await Verify("Range desteklenmiyorsa güvenli baştan indirme", async () =>
{
    var j = Job("ignore"); j.ETag = "\"v1\""; j.Total = server.Data.Length;
    File.WriteAllBytes(j.PartPath, server.Data[..32000]);
    await engine.RunAsync(j, CancellationToken.None); EqualFile(j, server.Data);
});
await Verify("Sunucu dosyası değiştiğinde eski baytları eklememe", async () =>
{
    var j = Job("changed"); j.ETag = "\"old\""; j.Total = server.Data.Length;
    File.WriteAllBytes(j.PartPath, Enumerable.Repeat((byte)55, 32000).ToArray());
    await engine.RunAsync(j, CancellationToken.None); EqualFile(j, server.Data);
});
await Verify("Doğrulayıcı yokken güvenli baştan başlama", async () =>
{
    var j = Job("noetag"); File.WriteAllBytes(j.PartPath, server.Data[..8000]);
    await engine.RunAsync(j, CancellationToken.None); EqualFile(j, server.Data);
    Check(server.Hits.Last(h => h.Path == "/noetag").Range == "", "Doğrulayıcısız range gönderildi");
});
await Verify("Bozuk Content-Range yanıtını reddetme", async () =>
{
    var j = Job("bad"); j.ETag = "\"v1\""; j.Total = server.Data.Length;
    File.WriteAllBytes(j.PartPath, server.Data[..32000]);
    try { await engine.RunAsync(j, CancellationToken.None); throw new Exception("Bozuk aralık kabul edildi"); }
    catch (IOException) { Check(new FileInfo(j.PartPath).Length == 32000, "Kısmi dosya değiştirildi"); }
});
await Verify("Yarım kesilen bağlantıyı tamamlandı saymama", async () =>
{
    var j = Job("truncated");
    try { await engine.RunAsync(j, CancellationToken.None); throw new Exception("Yarım dosya kabul edildi"); }
    catch (Exception ex) when (ex is IOException or HttpRequestException) { Check(j.Status != "Tamamlandı" && j.FinalPath == "", "Yarım dosya yayımlandı"); }
});
await Verify("Aynı isimdeki mevcut dosyayı koruma", async () =>
{
    var j = Job("range"); j.FileName = "existing.bin";
    var existing = Path.Combine(root, j.FileName); File.WriteAllText(existing, "korunacak");
    await engine.RunAsync(j, CancellationToken.None);
    Check(File.ReadAllText(existing) == "korunacak" && j.FinalPath != existing, "Mevcut dosyanın üstüne yazıldı"); EqualFile(j, server.Data);
});
await Verify("Tam uzunluktaki geçici dosyada 416 döngüsünden kaçınma", async () =>
{
    var j = Job("range"); j.ETag = "\"v1\""; j.Total = server.Data.Length;
    File.WriteAllBytes(j.PartPath, server.Data);
    await engine.RunAsync(j, CancellationToken.None); EqualFile(j, server.Data);
    Check(server.Hits.Last(h => h.Path == "/range").Range == "", "Tam geçici dosyaya aralık isteği gönderildi");
});
await Verify("Dosya adı temizliği", () =>
{
    Check(DownloadEngine.SafeName("../CON.txt") == "_CON.txt", "Aygıt adı korunmadı");
    Check(!DownloadEngine.SafeName("a:b?.zip").Contains(':'), "Geçersiz karakter kaldı");
    return Task.CompletedTask;
});
await Verify("429 Retry-After ve otomatik yeniden deneme", async () =>
{
    var j = Job("busy?token=private-value");
    await engine.RunAsync(j, CancellationToken.None);
    EqualFile(j, server.Data);
    var hits = server.Hits.Where(h => h.Path == "/busy").ToArray();
    Check(hits.Length == 2 && hits[1].Time - hits[0].Time >= TimeSpan.FromMilliseconds(900), "Retry-After uygulanmadı.");
    Check(!File.Exists(Path.Combine(root, "diagnostics", "download-errors.log")), "Otomatik düzelen 429 günlük dosyası oluşturdu.");
});
await Verify("Son hata gerekçesi yazılır, özel adres ve araç çıktısı saklanmaz", () =>
{
    var j = Job("busy?token=private-value");
    var reason = MediaToolFailure.Classify("https://private.test/secret.m3u8 Invalid data found when processing input");
    DownloadStorage.Log(j, new MediaToolFailure("özel-dosya.mp4", "FFmpeg", 1, reason), "media");
    string log = File.ReadAllText(Path.Combine(root, "diagnostics", "download-errors.log"));
    Check(log.Contains("FFmpeg çıkış kodu 1") && log.Contains("geçersiz veya bozuk") &&
        !log.Contains("private-value") && !log.Contains("private.test") && !log.Contains("özel-dosya"), "Araç hata kaydı yanlış.");
    return Task.CompletedTask;
});
await Verify("Sarmalanmış HTTP ve gövde hatalarının nedeni özel veri olmadan kaydedilir", () =>
{
    var job = Job("busy?token=private-value");
    var busy = new DownloadEngine.TemporaryFailure("private-value", inner:
        new HttpRequestException("https://private.test/", null, HttpStatusCode.ServiceUnavailable),
        phase: DownloadEngine.FailurePhase.HttpStatus) { RangeCapacity = 8 };
    var body = new DownloadEngine.TemporaryFailure("private-value", inner:
        new HttpIOException(HttpRequestError.ResponseEnded, "private.test", new SocketException((int)SocketError.ConnectionReset)),
        phase: DownloadEngine.FailurePhase.BodyRead);
    DownloadStorage.Log(job, new IOException("Kesildi", busy), "http");
    DownloadStorage.Log(job, new IOException("Kesildi", body), "http");
    string log = File.ReadAllText(Path.Combine(root, "diagnostics", "download-errors.log"));
    Check(log.Contains("http=503") && log.Contains("phase=HttpStatus parallel=8") &&
        log.Contains("phase=BodyRead network=ResponseEnded socket=ConnectionReset") &&
        !log.Contains("private-value") && !log.Contains("private.test"), "HTTP kesinti ayrıntısı eksik veya özel veri kaydedildi.");
    return Task.CompletedTask;
});
await Verify("İlk bağlantı kopunca otomatik Range ile devam", async () =>
{
    var j = Job("drop-once");
    await engine.RunAsync(j, CancellationToken.None);
    EqualFile(j, server.Data);
    Check(server.Hits.Count(h => h.Path == "/drop-once") == 2 &&
        server.Hits.Any(h => h.Path == "/drop-once" && h.Range == "bytes=32000-"), "Kesintiden sonra ilerleme kaybedildi.");
});
await Verify("Kalıcı HTTP hatası tekrar denenmez", async () =>
{
    var j = Job("missing");
    try { await engine.RunAsync(j, CancellationToken.None); throw new Exception("404 kabul edildi."); }
    catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound) { }
    Check(server.Hits.Count(h => h.Path == "/missing") == 1 && j.FinalPath == "", "Kalıcı hata tekrar denendi.");
});
await Verify("Uzun Retry-After beklemesi iptal edilebilir", async () =>
{
    var j = Job("retry-pause");
    using var waiting = new DownloadEngine();
    using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(4));
    try
    {
        await waiting.RunAsync(j, stop.Token, () => { if (j.Status == "Yeniden denenecek") stop.Cancel(); });
        throw new Exception("Bekleme iptal edilmedi.");
    }
    catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    Check(server.Hits.Count(h => h.Path == "/retry-pause") == 1 && j.Status == "Yeniden denenecek", "İptal sonrası yeniden denendi.");

    var blocked = Job("cooldown-cancel");
    using var cancelBlocked = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
    try
    {
        await waiting.RunAsync(blocked, cancelBlocked.Token);
        throw new Exception("Sunucu beklerken yeni iş bağlantı açtı.");
    }
    catch (OperationCanceledException) when (cancelBlocked.IsCancellationRequested) { }
    Check(!server.Hits.Any(hit => hit.Path == "/cooldown-cancel"), "Bekleyen istek iptal edilmeden sunucuya ulaştı.");
});
await Verify("429 ve 503 ortak Retry-After uygular ve sağlıklı sunucuda kapasite geri gelir", async () =>
{
    using var pressured = new DownloadEngine();
    pressured.ConfigureLimits(new(Connections: 4, DefaultSiteConnections: 4, DefaultFileConnections: 4));
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
    var otherHost = Job("host-pressure-independent");
    otherHost.Url = otherHost.Url.Replace("127.0.0.1", "localhost", StringComparison.Ordinal);
    // Resolve localhost before the timed assertion so first-use DNS cannot consume the cooldown.
    var warmup = Job("host-pressure-warmup");
    warmup.Url = warmup.Url.Replace("127.0.0.1", "localhost", StringComparison.Ordinal);
    await pressured.RunAsync(warmup, timeout.Token);
    File.Delete(warmup.FinalPath);
    var wave = Enumerable.Range(0, 4).Select(_ => Job("host-pressure")).ToArray();
    var retriesReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    int retries = 0;
    var downloads = wave.Select(job => pressured.RunAsync(job, timeout.Token, () =>
    {
        if (job.Status == "Yeniden denenecek" && Interlocked.Increment(ref retries) == wave.Length)
            retriesReady.TrySetResult();
    })).ToArray();
    await retriesReady.Task.WaitAsync(timeout.Token);

    var fresh = Job("host-pressure-follow");
    var freshDownload = pressured.RunAsync(fresh, timeout.Token);
    await pressured.RunAsync(otherHost, timeout.Token);
    var otherHit = server.Hits.Single(hit => hit.Path == "/host-pressure-independent");
    Check(otherHit.Time < server.PressureUntil, "Aynı sunucunun bekleme süresi diğer sunucuya uygulandı.");

    await Task.WhenAll(downloads.Append(freshDownload));
    foreach (var job in wave.Append(fresh).Append(otherHost))
    {
        EqualFile(job, server.Data);
        File.Delete(job.FinalPath);
    }
    var retried = server.Hits.Where(hit => hit.Path == "/host-pressure").Skip(wave.Length).ToArray();
    var freshHit = server.Hits.Single(hit => hit.Path == "/host-pressure-follow");
    Check(retried.Length == wave.Length && retried.All(hit => hit.Time >= server.PressureUntil) &&
        freshHit.Time >= server.PressureUntil && server.PressurePeak == 4,
        "Ortak Retry-After beklemesi veya sağlıklı sunucunun bağlantı toparlanması başarısız.");
    Console.WriteLine($"ÖLÇÜM Sunucu baskısı · toparlanma sonrası {server.PressurePeak} bağlantı · 429 ve 503 · ortak Retry-After uygulandı");
});
await Verify("Disk ön kontrolü desteklenmeyen büyük dosyayı yazmaz", async () =>
{
    var j = Job("oversized");
    try { await engine.RunAsync(j, CancellationToken.None); throw new Exception("Disk kontrolü atlandı."); }
    catch (IOException ex) when (ex.Message.Contains("boş alan")) { }
    Check(!File.Exists(j.PartPath) && j.FinalPath == "", "Disk yetersizken çıktı oluşturuldu.");
});
await Verify("Kalıcı kayıttan sonra yazılmış baytlar yeniden başlatmada atılır", async () =>
{
    var original = Job("crash");
    using var stop = new CancellationTokenSource();
    try { await engine.RunAsync(original, stop.Token, () => stop.CancelAfter(100)); throw new Exception("Duraklatma uygulanmadı."); }
    catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    var partial = new FileInfo(original.PartPath).Length;
    Check(partial > 0 && partial < server.Data.Length, "Kalıcı ilerleme oluşmadı.");
    await using (var file = new FileStream(original.PartPath, FileMode.Append)) await file.WriteAsync(new byte[8192]);
    var restarted = new DownloadJob { Id = original.Id, Url = original.Url, Folder = original.Folder, FileName = original.FileName };
    using var replacement = new DownloadEngine();
    await replacement.RunAsync(restarted, CancellationToken.None);
    EqualFile(restarted, server.Data);
    Check(server.Hits.Any(h => h.Path == "/crash" && h.Range == $"bytes={partial}-"), "Kalıcı konum kullanılmadı.");
});
await Verify("Tamamlanan dosya yayın kaydından yinelenmeden kurtarılır", async () =>
{
    var j = Job("receipt");
    await engine.RunAsync(j, CancellationToken.None);
    var completed = j.FinalPath;
    var reopened = new DownloadJob { Id = j.Id, Url = j.Url, Folder = j.Folder, FileName = "test.bin" };
    using var replacement = new DownloadEngine();
    await replacement.RunAsync(reopened, CancellationToken.None);
    Check(reopened.FinalPath == completed && server.Hits.Count(h => h.Path == "/receipt") == 1, "Tamamlanan dosya yeniden indirildi.");
});
await Verify("SHA-256 doğrulaması ve yanlış sağlama toplamında çıktıyı engelleme", async () =>
{
    var ok = Job("digest-ok");
    await engine.RunAsync(ok, CancellationToken.None);
    EqualFile(ok, server.Data);
    var bad = Job("digest-bad");
    try { await engine.RunAsync(bad, CancellationToken.None); throw new Exception("Yanlış sağlama toplamı kabul edildi."); }
    catch (IOException ex) when (ex.Message.Contains("sağlama toplamı")) { }
    Check(bad.FinalPath == "" && !File.Exists(bad.PartPath), "Bozuk dosya yayımlandı veya yeniden kullanıma bırakıldı.");
});
await Verify("Devam yanıtının bozuk Content-Digest değeri önceki baytları bozmaz", async () =>
{
    var j = Job("range-digest-bad");
    j.ETag = "\"v1\"";
    j.Total = server.Data.Length;
    File.WriteAllBytes(j.PartPath, server.Data[..32000]);
    try { await engine.RunAsync(j, CancellationToken.None); throw new Exception("Bozuk yanıt yayımlandı."); }
    catch (IOException ex) when (ex.Message.Contains("sağlama toplamı")) { }
    Check(j.FinalPath == "" && new FileInfo(j.PartPath).Length == 32000, "Önceki parça korunmadı.");
});
await Verify("Uzun HTTP aralıkları daha az istekle doğru çıktıyı üretir", async () =>
{
    var j = Job("parallel");
    await engine.RunAsync(j, CancellationToken.None);
    EqualFile(j, server.Large);
    var ranges = server.Hits.Where(h => h.Path == "/parallel" && h.Range != "" && h.Range != "bytes=0-0").ToArray();
    Check(ranges.Length == 3 && ranges.All(h => h.Validator == "\"v1\"") && server.PeakParallel is >= 2 and <= 4,
        "21 MiB aktarım üç istekle tamamlanmadı veya bağlantı sınırına uyulmadı.");
    Check(j.Parts.Length == 6 && j.Parts.Select((part, index) =>
        part.Start == index * 4L * 1024 * 1024 && part.End == Math.Min(server.Large.Length, part.Start + 4 * 1024 * 1024) - 1 &&
        part.Status == "Hazır" && part.Percent == 100).All(value => value), "Disk kontrol noktalarının aralıkları değişti.");
    Check(!Directory.Exists(DownloadStorage.ChunkFolder(j)), "Tamamlanan parçalar temizlenmedi.");
});
await Verify("256 MiB dosya dört bağlantıyla uzun HTTP aralıkları kullanır", async () =>
{
    const string path = "/parallel-large";
    const long span = 64L * 1024 * 1024;
    var job = Job("parallel-large");
    job.ConnectionLimit = 4;
    using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(40));
    await engine.RunAsync(job, stop.Token);
    EqualFile(job, server.Big);
    var requests = DataRanges(path).ToArray();
    int totalRequests = server.Hits.Count(hit => hit.Path == path);
    Console.WriteLine($"ÖLÇÜM 256 MiB · {totalRequests} toplam istek · {requests.Length} veri aralığı");
    var initial = Enumerable.Range(0, 4).Select(index => (Start: index * span, End: (index + 1) * span - 1));
    Check(requests.Length is >= 4 and <= 6 && requests.Take(4).OrderBy(range => range.Start).SequenceEqual(initial),
        "İlk dört aralık bağlantı sınırına göre planlanmadı veya gereksiz ek istek açıldı.");
    Check(job.HttpRequestsSent == totalRequests && job.ActiveHttpRequests == 0 && job.Parts.Length == 64,
        "HTTP sayaçları ile disk blokları ayrı hesaplanmadı.");
    Check(totalRequests == requests.Length + 2 && server.PeakParallel <= 4,
        "Hazırlık istekleri veya eşzamanlı bağlantılar beklenen sınırı aştı.");
    File.Delete(job.FinalPath);
});
await Verify("256 MiB dosya, ilk bayt yoklaması başarısızken kayıtlı bloklardan devam eder", async () =>
{
    const string path = "/parallel-large-pause";
    const long block = 4L * 1024 * 1024;
    var job = Job("parallel-large-pause");
    using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(40));
    using (var first = new DownloadEngine())
    {
        var transfer = first.RunAsync(job, stop.Token);
        while (!transfer.IsCompleted && job.Parts.Count(part => part.Status == "Hazır") < 16)
            await Task.Delay(20);
        int active = job.ActiveHttpRequests;
        long sent = job.HttpRequestsSent;
        stop.Cancel();
        try { await transfer; throw new Exception("Büyük dosya duraklamadan tamamlandı."); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        Console.WriteLine($"ÖLÇÜM Duraklatma · {active} etkin bağlantı · {sent} toplam istek · {job.Parts.Length} disk bloğu");
        Check(active == 16 && sent == 18 && job.Parts.Length == 64 && job.ActiveHttpRequests == 0,
            "Etkin bağlantı, toplam istek veya disk blokları beklenen sayıda değil.");
    }

    var initial = DataRanges(path).ToArray();
    long saved = DownloadEngine.RestoreProgress(job);
    Check(File.Exists(job.PartPath) && File.Exists(DownloadStorage.BlockReceiptPath(job)) &&
        !Directory.Exists(DownloadStorage.ChunkFolder(job)), "Duraklatılan aktarım tek veri dosyası kullanmadı.");
    var expected = Enumerable.Range(0, 16).Select(index => (Start: index * 4 * block, End: (index + 1) * 4 * block - 1));
    Check(initial.OrderBy(range => range.Start).SequenceEqual(expected) && saved == 16 * block,
        "İlk aralıklar eşit planlanmadı veya doğrulanan bloklar saklanmadı.");
    int before = server.Hits.Count;
    server.ResumeLargeRequests();
    var reopened = JsonSerializer.Deserialize<DownloadJob>(JsonSerializer.Serialize(job))!;
    Check(reopened.ActiveHttpRequests == 0 && reopened.HttpRequestsSent == job.HttpRequestsSent,
        "Biriken istek sayısı oturumlar arasında taşınmadı.");
    using var replacement = new DownloadEngine();
    using var retryTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
    await replacement.RunAsync(reopened, retryTimeout.Token);
    EqualFile(reopened, server.Big);
    var resumed = DataRanges(path, before).ToArray();
    int resumedRequests = server.Hits.Skip(before).Count(hit => hit.Path == path);
    Console.WriteLine($"ÖLÇÜM Devam · {saved / 1048576} MiB korundu · {resumedRequests} toplam istek · {resumed.Length} veri aralığı");
    Check(resumed.Length is >= 16 and <= 24 && resumedRequests == resumed.Length &&
        reopened.HttpRequestsSent == job.HttpRequestsSent + resumedRequests && reopened.ActiveHttpRequests == 0 &&
        !resumed.Any(request => initial.Any(range => request.Start < range.Start + block && request.End >= range.Start)),
        "Devam yalnızca eksik baytları istemedi.");
    File.Delete(reopened.FinalPath);
});
await Verify("256 MiB dosyada kopan aralığın eksik kısmı yeniden istenir, diğer aralıklar sürer", async () =>
{
    const string path = "/parallel-local-retry";
    const long span = 64L * 1024 * 1024;
    const long block = 4L * 1024 * 1024;
    var job = Job(path.TrimStart('/'));
    job.ConnectionLimit = 4;

    int globalRetries = 0;
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
    await engine.RunAsync(job, timeout.Token, () =>
    {
        if (job.Status == "Yeniden denenecek") globalRetries++;
    });
    EqualFile(job, server.Big);
    var hits = DataRanges(path).ToArray();
    var initial = Enumerable.Range(0, 4)
        .Select(index => (Start: index * span, End: (index + 1) * span - 1));
    Check(hits.Length == 5 && hits.Take(4).OrderBy(hit => hit.Start).SequenceEqual(initial) &&
        hits[4] == (block, span - 1) && globalRetries == 0 && job.HttpRequestsSent == 7,
        "Sağlam aralıklar yeniden istendi veya kopan aralık son sağlam bloktan devam etmedi.");
    Check(server.LocalPeersFinished == 3 && job.Received == job.Total && job.ActiveHttpRequests == 0,
        "İlk üç bağlantı kesilmeden bitmedi veya ilerleme hatalı sayıldı.");
    Console.WriteLine($"ÖLÇÜM Yerel kesinti · {server.LocalPeersFinished} sağlam bağlantı · {hits.Length} veri aralığı · {job.HttpRequestsSent} toplam istek");
    File.Delete(job.FinalPath);
});
await Verify("Genel geçici HTTP hatasında bağlantı ve aralık boyutu azalır, sağlam blok korunur", async () =>
{
    const string path = "/parallel-retry";
    const long firstBlock = 4 * 1024 * 1024;
    var job = Job("parallel-retry");
    job.ConnectionLimit = 4;
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
    long savedAtRetry = 0;
    int hitsAtRetry = 0;
    await engine.RunAsync(job, timeout.Token, () =>
    {
        if (job.Status != "Yeniden denenecek") return;
        savedAtRetry = job.Received;
        hitsAtRetry = server.Hits.Count;
    });
    EqualFile(job, server.Big);
    var resumedRanges = DataRanges(path, hitsAtRetry).ToArray();
    Check(savedAtRetry == firstBlock && server.RetryPeak == 2 && server.RetryProbes == 1 &&
        resumedRanges.Length == 8 &&
        resumedRanges.All(range => range.Start >= firstBlock && range.End - range.Start + 1 <= 32 * 1024 * 1024),
        "Kesinti sonrası bağlantı ve aralık sınırları uygulanmadı veya sağlam blok tekrar istendi.");
    Console.WriteLine($"ÖLÇÜM Kesinti · 4 → {server.RetryPeak} bağlantı · en fazla 32 MiB aralık · {savedAtRetry / 1048576} MiB korundu");
    File.Delete(job.FinalPath);
});
await Verify("Boşalan bağlantı devam eden aralığın kalanını devralır", async () =>
{
    var job = Job("parallel-rebalance");
    job.ConnectionLimit = 2;
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
    await engine.RunAsync(job, timeout.Token);
    EqualFile(job, server.Large);
    var ranges = DataRanges("/parallel-rebalance").ToArray();
    Check(server.RangeWasDonated && ranges.Length == 3 && ranges.Contains((8L << 20, (12L << 20) - 1)),
        "Boşalan bağlantı ilk aralık bitmeden bekleyen son bloğu devralmadı.");
    Check(job.Received == server.Large.Length, "Devredilen baytlar ilerlemede iki kez sayıldı.");
});
await Verify("Uzun aralığın sondan gelen sağlaması parçalar yayımlanmadan doğrulanır", async () =>
{
    var good = Job("parallel-trailer");
    await engine.RunAsync(good, CancellationToken.None);
    EqualFile(good, server.Large);
    var bad = Job("parallel-trailer-bad");
    try { await engine.RunAsync(bad, CancellationToken.None); throw new Exception("Bozuk yanıt yayımlandı."); }
    catch (IOException ex) when (ex.Message.Contains("sağlama toplamı")) { }
    byte[] receipts = PositionedDownload.ReadReceipts(bad, 6);
    Check(bad.FinalPath == "" && !PositionedDownload.HasReceipt(receipts, 0) &&
        !PositionedDownload.HasReceipt(receipts, 1), "Bozuk aralığın blokları sağlam olarak işaretlendi.");
});
await Verify("Parçalı indirme yeniden açılınca bitmiş parçaları korur", async () =>
{
    var j = Job("parallel-pause");
    using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    var partial = engine.RunAsync(j, stop.Token);
    while (!partial.IsCompleted && !j.Parts.Any(part => part.Status == "Hazır"))
        await Task.Delay(10);
    stop.Cancel();
    try { await partial; throw new Exception("Parçalı indirme durmadı."); }
    catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    var ranges = j.Parts.Where(part => part.Status == "Hazır").ToArray();
    Check(ranges.Length is > 0 and < 6, "Duraklatmada beklenen bitmiş parçalar yok.");
    // Leave data without a receipt, as if the process had stopped mid-block.
    var unfinished = j.Parts.First(part => part.Status != "Hazır");
    using (var file = File.OpenWrite(j.PartPath))
    {
        file.Position = unfinished.Start;
        file.Write([1, 2, 3]);
    }
    int before = server.Hits.Count;
    var reopened = new DownloadJob { Id = j.Id, Url = j.Url, Folder = j.Folder, FileName = j.FileName };
    using var replacement = new DownloadEngine();
    await replacement.RunAsync(reopened, CancellationToken.None);
    EqualFile(reopened, server.Large);
    Check(!DataRanges("/parallel-pause", before).Any(request =>
        ranges.Any(stored => request.Start <= stored.End && request.End >= stored.Start)),
        "Tamamlanan parça tekrar indirildi.");
});
await Verify("Diskte değişmiş bir parça otomatik yeniden indirilir", async () =>
{
    var job = Job("parallel-corrupt");
    using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    var partial = engine.RunAsync(job, stop.Token);
    while (!partial.IsCompleted && !job.Parts.Any(part => part.Status == "Hazır"))
        await Task.Delay(10);
    stop.Cancel();
    try { await partial; throw new Exception("Parçalı indirme durmadı."); }
    catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    var completed = job.Parts.First(part => part.Status == "Hazır");
    long start = completed.Start;
    long end = completed.End;
    using (var file = File.OpenWrite(job.PartPath))
    {
        file.Position = start;
        file.WriteByte(255);
    }
    int before = server.Hits.Count;
    using var replacement = new DownloadEngine();
    await replacement.RunAsync(job, CancellationToken.None);
    Check(DataRanges("/parallel-corrupt", before).Any(range => range.Start <= start && range.End >= end),
        "Değişmiş parça tekrar indirilmedi.");
    EqualFile(job, server.Large);
});
await Verify("Önceki sürümde kayıtlı ayrı bloklar yeniden indirilmeden tamamlanır", async () =>
{
    const string path = "/parallel-legacy-resume";
    const int blockSize = 4 * 1024 * 1024;
    var job = Job(path.TrimStart('/'));
    Directory.CreateDirectory(DownloadStorage.ChunkFolder(job));
    foreach (int index in new[] { 0, 2 })
    {
        byte[] block = server.Large[(index * blockSize)..((index + 1) * blockSize)];
        string piece = DownloadStorage.ChunkPath(job, index);
        File.WriteAllBytes(piece, block);
        File.WriteAllBytes(piece + ".hash", SHA256.HashData(block));
    }
    string key = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(job.Url)));
    File.WriteAllText(DownloadStorage.StatePath(job), JsonSerializer.Serialize(
        new DownloadEngine.TransferState(key, key, "\"v1\"", server.Large.Length, 0, blockSize)));
    Check(DownloadEngine.RestoreProgress(job) == 2L * blockSize, "Eski disk blokları tanınmadı.");
    await engine.RunAsync(job, CancellationToken.None);
    EqualFile(job, server.Large);
    Check(DataRanges(path).All(range => range.Start >= blockSize &&
        (range.End < 2L * blockSize || range.Start >= 3L * blockSize)) &&
        !Directory.Exists(DownloadStorage.ChunkFolder(job)), "Eski disk blokları yeniden istendi veya temizlenmedi.");
    File.Delete(job.FinalPath);
});
await Verify("Sunucu parça isteklerini reddederse tek bağlantıya dönülür", async () =>
{
    var j = Job("parallel-fallback");
    await engine.RunAsync(j, CancellationToken.None);
    EqualFile(j, server.Large);
    var hits = server.Hits.Where(h => h.Path == "/parallel-fallback").ToArray();
    Check(hits.Any(h => h.Range == "bytes=0-0") && hits.Count(h => h.Range == "") == 2, "Tek bağlantıya geçilmedi.");
});
await Verify("Paralel indirme sırasında değişen dosyada eski parçalar birleştirilmez", async () =>
{
    var j = Job("parallel-changed");
    await engine.RunAsync(j, CancellationToken.None);
    EqualFile(j, server.Replacement);
    var hits = server.Hits.Where(h => h.Path == "/parallel-changed").ToArray();
    Check(hits.Any(h => h.Range == "bytes=0-0") && hits.Count(h => h.Range == "") == 2 &&
        !Directory.Exists(DownloadStorage.ChunkFolder(j)), "Değişen dosya için temiz geri dönüş yapılmadı.");
});
await Verify("Geçici veri çalışma klasöründe tutulur ve silmede hedefe dokunulmaz", async () =>
{
    var job = Job("not-a-network-source");
    job.Url = "blob:";
    job.FileName = "görsel.png";
    job.BrowserImageLength = server.Data.Length;
    string folder = Path.Combine(root, "diagnostics", "Transfers");
    Check(Path.GetDirectoryName(job.PartPath) == folder && Path.GetDirectoryName(DownloadStorage.StatePath(job)) == folder,
        "Çalışma dosyaları hedef klasörde.");
    File.WriteAllBytes(job.PartPath, server.Data);
    await engine.RunAsync(job, CancellationToken.None);
    EqualFile(job, server.Data);
    Check(File.Exists(DownloadStorage.StatePath(job)), "Liste yazılana kadar yayın kaydı saklanmadı.");
    DownloadStorage.TryCleanupCompleted(job, listPersisted: true);
    Check(!File.Exists(DownloadStorage.StatePath(job)) && !File.Exists(job.PartPath), "Tamamlanan iş kalıntı bıraktı.");
    string renamed = Path.Combine(root, $".{job.Id:N}.biyom-state.txt");
    File.WriteAllText(renamed, "kullanıcı notu");
    Directory.CreateDirectory(DownloadStorage.ChunkFolder(job));
    File.WriteAllText(DownloadStorage.ChunkPath(job, 0), "kısmi parça");
    File.WriteAllText(job.PartPath, "kısmi dosya");
    string media = DownloadStorage.YoutubeFolder(job);
    Directory.CreateDirectory(media);
    File.WriteAllText(Path.Combine(media, "segment.ts"), "kısmi yayın");
    DownloadStorage.RemoveArtifacts(job);
    Check(!File.Exists(job.PartPath) && !Directory.Exists(media) && !Directory.Exists(DownloadStorage.ChunkFolder(job)) &&
        File.Exists(renamed) && File.Exists(job.FinalPath), "Silme sırasında çalışma veya hedef dosyaları yanlış işlendi.");
});
await Verify("Temizlik eski sahipsiz parçaları kaldırır, aktif ve başka dosyaları korur", () =>
{
    var orphan = Job("orphan");
    var active = Job("active");
    var nestedOrphan = Job("nested-orphan");
    var fresh = Job("fresh");
    var personal = Path.Combine(root, "kişisel.part");
    foreach (string path in new[] { orphan.PartPath, active.PartPath, fresh.PartPath, personal })
        File.WriteAllText(path, "örnek");
    var utcNow = DateTime.UtcNow;
    File.SetLastWriteTimeUtc(orphan.PartPath, utcNow.AddDays(-10));
    File.SetLastWriteTimeUtc(active.PartPath, utcNow.AddDays(-10));
    File.SetLastWriteTimeUtc(personal, utcNow.AddDays(-10));
    string nested = DownloadStorage.YoutubeFolder(nestedOrphan);
    Directory.CreateDirectory(nested);
    File.WriteAllText(Path.Combine(nested, "video.part"), "yeni");
    Directory.SetLastWriteTimeUtc(nested, utcNow.AddDays(-10));
    DownloadStorage.CleanupOrphans([active], [root], utcNow);
    Check(!File.Exists(orphan.PartPath) && File.Exists(active.PartPath) && File.Exists(personal) &&
        File.Exists(fresh.PartPath) && Directory.Exists(nested), "Geçici dosya temizleme sınırları aşıldı.");
    return Task.CompletedTask;
});
await Verify("Dosya türleri için tercih edilen klasör yeniden açılınca hatırlanır", () =>
{
    var settings = new DownloadPreferences();
    string path = Path.Combine(root, "preferences.json");
    Check(settings.Folder("video.MP4", root) == Path.Combine(root, "Video"), "Video kategorisi yanlış.");
    Check(settings.Folder("ses.mp3", root) == Path.Combine(root, "Müzik"), "Müzik kategorisi yanlış.");
    Check(settings.Folder("paket.7z", root) == Path.Combine(root, "Arşiv"), "Arşiv kategorisi yanlış.");
    Check(settings.Folder("ders.docx", root) == Path.Combine(root, "Belge"), "Belge kategorisi yanlış.");
    Check(settings.Folder("setup.msi", root) == Path.Combine(root, "Program"), "Program kategorisi yanlış.");
    var custom = Path.Combine(root, "Belgelerim");
    settings.Remember("ders.pdf", custom);
    settings.Save(path);
    Check(DownloadPreferences.Load(path).Folder("tablo.xlsx", root) == custom, "Klasör tercihi kategoriye göre geri yüklenmedi.");
    return Task.CompletedTask;
});
await Verify("Kuyruk önceliği, sıra, bekletme ve iki farklı sınır uygulanır", () =>
{
    var settings = new DownloadPreferences { Limit = 3,
        Queues = [new("Genel", 2), new("Gece", 1), new("Duraklanan", 2, true)] };
    DownloadJob Entry(string name, string status = "Kuyrukta", bool high = false) =>
        new() { QueueName = name, Status = status, HighPriority = high };
    var active = Entry("Genel", "İndiriliyor");
    var normal = Entry("Genel");
    var high = Entry("Genel", high: true);
    var first = Entry("Gece");
    var second = Entry("Gece");
    var held = Entry("Gece", "Bekletiliyor", high: true);
    var stopped = Entry("Duraklanan", high: true);
    var planned = new[] { active, normal, second, held, first, stopped, high };
    Check(settings.ReadyJobs(planned, [active.Id]).SequenceEqual([high, second]), "Öncelik, sıralama veya kuyruk sınırı yanlış.");
    settings.Limit = 1;
    Check(!settings.ReadyJobs(planned, [active.Id]).Any(), "Uygulama geneli sınırı aşıldı.");
    return Task.CompletedTask;
});
await Verify("Sunucu dosya adını önerir ve elle seçilen ad korunur", async () =>
{
    string? suggestion = await engine.GetSuggestedNameAsync(server.Url + "filename", "", CancellationToken.None);
    Check(suggestion == "sunucu-önerisi.pdf", "UTF-8 sunucu adı bulunamadı.");
    var suggested = Job("filename");
    suggested.UseServerName = true;
    await engine.RunAsync(suggested, CancellationToken.None);
    Check(suggested.FileName == "sunucu-önerisi.pdf", "Sunucu adı çıktıda uygulanmadı.");
    var custom = Job("filename");
    custom.FileName = "benim-adım.pdf";
    await engine.RunAsync(custom, CancellationToken.None);
    Check(custom.FileName == "benim-adım.pdf", "Özel dosya adı değişti.");
});
await Verify("Oturum başlığı yalnızca doğrudan HTTPS isteğinde kullanılır", async () =>
{
    string? firstCookie = null, redirectedCookie = null;
    using var sessionEngine = new DownloadEngine(
        new FixtureHandler(request =>
        {
            redirectedCookie = request.Headers.TryGetValues("Cookie", out var values) ? values.Single() : null;
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(server.Data) };
            return response;
        }),
        new FixtureHandler(request =>
        {
            firstCookie = request.Headers.GetValues("Cookie").Single();
            var response = new HttpResponseMessage(HttpStatusCode.Redirect);
            response.Headers.Location = new Uri("https://second.test/download");
            return response;
        }));
    var job = Job("session");
    job.Url = "https://first.test/download";
    job.Cookie = "test_session=fixture";
    job.NeedsSession = true;
    await sessionEngine.RunAsync(job, CancellationToken.None);
    EqualFile(job, server.Data);
    Check(firstCookie == "test_session=fixture" && redirectedCookie is null, "Oturum ilk istekten dışarı taşındı.");
    Check(!System.Text.Json.JsonSerializer.Serialize(job).Contains("test_session"), "Oturum diske kaydedilebilir hale geldi.");
});
await Verify("Tarayıcıdan alınan MP4 Referer ilk istekte kullanılır ve yönlendirmeye taşınmaz", async () =>
{
    const string page = "https://player.test/watch/1";
    const string target = "https://cdn.test/protected.mp4";
    var seen = new List<(string Url,string? Referer)>();
    using var transfer = new DownloadEngine(new FixtureHandler(request =>
    {
        string url = request.RequestUri!.AbsoluteUri;
        seen.Add((url,request.Headers.Referrer?.AbsoluteUri));
        if (url == target && request.Headers.Referrer?.AbsoluteUri != page)
            return new HttpResponseMessage(HttpStatusCode.Forbidden);
        if (url == target)
        {
            var redirect = new HttpResponseMessage(HttpStatusCode.Redirect);
            redirect.Headers.Location = new Uri("https://archive.test/result.mp4");
            return redirect;
        }
        var file = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(server.Data) };
        file.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("video/mp4");
        return file;
    }),new FixtureHandler(_ => throw new Exception("Tarayıcı çerezi gönderildi.")));
    var job = new DownloadJob { Url = target, Folder = root, FileName = "referer.mp4", MediaOnly = true };
    try { await transfer.RunAsync(job, CancellationToken.None); throw new Exception("Referer olmadan 403 bekleniyordu."); }
    catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Forbidden) { }
    job.Referer = page;
    await transfer.RunAsync(job, CancellationToken.None);
    EqualFile(job,server.Data);
    Check(seen.SequenceEqual(new[] {(target,(string?)null),(target,page),("https://archive.test/result.mp4",null)}),
        "Referer yalnızca eşleşen ilk medya adresine gitmedi.");
});
await Verify("Oturum yerine gelen HTML bir arşiv olarak kaydedilmez", async () =>
{
    var job = Job("login");
    job.FileName = "belgeler.zip";
    job.GeneralFile = true;
    try { await engine.RunAsync(job, CancellationToken.None); throw new Exception("HTML kabul edildi."); }
    catch (IOException ex) when (ex.Message.Contains("web sayfası")) { }
    Check(job.FinalPath == "" && !File.Exists(job.PartPath), "Giriş sayfası çıktı olarak oluşturuldu.");
});
await Verify("Bağlantı yenilemede SHA eşleşirse kayıtlı baytlar korunur", async () =>
{
    var job = Job("refresh-old");
    using var stop = new CancellationTokenSource();
    try { await engine.RunAsync(job, stop.Token, () => stop.CancelAfter(100)); throw new Exception("Duraklatma olmadı."); }
    catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    long progress = DownloadEngine.RestoreProgress(job);
    Check(progress > 0, "Başlangıç parçası yok.");
    var different = await engine.InspectReplacementAsync(job, server.Url + "range", "", CancellationToken.None);
    Check(!different.CanPreserve && job.Url.EndsWith("refresh-old") && File.Exists(job.PartPath), "Doğrulanmamış adres mevcut parçayı değiştirdi.");
    var fresh = await engine.InspectReplacementAsync(job, server.Url + "refresh-new", "", CancellationToken.None);
    Check(fresh.PreservesProgress, "Farklı adreste aynı SHA tanınmadı.");
    DownloadEngine.ApplyReplacement(job, fresh);
    await engine.RunAsync(job, CancellationToken.None);
    EqualFile(job, server.Data);
    Check(server.Hits.Any(hit => hit.Path == "/refresh-new" && hit.Range == $"bytes={progress}-"), "Yeni adresle ilerleme yeniden kullanılmadı.");
});
await Verify("HTTP 410 sonrası aynı imzalı kaynağın yeni adresi kayıtlı bloklarla devam eder", async () =>
{
    const string route = "/parallel-renew-token";
    var job = Job(route.TrimStart('/') + "?token=old");
    using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    var transfer = engine.RunAsync(job, stop.Token);
    while (!transfer.IsCompleted && !job.Parts.Any(part => part.Status == "Hazır"))
        await Task.Delay(10);
    stop.Cancel();
    try { await transfer; throw new Exception("İlk indirme duraklatılmadı."); }
    catch (OperationCanceledException) when (stop.IsCancellationRequested) { }

    long progress = DownloadEngine.RestoreProgress(job);
    Check(progress >= 4 * 1024 * 1024, "Yenilemeden önce doğrulanmış disk bloğu yok.");
    var saved = job.Parts.Where(part => part.Received > 0).ToArray();
    server.ExpireRenewLink();
    try { await engine.RunAsync(job, CancellationToken.None); throw new Exception("Süresi dolan bağlantı kabul edildi."); }
    catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Gone) { }
    Check(DownloadEngine.RestoreProgress(job) == progress, "HTTP 410 kaydedilmiş parçaları kaybetti.");

    string fresh = server.Url + route.TrimStart('/') + "?token=new";
    string different = server.Url + route.TrimStart('/') + "?token=different";
    const string referer = "http://player.example.test/video";
    var mismatch = await engine.InspectReplacementAsync(job, different, "", CancellationToken.None, referer);
    Check(!mismatch.CanPreserve && DownloadEngine.RestoreProgress(job) == progress,
        "Aynı ETag ve boyutla farklı içerik kabul edildi veya eski bloklar silindi.");

    var replacement = await engine.InspectReplacementAsync(job, fresh, "", CancellationToken.None, referer);
    Check(replacement.PreservesProgress, "Aynı videonun yenilenen adresi tanınmadı.");
    DownloadEngine.ApplyReplacement(job, replacement);
    Check(job.Referer == referer && DownloadEngine.RestoreProgress(job) == progress,
        "Yeni adres veya tarayıcı yönlendiren sayfası mevcut aktarıma uygulanmadı.");
    int before = server.Hits.Count;
    await engine.RunAsync(job, CancellationToken.None);
    EqualFile(job, server.Large);
    Check(!DataRanges(route, before).Any(range => saved.Any(block => range.Start <= block.End && range.End >= block.Start)),
        "Yenilemeden sonra mevcut disk blokları tekrar istendi.");
});
await Verify("Uygulama/site/dosya bağlantı limitleri kapalı yuvayı bekletir", async () =>
{
    var limits = new TransferLimits();
    limits.Configure(new(Connections: 2, DefaultSiteConnections: 2, DefaultFileConnections: 1,
        Sites: [new("limited.test", 1, 0)]));
    using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(4));
    var firstJob = Job("first");
    var secondJob = Job("second");
    using var first = await limits.AcquireAsync("limited.test", firstJob, stop.Token);
    var sameSite = limits.AcquireAsync("limited.test", secondJob, stop.Token);
    var sameFile = limits.AcquireAsync("other.test", firstJob, stop.Token);
    using var second = await limits.AcquireAsync("other.test", secondJob, stop.Token);
    var total = limits.AcquireAsync("third.test", Job("third"), stop.Token);
    Check(!sameSite.IsCompleted && !sameFile.IsCompleted && !total.IsCompleted, "Bağlantı sınırı uygulanmadı.");
    limits.Configure(new(Connections: 3, DefaultSiteConnections: 2, DefaultFileConnections: 1,
        Sites: [new("limited.test", 1, 0)]));
    using var nextTotal = await total;
    Check(!sameSite.IsCompleted && !sameFile.IsCompleted, "Bağlantı limiti kapsamları birbirini etkiledi.");
    first.Dispose();
    second.Dispose();
    using var nextSite = await sameSite;
    using var nextFile = await sameFile;
});
await Verify("Sunucu sınırı sağlıklı yanıtlarla 2'den 8'e kademeli döner", async () =>
{
    const string host = "pressured.test";
    var clock = new TransferTestClock();
    var limits = new TransferLimits(clock);
    limits.Configure(new(Connections: 8, DefaultSiteConnections: 8, DefaultFileConnections: 8));
    using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    var job = Job("site-capacity-check");
    using (var first = await limits.AcquireAsync(host, job, stop.Token))
    using (var second = await limits.AcquireAsync(host, job, stop.Token))
    using (var third = await limits.AcquireAsync(host, job, stop.Token))
    using (var fourth = await limits.AcquireAsync(host, job, stop.Token))
    {
        clock.Advance(1);
        limits.ObserveResponse(first, HttpStatusCode.TooManyRequests, TimeSpan.Zero);
        Check(limits.WorkerCapacity(job, host) == 8, "Tek bir 429 bağlantı sınırını düşürdü.");
        limits.ObserveResponse(second, HttpStatusCode.OK, null);
        limits.ObserveResponse(third, HttpStatusCode.ServiceUnavailable, TimeSpan.Zero);
        Check(limits.WorkerCapacity(job, host) == 2, "Eski bir başarılı yanıt ardışık baskıyı sildi.");
        limits.ObserveResponse(fourth, HttpStatusCode.TooManyRequests, TimeSpan.Zero);
        Check(limits.WorkerCapacity(job, host) == 2 && limits.WorkerCapacity(job, "other.test") == 8,
            "Eski dalga yeni sınırı tekrar düşürdü veya diğer alan adı etkilendi.");
    }

    clock.Advance(0.1);
    for (int capacity = 2; capacity <= 8; capacity++)
    {
        Check(limits.WorkerCapacity(job, host) == capacity, "Kapasite sırası korunmadı.");
        var wave = new List<TransferLimits.Lease>();
        try
        {
            for (int slot = 0; slot < capacity; slot++)
                wave.Add(await limits.AcquireAsync(host, job, stop.Token));

            foreach (var lease in wave.AsEnumerable().Reverse())
                limits.ObserveResponse(lease, HttpStatusCode.PartialContent, null);
            Check(limits.WorkerCapacity(job, host) == Math.Min(8, capacity + 1),
                "Sağlıklı yanıtlarla kapasite yalnızca bir basamak artmalıdır.");
        }
        finally
        {
            foreach (var lease in wave) lease.Dispose();
        }
    }
    limits.Configure(new(Connections: 8, DefaultSiteConnections: 2, DefaultFileConnections: 4));
    Check(limits.WorkerCapacity(job, host) == 2, "Öğrenilen sınır kullanıcının site sınırını aştı.");
});
await Verify("HTTP dosya ayarı varsayılan 16 ve üst sınır 64 bağlantıyı destekler", async () =>
{
    var limits = new TransferLimits();
    Check(new NetworkSettings().DefaultFileConnections == 16 &&
        NetworkSettings.FileConnectionChoices.SequenceEqual(new[] { 1, 2, 4, 8, 16, 32, 64 }),
        "Dosya bağlantı seçenekleri veya varsayılan değer yanlış.");
    limits.Configure(new(Connections: 64, DefaultSiteConnections: 64, DefaultFileConnections: 64));
    var job = Job("concurrent-64");
    using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(3));
    var leases = new List<IDisposable>();
    try
    {
        for (int connection = 0; connection < 64; connection++)
            leases.Add(await limits.AcquireAsync("capacity.test", job, stop.Token));
        var next = limits.AcquireAsync("capacity.test", job, stop.Token);
        Check(!next.IsCompleted, "65. bağlantı sınırı aştı.");
        leases[0].Dispose();
        using var replacement = await next;
    }
    finally
    {
        foreach (var lease in leases) lease.Dispose();
    }
});
await Verify("Tek dosya sınırı 1 ise yeni indirmede paralel aralık açılmaz", async () =>
{
    var job = Job("parallel-one");
    job.ConnectionLimit = 1;
    await engine.RunAsync(job, CancellationToken.None);
    EqualFile(job, server.Large);
    var hits = server.Hits.Where(hit => hit.Path == "/parallel-one").ToArray();
    Check(hits.Length == 1 && hits[0].Range == "" && job.HttpRequestsSent == 1 &&
        job.ActiveHttpRequests == 0 && job.Parts.Length == 0, "Tek bağlantı ayarı aralık istekleri açtı.");
});
await Verify("Site sınırı 1 ise büyük dosya tek istekle alınır", async () =>
{
    using var limited = new DownloadEngine();
    limited.ConfigureLimits(new(Sites: [new("127.0.0.1", 1, 0)]));
    var job = Job("parallel-site-one");
    await limited.RunAsync(job, CancellationToken.None);
    EqualFile(job, server.Large);
    var hits = server.Hits.Where(hit => hit.Path == "/parallel-site-one").ToArray();
    Check(hits.Length == 1 && hits[0].Range == "", "Site tek bağlantıyla sınırlıyken aralık istekleri açıldı.");
});
await Verify("HTTP hız sınırı tüm işler arasında paylaşılıyor ve anında değişiyor", async () =>
{
    using var limited = new DownloadEngine();
    limited.ConfigureLimits(new(SpeedKiB: 256));
    var first = Job("rate-a");
    var second = Job("rate-b");
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
    var timer = System.Diagnostics.Stopwatch.StartNew();
    await Task.WhenAll(limited.RunAsync(first, timeout.Token), limited.RunAsync(second, timeout.Token));
    Check(timer.Elapsed >= TimeSpan.FromSeconds(1.7), "Uygulama geneli hız sınırı iş başına uygulandı.");
    EqualFile(first, server.Data[..262144]);
    EqualFile(second, server.Data[..262144]);

    limited.ConfigureLimits(new());
    var file = Job("rate-c");
    file.SpeedLimitKiB = 1;
    var pending = limited.RunAsync(file, timeout.Token);
    await Task.Delay(150);
    Check(!pending.IsCompleted, "Dosya hızı sınırlandırılmadı.");
    file.SpeedLimitKiB = 0;
    limited.FileLimitsChanged();
    await pending.WaitAsync(TimeSpan.FromSeconds(3));
    EqualFile(file, server.Data[..262144]);
});
await Verify("Site hızı aynı sitede paylaşılıyor ve diğer sitelere uygulanmıyor", async () =>
{
    var limits = new TransferLimits();
    limits.Configure(new(Sites: [new("limited.test", 4, 64)]));
    using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    var watch = System.Diagnostics.Stopwatch.StartNew();
    var first = limits.ThrottleAsync("limited.test", Job("first"), 32768, stop.Token);
    var second = limits.ThrottleAsync("limited.test", Job("second"), 32768, stop.Token);
    await limits.ThrottleAsync("other.test", Job("other"), 32768, stop.Token);
    Check(watch.Elapsed < TimeSpan.FromMilliseconds(300), "Site ayarı ilgisiz hedefi kısıtladı.");
    await Task.WhenAll(first, second);
    Check(watch.Elapsed >= TimeSpan.FromMilliseconds(850), "Site limiti ortak uygulanmadı.");
});
await Verify("Toplu bağlantılar doğrulanır ve tekrarlar ayıklanır", () =>
{
    var result = BatchList.Parse("https://site.test/a.zip?t=1#ilk\nhttps://site.test/a.zip?t=1#diğer  https://site.test/a.zip?t=2\nfile:///C:/x\nhttps://u:p@site.test/f.pdf\nhttp://site.test/b.pdf");
    Check(result.Entries.Count == 3 && result.Duplicate == 1 && result.Invalid == 2, "Toplu liste yanlış ayrıştırıldı.");
    Check(result.Entries[0].FileName == "a.zip" && result.Entries[1].Address.EndsWith("?t=2"), "Dosya adı veya sorgu kayboldu.");
    var overflow = BatchList.Parse(string.Join("\n", Enumerable.Range(0, 103).Select(n => $"https://site.test/{n}.zip")));
    Check(overflow.Entries.Count == 100 && overflow.Overflow == 3, "Toplu liste sınırı uygulanmadı.");
    return Task.CompletedTask;
});
var overnight = new QueueSchedule(23 * 60, 7 * 60, 1 << (int)DayOfWeek.Monday);
Check(overnight.Valid && overnight.IsOpen(new(2026, 11, 30, 23, 0, 0)) &&
      overnight.IsOpen(new(2026, 12, 1, 6, 59, 0)) && !overnight.IsOpen(new(2026, 12, 1, 7, 0, 0)) &&
      !overnight.IsOpen(new(2026, 12, 1, 23, 0, 0)), "Geceyi aşan kuyruk programı yanlış.");
Console.WriteLine("PASS Kuyruk programı gece yarısını ve seçilmiş günleri doğru uygular");
passed++;
await Verify("Eski geçici dosyalar yeniden başlatmada bulunur", async () =>
{
    var job = Job("range");
    job.ETag = "\"v1\"";
    job.Total = server.Data.Length;
    string legacyPath = Path.Combine(job.Folder, $".{job.Id:N}.akis-part");
    File.WriteAllBytes(legacyPath, server.Data[..4096]);
    DownloadStorage.UseExistingArtifacts(job);
    Check(job.PartPath == legacyPath, "Önceki sürümün geçici dosyası tanınmadı.");
    await engine.RunAsync(job, CancellationToken.None);
    EqualFile(job, server.Data);
});
Console.WriteLine($"SONUÇ: {passed} indirme testi başarılı.");

sealed class FixtureHandler(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = send(request);
        response.RequestMessage = request;
        return Task.FromResult(response);
    }
}
sealed class TransferTestClock : TimeProvider
{
    private long ticks;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => ticks;
    internal void Advance(double seconds) => ticks += TimeSpan.FromSeconds(seconds).Ticks;
}

sealed class TestServer : IAsyncDisposable
{
    readonly TcpListener listener = new(IPAddress.Loopback, 0);
    readonly CancellationTokenSource stop = new();
    readonly Task accept;
    readonly ConcurrentBag<Task> handlers = new();
    public byte[] Data { get; } = Enumerable.Range(0, 1024 * 1024).Select(i => (byte)(i * 31 % 251)).ToArray();
    public byte[] Large { get; } = Enumerable.Range(0, 21 * 1024 * 1024).Select(i => (byte)(i * 31 % 251)).ToArray();
    private readonly Lazy<byte[]> big = new(() =>
    {
        var data = new byte[256 * 1024 * 1024];
        new Random(54).NextBytes(data);
        return data;
    });
    public byte[] Big => big.Value;
    public byte[] Replacement { get; } = Enumerable.Repeat((byte)157, 21 * 1024 * 1024).ToArray();
    public ConcurrentQueue<(string Path, string Range, string Validator, DateTimeOffset Time)> Hits { get; } = new();
    private readonly ConcurrentDictionary<string, int> requests = new();
    private readonly object parallelGate = new();
    private readonly TaskCompletionSource pressureWaveOpen = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int pressureActive;
    private DateTimeOffset pressureUntil;
    public int PressurePeak { get; private set; }
    public DateTimeOffset PressureUntil { get { lock (parallelGate) return pressureUntil; } }
    private readonly TaskCompletionSource donorHeadersSent = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource donatedRangeRequested = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource resumeLargeRequests = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public void ResumeLargeRequests() => resumeLargeRequests.TrySetResult();
    private int activeParallel;
    private int retryInitialRanges;
    private int retryProbes;
    private int retryActive;
    private volatile bool retryBodyDropped;
    private int retryBackoffSent;
    private int localInitialRanges;
    private int localPeersFinished;
    private const int LocalRangeSize = 64 * 1024 * 1024;
    private const int LocalFirstBlock = 4 * 1024 * 1024;
    private readonly TaskCompletionSource localRangesOpen = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource localRetryStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource localPeerFinished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public int LocalPeersFinished => Volatile.Read(ref localPeersFinished);
    private readonly TaskCompletionSource initialRetryRangesOpen = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource retryResumed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public int RetryProbes => Volatile.Read(ref retryProbes);
    public int RetryPeak { get; private set; }
    private volatile bool renewLinkExpired;
    public void ExpireRenewLink() => renewLinkExpired = true;
    public int PeakParallel { get; private set; }
    public bool RangeWasDonated { get; private set; }
    public string Url { get; }
    public TestServer()
    {
        listener.Start(); Url = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/";
        accept = Accept();
    }
    async Task Accept()
    {
        try { while (!stop.IsCancellationRequested) { var client = await listener.AcceptTcpClientAsync(stop.Token); handlers.Add(Handle(client)); } }
        catch (OperationCanceledException) { }
    }
    async Task Handle(TcpClient client)
    {
        using (client)
        try
        {
            var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, true);
            string first = await reader.ReadLineAsync() ?? "";
            string method = first.Split(' ')[0];
            string path = first.Split(' ')[1];
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            while (await reader.ReadLineAsync() is { Length: > 0 } line)
            { int colon = line.IndexOf(':'); if (colon > 0) headers[line[..colon]] = line[(colon + 1)..].Trim(); }
            headers.TryGetValue("Range", out var range); headers.TryGetValue("If-Range", out var validator);
            string address = path;
            path = path.Split('?')[0];
            bool signedRenew = path == "/parallel-renew-token";
            bool signedOld = signedRenew && address.EndsWith("?token=old", StringComparison.Ordinal);
            Hits.Enqueue((path, range ?? "", validator ?? "", DateTimeOffset.UtcNow));
            int requestNumber = requests.AddOrUpdate(path, 1, (_, previous) => previous + 1);
            if (path == "/host-pressure" && requestNumber <= 4)
            {
                if (requestNumber == 4) pressureWaveOpen.TrySetResult();
                await pressureWaveOpen.Task.WaitAsync(stop.Token);
                var now = DateTimeOffset.UtcNow;
                var date = DateTimeOffset.FromUnixTimeSeconds(now.ToUnixTimeSeconds() + 3);
                bool sendDate = requestNumber % 2 == 0;
                string status = sendDate ? "503 Service Unavailable" : "429 Too Many Requests";
                string retryAfter = sendDate ? date.ToString("R") : "1";
                lock (parallelGate)
                {
                    var until = sendDate ? date : now.AddSeconds(1);
                    if (until > pressureUntil) pressureUntil = until;
                }
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nRetry-After: {retryAfter}\r\nConnection: close\r\nContent-Length: 0\r\n\r\n"), stop.Token);
                return;
            }
            if (path == "/missing" || path == "/retry-pause" || path == "/busy" && requestNumber == 1)
            {
                string error = path switch
                {
                    "/busy" => "429 Too Many Requests\r\nRetry-After: 1",
                    "/retry-pause" => "503 Service Unavailable\r\nRetry-After: 60",
                    _ => "404 Not Found"
                };
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {error}\r\nConnection: close\r\nContent-Length: 0\r\n\r\n"), stop.Token);
                return;
            }

            if (path == "/parallel-large-pause" && range == "bytes=0-0" && resumeLargeRequests.Task.IsCompleted)
            {
                await stream.WriteAsync("HTTP/1.1 503 Service Unavailable\r\nConnection: close\r\nContent-Length: 0\r\n\r\n"u8.ToArray(), stop.Token);
                return;
            }
            if (signedOld && renewLinkExpired)
            {
                await stream.WriteAsync("HTTP/1.1 410 Gone\r\nConnection: close\r\nContent-Length: 0\r\n\r\n"u8.ToArray(), stop.Token);
                return;
            }
            bool differentSignedContent = signedRenew && address.EndsWith("?token=different", StringComparison.Ordinal);
            bool replaced = path == "/parallel-changed" && requestNumber > 2;
            string etag = path == "/changed" || replaced ? "\"v2\"" : "\"v1\"";
            byte[] data = path is "/parallel-large" or "/parallel-large-pause" or "/parallel-retry" or "/parallel-local-retry" ? Big :
                replaced || differentSignedContent ? Replacement : path.StartsWith("/parallel") ? Large :
                path.StartsWith("/rate-") ? Data[..262144] : Data;
            int offset = 0;
            int final = data.Length - 1;
            bool partial = path is not ("/ignore" or "/changed" or "/noetag" or "/parallel-fallback") && range != null && validator == etag;
            if (partial)
            {
                string[] bounds = range!["bytes=".Length..].Split('-');
                offset = int.Parse(bounds[0]);
                if (bounds[1].Length > 0) final = int.Parse(bounds[1]);
            }
            bool retryFixture = path == "/parallel-retry" && partial;
            if (retryFixture && final == offset) Interlocked.Increment(ref retryProbes);
            bool retryDataRange = retryFixture && final > offset;
            if (retryDataRange && retryBodyDropped && Interlocked.CompareExchange(ref retryBackoffSent, 1, 0) == 0)
            {
                await stream.WriteAsync("HTTP/1.1 502 Bad Gateway\r\nRetry-After: 0\r\nConnection: close\r\nContent-Length: 0\r\n\r\n"u8.ToArray(), stop.Token);
                return;
            }
            bool retryFailureRound = retryDataRange && !retryBodyDropped;
            if (retryFailureRound && Interlocked.Increment(ref retryInitialRanges) == 4)
                initialRetryRangesOpen.TrySetResult();
            bool trackRetryRange = retryDataRange && !retryFailureRound;
            if (trackRetryRange)
            {
                retryResumed.TrySetResult();
                lock (parallelGate) RetryPeak = Math.Max(RetryPeak, ++retryActive);
            }
            if (retryFailureRound && offset != 0)
            {
                await retryResumed.Task.WaitAsync(stop.Token);
                return;
            }

            bool localRange = path == "/parallel-local-retry" && partial && final > offset;
            bool localFirst = localRange && offset == 0;
            bool localPeer = localRange && offset >= LocalRangeSize && offset % LocalRangeSize == 0;
            bool localRetry = localRange && offset == LocalFirstBlock;
            if ((localFirst || localPeer) && Interlocked.Increment(ref localInitialRanges) == 4)
                localRangesOpen.TrySetResult();

            bool trackPressure = path is "/host-pressure" or "/host-pressure-follow";
            if (trackPressure)
            {
                lock (parallelGate) PressurePeak = Math.Max(PressurePeak, ++pressureActive);
            }
            bool countParallel = path is "/parallel" or "/parallel-large" && partial && final > offset;
            bool pauseLarge = path == "/parallel-large-pause" && partial && final > offset &&
                !resumeLargeRequests.Task.IsCompleted;
            bool rebalance = path == "/parallel-rebalance" && partial && final > offset;
            bool trailer = path is "/parallel-trailer" or "/parallel-trailer-bad" && partial && final > offset;
            if (countParallel)
            {
                lock (parallelGate)
                {
                    activeParallel++;
                    PeakParallel = Math.Max(PeakParallel, activeParallel);
                }
            }
            try
            {
                string status = partial ? "206 Partial Content" : "200 OK";
                long contentLength = path == "/oversized" ? long.MaxValue : final - offset + 1;
                string response = $"HTTP/1.1 {status}\r\nConnection: close\r\n";
                response += trailer ? "Transfer-Encoding: chunked\r\nTrailer: Content-Digest\r\n" : $"Content-Length: {contentLength}\r\n";
                if (path == "/filename") response += "Content-Disposition: attachment; filename*=UTF-8''sunucu-%C3%B6nerisi.pdf\r\n";
                if (path == "/login") response += "Content-Type: text/html\r\n";
                if (path != "/noetag") response += $"ETag: {etag}\r\n";
                if (partial) response += $"Content-Range: bytes {(path == "/bad" ? 0 : offset)}-{final}/{data.Length}\r\n";
                if (path is "/digest-ok" or "/digest-bad" or "/parallel" or "/range-digest-bad" or "/refresh-old" or "/refresh-new")
                {
                    byte[] hash = path is "/digest-bad" or "/range-digest-bad" ? new byte[32] : SHA256.HashData(data);
                    string header = path == "/range-digest-bad" ? "Content-Digest" : "Repr-Digest";
                    response += $"{header}: sha-256=:{Convert.ToBase64String(hash)}:\r\n";
                }
                if (localPeer)
                {
                    // A digest keeps each healthy peer on its original response for this test.
                    byte[] hash = SHA256.HashData(data.AsSpan(offset, final - offset + 1));
                    response += $"Content-Digest: sha-256=:{Convert.ToBase64String(hash)}:\r\n";
                }
                response += "\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(response), stop.Token);
                if (path == "/oversized" || method == "HEAD") return;
                int end = final + 1;
                if (retryFailureRound)
                {
                    await initialRetryRangesOpen.Task.WaitAsync(stop.Token);
                    end = 4 * 1024 * 1024;
                }
                if (localFirst)
                {
                    await localRangesOpen.Task.WaitAsync(stop.Token);
                    end = LocalFirstBlock + 32768;
                }
                if (localRetry)
                {
                    localRetryStarted.TrySetResult();
                    await localPeerFinished.Task.WaitAsync(stop.Token);
                }
                if (trackRetryRange) await Task.Delay(50, stop.Token);
                if (pauseLarge) end = Math.Min(offset + 4 * 1024 * 1024, end);
                if (path == "/truncated" || path == "/drop-once" && requestNumber == 1) end = Math.Min(offset + 32000, end);
                if (rebalance && offset == 0)
                {
                    donorHeadersSent.TrySetResult();
                    RangeWasDonated = await Task.WhenAny(donatedRangeRequested.Task, Task.Delay(TimeSpan.FromSeconds(5), stop.Token)) ==
                        donatedRangeRequested.Task;
                }
                else if (rebalance && offset == 8 * 1024 * 1024)
                    donatedRangeRequested.TrySetResult();
                else if (rebalance)
                    await donorHeadersSent.Task.WaitAsync(stop.Token);
                else if ((path is "/parallel-pause" or "/parallel-corrupt" || signedOld) && partial &&
                    offset != 8 * 1024 * 1024 && end - offset > 1)
                    await Task.Delay(600, stop.Token);
                else if (countParallel) await Task.Delay(40, stop.Token);
                if (trackPressure) await Task.Delay(120, stop.Token);
                for (int at = offset; at < end; at += 16384)
                {
                    int size = Math.Min(16384, end - at);
                    if (trailer) await stream.WriteAsync(Encoding.ASCII.GetBytes($"{size:x}\r\n"), stop.Token);
                    await stream.WriteAsync(data.AsMemory(at, size), stop.Token);
                    if (trailer) await stream.WriteAsync("\r\n"u8.ToArray(), stop.Token);
                    if (localPeer && at == offset) await localRetryStarted.Task.WaitAsync(stop.Token);
                    if (path is "/slow" or "/crash" or "/refresh-old") await Task.Delay(5, stop.Token);
                }
                if (localPeer)
                {
                    Interlocked.Increment(ref localPeersFinished);
                    localPeerFinished.TrySetResult();
                }
                if (retryFailureRound) retryBodyDropped = true;
                if (pauseLarge) await resumeLargeRequests.Task.WaitAsync(stop.Token);
                if (trailer)
                {
                    byte[] hash = path == "/parallel-trailer-bad" && offset == 0 ? new byte[32] :
                        SHA256.HashData(data.AsSpan(offset, end - offset));
                    await stream.WriteAsync(Encoding.ASCII.GetBytes($"0\r\nContent-Digest: sha-256=:{Convert.ToBase64String(hash)}:\r\n\r\n"), stop.Token);
                }
            }
            finally
            {
                if (trackPressure)
                {
                    lock (parallelGate) pressureActive--;
                }
                if (trackRetryRange)
                {
                    lock (parallelGate) retryActive--;
                }
                if (countParallel)
                {
                    lock (parallelGate)
                    {
                        activeParallel--;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException) { }
    }
    public async ValueTask DisposeAsync()
    {
        stop.Cancel(); listener.Stop(); await accept; await Task.WhenAll(handlers); stop.Dispose();
    }
}







