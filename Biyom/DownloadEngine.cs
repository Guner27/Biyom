using System.Net.Http;
using System.ComponentModel;
using System.Net;
using System.Net.Http.Headers;
using System.IO;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace Biyom;

public sealed record DownloadPart(long Start, long End, long Received, string Status)
{
    public double Percent => 100.0 * Received / (End - Start + 1);
    public string RangeText => $"{Start:N0} – {End:N0}";
    public string BytesText => DownloadJob.Format(Received) + " / " + DownloadJob.Format(End - Start + 1);
}

internal sealed record TransferPartLane(string Label, DownloadPart[] Parts);

public sealed class DownloadJob : INotifyPropertyChanged
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Url { get; set; } = "";
    public string Folder { get; set; } = "";
    public string FileName { get; set; } = "";
    public DateTimeOffset? DateAdded { get; set; }
    public bool Youtube { get; set; }
    public int VideoHeight { get; set; }
    public int AudioBitrate { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Biyom.Bridge.YoutubeMusicInfo? Music { get; set; }
    [JsonIgnore] internal DownloadPreparation<PreparedYoutubeSource>? YoutubePreparation { get; set; }
    [JsonIgnore] internal DownloadPreparation<DownloadEngine.PrefetchedFile>? HttpPreparation { get; set; }
    public string StreamMime { get; set; } = "";
    public string VideoId { get; set; } = "";
    public string AudioId { get; set; } = "";
    public Biyom.Bridge.MediaSelection? SelectedMediaTracks { get; set; }
    public string StreamKey { get; set; } = "";
    public string HlsVideoPlaylist { get; set; } = "";
    public string HlsAudioPlaylist { get; set; } = "";
    public string SubtitleFormat { get; set; } = "";
    public int SubtitleBytes { get; set; }
    public int RecordingSeconds { get; set; }
    [JsonIgnore] internal bool IsLiveRecording => RecordingSeconds > 0;
    [JsonIgnore] internal double RecordedSeconds { get; set; }
    [JsonIgnore] public bool UsesMediaTool => IsLiveRecording || Youtube || StreamMime.Length > 0 || SubtitleFormat.Length > 0;
    [JsonIgnore] internal string TransferStage { get; set; } = "";
    [JsonIgnore] internal bool IsProcessing { get; set; }
    [JsonIgnore] internal double? ProcessingPercent { get; set; }
    [JsonIgnore] public string DisplayStatus => TransferStage.Length == 0 ? Status : TransferStage;
    [JsonIgnore] public bool? ResumeSupported { get; internal set; }
    [JsonIgnore] public string ResumeSupportText => ResumeSupported switch { true => "Evet", false => "Hayır", _ => "Bilinmiyor" };
    [JsonIgnore] public DownloadPart[] Parts { get; internal set; } = [];
    [JsonIgnore] internal MediaTrackProgress[] MediaTracks { get; set; } = [];
    [JsonIgnore] internal TransferPartLane[] MediaPartLanes { get; set; } = [];
    public string Container { get; set; } = "mkv";
    public bool MediaOnly { get; set; }
    public bool ImageOnly { get; set; }
    public int BrowserImageLength { get; set; }
    [JsonIgnore] public bool IsBrowserImage => BrowserImageLength > 0;
    public bool GeneralFile { get; set; }
    public bool UseServerName { get; set; }
    public string SourcePage { get; set; } = "";
    public bool NeedsSession { get; set; }
    public string QueueName { get; set; } = "Genel";
    public string? CategoryOverride { get; set; }
    [JsonIgnore] public string DisplayCategory => CategoryOverride is { } value && DownloadPreferences.Categories.Contains(value)
        ? value : DownloadPreferences.Category(FileName);
    public bool ResumeOnSchedule { get; set; }
    public bool HighPriority { get; set; }
    public int ConnectionLimit { get; set; }
    public int SpeedLimitKiB { get; set; }
    private long httpRequestsSent;
    private int activeHttpRequests;
    public long HttpRequestsSent
    {
        get => Interlocked.Read(ref httpRequestsSent);
        set => Interlocked.Exchange(ref httpRequestsSent, value);
    }
    [JsonIgnore] internal int ActiveHttpRequests => Volatile.Read(ref activeHttpRequests);

    internal void StartHttpRequest()
    {
        Interlocked.Increment(ref httpRequestsSent);
        Interlocked.Increment(ref activeHttpRequests);
    }

    internal void EndHttpRequest() => Interlocked.Decrement(ref activeHttpRequests);
    [JsonIgnore] public string QueueText => HighPriority ? QueueName + " · Yüksek öncelik" : QueueName;
    [JsonIgnore] public string Cookie { get; set; } = "";
    [JsonIgnore] public string Referer { get; set; } = "";
    public string BrowserRequestId { get; set; } = "";
    public string? ETag { get; set; }
    public long? Total { get; set; }
    public long Received { get; set; }
    public string Status { get; set; } = "Kuyrukta";
    public string Error { get; set; } = "";
    public string FinalPath { get; set; } = "";
    [JsonIgnore] public string? ThumbnailPath => Status == "Tamamlandı" ? FinalPath : null;
    [JsonIgnore] public string DateAddedText => DateAdded?.ToLocalTime().ToString("dd.MM.yyyy HH:mm") ?? "—";
    [JsonIgnore] public double Speed { get; set; }
    private TransferRate? transferRate;
    private long? sampledEstimate;
    [JsonIgnore] internal long? EstimatedTotal { get; set; }
    [JsonIgnore] public string TransferEngine { get; internal set; } = "";
    private bool IsTransferring => Status == "İndiriliyor" && !IsProcessing;
    [JsonIgnore] internal string ArtifactBrand { get; set; } = "biyom";
    [JsonIgnore] internal string? PreparedWorkFolder { get; set; }
    [JsonIgnore] internal bool UsesLegacyArtifacts { get; set; }
    [JsonIgnore] public string PartPath => Path.Combine(DownloadStorage.ArtifactFolder(this), $".{Id:N}.{ArtifactBrand}-part");
    [JsonIgnore] public string SizeText => Total is > 0 ? Format(Total.Value) : "Bilinmiyor";
    [JsonIgnore] public bool SizeIsEstimated => Total is not > 0 && ReliableEstimate is not null;
    [JsonIgnore] public string TransferSizeText => SizeIsEstimated ? Format(ReliableEstimate!.Value) : SizeText;
    [JsonIgnore] private long? ReliableEstimate => EstimatedTotal is > 0 && EstimatedTotal >= Received ? EstimatedTotal : null;
    [JsonIgnore] public string ReceivedText => Format(Received);
    [JsonIgnore] public string SpeedText => IsTransferring && Speed > 0 ? Format((long)Speed) + "/sn" : "—";
    [JsonIgnore] internal bool UsesNativeStream => StreamKey.Length > 0 || HlsVideoPlaylist.Length > 0;
    [JsonIgnore] private bool HasStreamProgress => UsesNativeStream && MediaTracks.Any(track => track.FragmentCount > 0);
    [JsonIgnore] private bool HasProgress => Total is > 0 || IsLiveRecording || HasStreamProgress || ReliableEstimate is not null;
    [JsonIgnore] public double Percent => Status == "Tamamlandı" ? 100 : IsProcessing ? ProcessingPercent ?? 0 :
        IsLiveRecording ? Math.Min(99.9, RecordedSeconds * 100d / RecordingSeconds) :
        Total is > 0 ? Math.Min(99.9, Received * 100d / Total.Value) :
        HasStreamProgress ? Math.Min(99.9, MediaTracks.Sum(track => track.FragmentIndex) * 100d / MediaTracks.Sum(track => track.FragmentCount)) :
        ReliableEstimate is long estimate ? Math.Min(99.9, Received * 100d / estimate) : 0;
    [JsonIgnore] public bool IsProgressIndeterminate => Status == "Bağlanıyor" || Status == "İndiriliyor" &&
        (IsProcessing ? ProcessingPercent is null : !HasProgress);
    [JsonIgnore] public string ProgressText => Status == "Tamamlandı" ||
        (IsProcessing ? ProcessingPercent.HasValue : HasProgress && !IsProgressIndeterminate) ? $"{Percent:0.0}%" : "—";
    [JsonIgnore] public string RemainingText
    {
        get
        {
            if (IsLiveRecording && IsTransferring)
                return TimeSpan.FromSeconds(Math.Ceiling(RecordingSeconds - RecordedSeconds)).ToString(@"hh\:mm\:ss");
            long sampledBytes = transferRate?.SampledBytes ?? Received;
            bool exact = Total is > 0;
            var size = exact ? Total : transferRate is null ? ReliableEstimate : sampledEstimate;
            if (!IsTransferring || !double.IsFinite(Speed) || Speed <= 0 || sampledBytes < 0 ||
                size is not long total || total <= Math.Max(Received, sampledBytes)) return "—";
            var time = TimeSpan.FromSeconds(Math.Min(Math.Ceiling((total - sampledBytes) / Speed), int.MaxValue));
            return $"{(exact ? "" : "≈ ")}{(long)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}";
        }
    }

    internal void UpdateMediaProgress(MediaTrackProgress[] tracks, bool allTracksPresent, long? fallbackEstimate = null,
        bool reportExactTotal = true)
    {
        MediaTracks = tracks;
        Received = tracks.Sum(track => track.Received);
        Total = reportExactTotal && allTracksPresent && tracks.Length > 0 && tracks.All(track => track.Total is > 0)
            ? SumSizes(tracks.Select(track => track.Total)) : null;
        EstimatedTotal = allTracksPresent && tracks.Length > 0
            ? SumSizes(tracks.Select(track => track.ProjectedTotal)) ?? fallbackEstimate : fallbackEstimate;
    }

    private static long? SumSizes(IEnumerable<long?> sizes)
    {
        long sum = 0;
        foreach (long? size in sizes)
        {
            if (size is not > 0 || size > long.MaxValue - sum) return null;
            sum += size.Value;
        }
        return sum;
    }

    internal void BeginSpeedMeasurement(TimeProvider? clock = null)
    {
        Speed = 0;
        transferRate = new TransferRate(Received, clock);
        sampledEstimate = ReliableEstimate;
    }

    internal void StopSpeedMeasurement()
    {
        transferRate = null;
        sampledEstimate = null;
        Speed = 0;
    }

    internal bool SampleSpeed()
    {
        if (!IsTransferring || transferRate is not { } rate) return false;
        long previousBytes = rate.SampledBytes;
        if (rate.Observe(Received) is not double measured) return false;
        bool changed = measured != Speed || rate.SampledBytes != previousBytes || sampledEstimate != ReliableEstimate;
        sampledEstimate = ReliableEstimate;
        Speed = measured;
        return changed;
    }

    internal void RefreshSpeedEstimate()
    {
        if (!SampleSpeed()) return;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SpeedText)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RemainingText)));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    public static string Format(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double size = bytes; int i = 0;
        while (size >= 1024 && i < units.Length - 1) { size /= 1024; i++; }
        return $"{size:0.##} {units[i]}";
    }
}

public sealed partial class DownloadEngine : IDisposable
{
    private const long ParallelThreshold = 16 * 1024 * 1024;
    private const int BufferSize = 64 * 1024;
    private readonly TransferLimits limits = new();
    private static readonly TimeSpan NetworkTimeout = TimeSpan.FromSeconds(45);
    private readonly HttpClient client;
    private readonly HttpClient firstHopClient;

    public DownloadEngine() : this(CreateHandler(), CreateHandler()) { }

    internal DownloadEngine(HttpMessageHandler ordinaryHandler, HttpMessageHandler authenticatedHandler)
    {
        client = new HttpClient(ordinaryHandler) { Timeout = Timeout.InfiniteTimeSpan };
        firstHopClient = new HttpClient(authenticatedHandler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    private static SocketsHttpHandler CreateHandler() => new()
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.None,
        ConnectTimeout = TimeSpan.FromSeconds(25),
        MaxConnectionsPerServer = NetworkSettings.MaxConnections,
        UseCookies = false
    };
    internal void ConfigureLimits(NetworkSettings settings) => limits.Configure(settings);
    internal void FileLimitsChanged() => limits.FileChanged();
    internal void ForgetLimits(DownloadJob job) => limits.Forget(job);
    internal sealed record FileDigest(string Algorithm, string Value);
    internal sealed record TransferState(string SourceKey, string ResponseKey, string? Tag, long? Total,
        long Committed, long ChunkSize = 0, FileDigest[]? Digests = null,
        string? Destination = null, string? PublishedHash = null, bool Ready = false, bool Positioned = false, bool Prefetched = false);

    internal enum FailurePhase { Request, RequestTimeout, HttpStatus, BodyRead, BodyTimeout, BodyEnded }

    internal sealed class TemporaryFailure(string message, TimeSpan? retryAfter = null, Exception? inner = null,
        FailurePhase? phase = null) : IOException(message, inner)
    {
        internal TimeSpan? RetryAfter { get; } = retryAfter;
        internal FailurePhase? Phase { get; } = phase;
        internal bool IsServerOverload => (InnerException as HttpRequestException)?.StatusCode is
            HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable;
        internal int? RangeCapacity { get; set; }
        internal bool DuringRangeProbe { get; set; }
    }

    private sealed class RangeRejected : IOException;

    public async Task RunAsync(DownloadJob job, CancellationToken token, Action? checkpoint = null)
    {
        job.TransferEngine = "Biyom";
        job.ResumeSupported = job.IsBrowserImage ? false : null;
        job.EstimatedTotal = null;
        DownloadStorage.PrepareArtifacts(job);
        if (job.IsBrowserImage)
        {
            await PublishBrowserImageAsync(job, token, checkpoint);
            return;
        }
        if (await UsePrefetchedFileAsync(job, token, checkpoint)) return;
        var progress = new TransferProgress(job);
        bool allowParallel = true;
        int? retryConnections = null;
        for (int attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var state = LoadTransfer(job);
                if (state?.Ready == true && await TryPublishAsync(job, state, token, checkpoint)) return;
                if (state?.ChunkSize > 0 && allowParallel)
                {
                    try
                    {
                        await DownloadParallelAsync(job, state, progress, retryConnections, token, checkpoint);
                        return;
                    }
                    catch (RangeRejected)
                    {
                        allowParallel = false;
                        DownloadStorage.RemoveParts(job);
                        job.Parts = [];
                    }
                }

                await DownloadSingleAsync(job, progress, allowParallel, retryConnections, token, checkpoint);
                return;
            }
            catch (RangeRejected) when (allowParallel)
            {
                allowParallel = false;
                DownloadStorage.RemoveParts(job);
                job.Parts = [];
                attempt--;
            }
            catch (TemporaryFailure ex) when (attempt < 3)
            {
                TimeSpan delay = ex.RetryAfter ?? TimeSpan.FromSeconds(1 << attempt);
                if (delay > TimeSpan.FromMinutes(5))
                    throw new IOException("Sunucu uzun bir bekleme süresi istedi. Daha sonra Devam Et ile yeniden deneyin.", ex);
                // The host limiter handles 429/503 backoff and raises capacity on recovery.
                if (ex.IsServerOverload)
                    retryConnections = null;
                else if (ex.RangeCapacity is int capacity)
                    retryConnections = attempt == 2 ? 1 : Math.Max(1, capacity / 2);
                job.StopSpeedMeasurement();
                job.Status = "Yeniden denenecek";
                job.Error = $"Geçici indirme hatası. {Math.Ceiling(delay.TotalSeconds)} sn sonra deneme {attempt + 1}/3.";
                job.Refresh();
                checkpoint?.Invoke();
                await Task.Delay(delay, token);
            }
            catch (TemporaryFailure ex)
            {
                throw new IOException("Bağlantı yeniden denemelere rağmen tamamlanamadı. Devam Et ile tekrar deneyebilirsiniz.", ex);
            }
        }
    }

    private async Task DownloadSingleAsync(DownloadJob job, TransferProgress progress, bool allowParallel,
        int? retryConnections, CancellationToken token, Action? checkpoint)
    {
        TransferState? saved = LoadTransfer(job);
        long offset = File.Exists(job.PartPath) ? new FileInfo(job.PartPath).Length : 0;
        if (saved is not null)
        {
            // A crash can leave bytes past the last durable checkpoint.
            offset = saved.ChunkSize == 0 && saved.Committed <= offset ? saved.Committed : 0;
        }
        else if (File.Exists(DownloadStorage.StatePath(job)) || File.Exists(DownloadStorage.BlockReceiptPath(job)))
        {
            offset = 0;
        }

        string? previousTag = saved is null ? job.ETag : saved.Tag;
        string previousKey = saved?.ResponseKey ?? UrlKey(new Uri(job.Url).AbsoluteUri);
        long? previousLength = saved is null ? job.Total : saved.Total;
        bool resume = offset > 0 && (!previousLength.HasValue || offset < previousLength) &&
            StrongTag(previousTag) is not null;

        using var response = await RequestAsync(job.Url, resume ? offset : null, null,
            resume ? previousTag : null, token, job.Cookie, job: job);
        var responseUri = response.RequestMessage!.RequestUri!;
        string responseKey = UrlKey(responseUri.AbsoluteUri);
        if (resume && (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable ||
            (response.StatusCode == HttpStatusCode.PartialContent && responseKey != previousKey)))
        {
            response.Dispose();
            DownloadStorage.RemoveParts(job);
            job.ETag = null;
            job.Total = null;
            await DownloadSingleAsync(job, progress, allowParallel, retryConnections, token, checkpoint);
            return;
        }

        EnsureSuccess(response);
        CheckContent(response, job);
        ApplySuggestedName(job, response);
        TransferState state;
        if (response.StatusCode == HttpStatusCode.PartialContent)
        {
            var range = response.Content.Headers.ContentRange;
            if (!resume || range?.Length is not long length || length <= offset ||
                (previousLength.HasValue && previousLength.Value != length) ||
                !ValidRange(response, offset, length - 1, length, previousTag!, previousKey, requireTag: false))
            {
                if (saved?.Prefetched != true) throw new IOException("Sunucunun devam yanıtı tutarsız. Mevcut kısım korundu.");
                response.Dispose();
                DownloadStorage.RemoveParts(job);
                job.ETag = null;
                job.Total = null;
                await DownloadSingleAsync(job, progress, allowParallel, retryConnections, token, checkpoint);
                return;
            }
            job.ResumeSupported = true;
            state = new(UrlKey(job.Url), responseKey, previousTag, length, offset,
                Digests: CombineDigests(saved?.Digests, ReadDigests(response, full: false)));
        }
        else
        {
            if (response.StatusCode != HttpStatusCode.OK)
                throw new IOException($"Desteklenmeyen HTTP yanıtı: {(int)response.StatusCode}.");
            var tag = StrongTag(response.Headers.ETag?.ToString());
            long? total = response.Content.Headers.ContentLength;
            state = new(UrlKey(job.Url), responseKey, tag, total, 0, Digests: ReadDigests(response, full: true));
            if (allowParallel && limits.WorkerCapacity(job, HostKey(responseUri), includeLearnedLimit: false) > 1 && !resume && offset == 0 && tag is not null &&
                total is >= ParallelThreshold and <= long.MaxValue / 2 &&
                DownloadStorage.HasSpace(job.Folder, total.Value))
            {
                long chunkSize = CheckpointBlockSize(total!.Value);
                response.Dispose();
                DownloadStorage.RemoveParts(job);
                await DownloadParallelAsync(job, state with { ChunkSize = chunkSize, Positioned = true }, progress, retryConnections, token, checkpoint);
                return;
            }
            job.ResumeSupported = tag is null || resume || !allowParallel || response.Headers.AcceptRanges.Contains("none", StringComparer.OrdinalIgnoreCase)
                ? false : response.Headers.AcceptRanges.Contains("bytes", StringComparer.OrdinalIgnoreCase) ? true : null;
            offset = 0;
        }

        DownloadStorage.RequireSpace(job.Folder, state.Total is long size
            ? size - offset - Math.Max(0, (File.Exists(job.PartPath) ? new FileInfo(job.PartPath).Length : 0) - offset)
            : 0);
        await using var target = new FileStream(job.PartPath, FileMode.OpenOrCreate, FileAccess.Write,
            FileShare.Read, BufferSize, FileOptions.Asynchronous);
        target.SetLength(offset);
        target.Position = offset;
        // Persist the new resource identity only after the old bytes have been truncated durably.
        target.Flush(true);
        SaveTransfer(job, state);
        job.ETag = state.Tag;
        progress.Begin(offset, state.Total);
        checkpoint?.Invoke();
        long received = offset;
        long committed = offset;
        bool partialResponse = response.StatusCode == HttpStatusCode.PartialContent;
        bool hasRangeDigest = partialResponse && ReadContentDigests(response).Length > 0;
        using var rangeSha256 = partialResponse ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
        using var rangeSha512 = partialResponse ? IncrementalHash.CreateHash(HashAlgorithmName.SHA512) : null;
        try
        {
            await CopyResponseAsync(response, target, state.Total - offset, token, job, (buffer, count) =>
            {
                rangeSha256?.AppendData(buffer, 0, count);
                rangeSha512?.AppendData(buffer, 0, count);
                received += count;
                progress.Add(count);
                if (received - committed >= 4 * 1024 * 1024 &&
                    !hasRangeDigest)
                {
                    target.Flush(true);
                    SaveTransfer(job, state with { Committed = received });
                    committed = received;
                    if (state.Total is null) DownloadStorage.RequireSpace(job.Folder, 0);
                }
            });
        }
        catch (Exception ex) when (ex is TemporaryFailure or OperationCanceledException)
        {
            target.Flush(true);
            SaveTransfer(job, state with { Committed = ResumeCheckpoint() });
            throw;
        }

        if (rangeSha256 is not null)
        {
            string sha256 = Convert.ToBase64String(rangeSha256.GetHashAndReset());
            string sha512 = Convert.ToBase64String(rangeSha512!.GetHashAndReset());
            if (ReadContentDigests(response).Any(digest => digest.Value != (digest.Algorithm == "sha-256" ? sha256 : sha512)))
            {
                target.SetLength(offset);
                target.Flush(true);
                SaveTransfer(job, state);
                job.Received = offset;
                throw new ChecksumMismatch();
            }
        }

        target.Flush(true);
        await target.DisposeAsync();
        var digests = CombineDigests(state.Digests, ReadDigests(response, response.StatusCode == HttpStatusCode.OK));
        await VerifyAndPublishAsync(job, state with { Total = received, Committed = received, Digests = digests },
            token, checkpoint);

        long ResumeCheckpoint() => hasRangeDigest ? offset : received;
    }

    private async Task<HttpResponseMessage> RequestAsync(string url, long? from, long? to, string? tag,
        CancellationToken token, string cookie = "", HttpMethod? method = null, DownloadJob? job = null, TransferLimits.Lease? initialLease = null, Func<Uri, Uri?>? streamReferer = null, bool revalidate = false)
    {
        var uri = new Uri(url);
        for (int hop = 0; hop <= 12; hop++)
        {
            string host = HostKey(uri);
            var lease = hop == 0 && initialLease is not null ? initialLease : await limits.AcquireAsync(host, job, token);
            HttpResponseMessage? response = null;
            DownloadJob? tracked = null;
            try
            {
                using var request = new HttpRequestMessage(method ?? HttpMethod.Get, uri);
                request.Headers.AcceptEncoding.ParseAdd("identity");
                if (revalidate) request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
                if (from.HasValue) request.Headers.Range = new RangeHeaderValue(from, to);
                if (tag is not null) request.Headers.IfRange = new RangeConditionHeaderValue(EntityTagHeaderValue.Parse(tag));
                if (hop == 0 && job is { Referer.Length: > 0 } && string.Equals(url, job.Url, StringComparison.Ordinal) &&
                    Uri.TryCreate(job.Referer, UriKind.Absolute, out var referer) &&
                    referer.Scheme is "http" or "https" && referer.UserInfo.Length == 0 && referer.Fragment.Length == 0 &&
                    (uri.Scheme == "https" || referer.Scheme == "http"))
                    request.Headers.Referrer = referer;
                if (streamReferer is not null) request.Headers.Referrer = streamReferer(uri);
                else if (job is { ImageOnly: true }) request.Headers.Referrer = ImageReferer(job.SourcePage, uri);
                var sender = client;
                if (hop == 0 && cookie.Length > 0)
                {
                    if (uri.Scheme != "https") throw new IOException("Tarayıcı oturumu HTTPS gerektirir.");
                    request.Headers.TryAddWithoutValidation("Cookie", cookie);
                    sender = firstHopClient;
                }
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(NetworkTimeout);
                if (job is { UsesMediaTool: false, IsBrowserImage: false })
                {
                    tracked = job;
                    tracked.StartHttpRequest();
                }
                response = await sender.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                limits.ObserveResponse(lease, response.StatusCode, RetryDelay(response));
                if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308) || response.Headers.Location is not { } location)
                {
                    var result = new LeasedResponse(response, lease, tracked);
                    tracked = null;
                    response = null;
                    lease = null!;
                    return result;
                }

                var redirect = location.IsAbsoluteUri ? location : new Uri(uri, location);
                if (redirect.Scheme is not ("http" or "https") || redirect.UserInfo.Length != 0 ||
                    (uri.Scheme == "https" && redirect.Scheme != "https"))
                    throw new IOException("Güvenli yönlendirme adresi bulunamadı.");
                uri = redirect;
            }
            catch (OperationCanceledException ex) when (!token.IsCancellationRequested)
            { throw new TemporaryFailure("Sunucu yanıt vermedi.", inner: ex, phase: FailurePhase.RequestTimeout); }
            catch (HttpRequestException ex) when (ex.HttpRequestError is HttpRequestError.NameResolutionError or
                HttpRequestError.ConnectionError or HttpRequestError.ResponseEnded or HttpRequestError.Unknown)
            { throw new TemporaryFailure("Sunucuya bağlanılamadı.", inner: ex, phase: FailurePhase.Request); }
            finally
            {
                try { response?.Dispose(); }
                finally
                {
                    tracked?.EndHttpRequest();
                    lease?.Dispose();
                }
            }
        }
        throw new IOException("İndirme bağlantısı çok fazla kez yönlendirildi.");
    }

    private static string HostKey(Uri uri) => uri.IdnHost.TrimEnd('.').ToLowerInvariant();

    private sealed class LeasedResponse : HttpResponseMessage
    {
        private readonly HttpResponseMessage original;
        private readonly IDisposable lease;

        private DownloadJob? tracked;

        public LeasedResponse(HttpResponseMessage response, IDisposable lease, DownloadJob? tracked) : base(response.StatusCode)
        {
            original = response;
            this.lease = lease;
            this.tracked = tracked;
            RequestMessage = response.RequestMessage;
            Version = response.Version;
            Content = response.Content;
            foreach (var header in response.Headers) Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        public HttpResponseMessage Original => original;

        protected override void Dispose(bool disposing)
        {
            try
            {
                if (disposing) original.Dispose();
                base.Dispose(disposing);
            }
            finally
            {
                if (disposing)
                {
                    Interlocked.Exchange(ref tracked, null)?.EndHttpRequest();
                    lease.Dispose();
                }
            }
        }
    }
    private static TimeSpan? RetryDelay(HttpResponseMessage response)
    {
        var header = response.Headers.RetryAfter;
        var delay = header?.Delta ?? (header?.Date is { } date ? date - DateTimeOffset.UtcNow : null);
        return delay < TimeSpan.Zero ? TimeSpan.Zero : delay;
    }

    private static void EnsureSuccess(HttpResponseMessage response)
    {
        int status = (int)response.StatusCode;
        if (status is 408 or 429 or 500 or 502 or 503 or 504)
        {
            throw new TemporaryFailure($"Geçici HTTP hatası: {status}.", RetryDelay(response),
                new HttpRequestException(null, null, response.StatusCode), FailurePhase.HttpStatus);
        }
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"Sunucu HTTP {status} yanıtı verdi.", null, response.StatusCode);
    }

    private static void CheckContent(HttpResponseMessage response, DownloadJob job)
    {
        if (response.Content.Headers.ContentEncoding.Any(value => !value.Equals("identity", StringComparison.OrdinalIgnoreCase)))
            throw new IOException("Sunucu beklenmeyen bir içerik kodlaması döndürdü.");
        string? type = response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant();
        if (job.ImageOnly && !IsImageResponse(response))
            throw new IOException("Sunucu beklenen görsel dosyasını döndürmedi.");
        if (job.GeneralFile && (type is "text/html" or "application/xhtml+xml") &&
            !new[] { ".html", ".htm", ".xhtml" }.Contains(Path.GetExtension(job.FileName).ToLowerInvariant()) &&
            !string.Equals(response.Content.Headers.ContentDisposition?.DispositionType, "attachment", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Sunucu dosya yerine bir web sayfası döndürdü. Bağlantıyı veya tarayıcı oturumunu kontrol edin.");
        if (job.MediaOnly && response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant() is
            not ("video/mp4" or "video/webm" or "video/ogg" or "video/x-matroska" or "application/octet-stream" or "binary/octet-stream"))
            throw new IOException("Bağlantı desteklenen bir video dosyası döndürmedi.");
    }

    private static string UrlKey(string url) =>
        Convert.ToBase64String(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(url)));

    private static string? StrongTag(string? value) =>
        EntityTagHeaderValue.TryParse(value, out var tag) && !tag.IsWeak && tag.Tag != "*" ? tag.ToString() : null;

    private static bool ValidRange(HttpResponseMessage response, long from, long to, long total,
        string tag, string responseKey, bool requireTag)
    {
        var range = response.Content.Headers.ContentRange;
        var responseTag = response.Headers.ETag;
        return response.StatusCode == HttpStatusCode.PartialContent &&
            response.RequestMessage?.RequestUri is { } uri && UrlKey(uri.AbsoluteUri) == responseKey &&
            range?.Unit.Equals("bytes", StringComparison.OrdinalIgnoreCase) == true &&
            range.From == from && range.To == to && range.Length == total &&
            (response.Content.Headers.ContentLength is not long count || count == to - from + 1) &&
            (responseTag is null ? !requireTag : !responseTag.IsWeak && responseTag.ToString() == tag);
    }

    private async Task CopyResponseAsync(HttpResponseMessage response, Stream target, long? expected,
        CancellationToken token, DownloadJob? job, Action<byte[], int> onWrite)
    {
        await using var source = await response.Content.ReadAsStreamAsync(token);
        byte[] buffer = new byte[BufferSize];
        long remaining = expected ?? long.MaxValue;
        string host = HostKey(response.RequestMessage!.RequestUri!);
        while (true)
        {
            int count = await ReadResponseAsync(source, buffer, token);
            if (count == 0) break;
            if (count > remaining) throw new IOException("Sunucu beklenenden fazla veri gönderdi.");
            if (job is not null) await limits.ThrottleAsync(host, job, count, token);
            await target.WriteAsync(buffer.AsMemory(0, count), token);
            remaining -= count;
            onWrite(buffer, count);
        }
        if (expected.HasValue && remaining != 0)
            throw new TemporaryFailure("Bağlantı dosya tamamlanmadan kapandı.", phase: FailurePhase.BodyEnded);
    }

    private static async ValueTask<int> ReadResponseAsync(Stream source, Memory<byte> buffer, CancellationToken token)
    {
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
        idle.CancelAfter(NetworkTimeout);
        try { return await source.ReadAsync(buffer, idle.Token); }
        catch (Exception ex) when (!token.IsCancellationRequested && ex is OperationCanceledException or IOException or HttpRequestException)
        {
            throw new TemporaryFailure("Sunucu veri göndermeyi durdurdu.", inner: ex,
                phase: ex is OperationCanceledException ? FailurePhase.BodyTimeout : FailurePhase.BodyRead);
        }
    }

    private sealed class TransferProgress(DownloadJob job)
    {
        private readonly Stopwatch clock = new();

        public void Begin(long received, long? total)
        {
            job.TransferStage = "";
            job.IsProcessing = false;
            job.Received = received;
            job.Total = total;
            job.BeginSpeedMeasurement();
            job.Status = "İndiriliyor";
            job.Error = "";
            clock.Restart();
            job.Refresh();
        }

        public void Add(int count)
        {
            job.Received += count;
            if (clock.ElapsedMilliseconds < 250) return;
            job.SampleSpeed();
            clock.Restart();
            job.Refresh();
        }
    }
    public static string SafeName(string text)
    {
        text = Path.GetFileName(text.Replace('\\', '/'));
        foreach (char c in Path.GetInvalidFileNameChars()) text = text.Replace(c, '_');
        text = text.Trim().TrimEnd('.');
        if (string.IsNullOrWhiteSpace(text)) return "indirme.bin";
        var stem = text.Split('.')[0].ToUpperInvariant();
        if (new[] { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" }.Contains(stem)) text = "_" + text;
        return text.Length > 160 ? text[..140] + Path.GetExtension(text)[..Math.Min(15, Path.GetExtension(text).Length)] : text;
    }
    public void Dispose() { client.Dispose(); firstHopClient.Dispose(); }
}










