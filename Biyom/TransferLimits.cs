using System.Diagnostics;

namespace Biyom;

internal sealed record SiteLimit(string Host, int Connections, int SpeedKiB);
internal sealed record NetworkSettings(int Connections = 8, int SpeedKiB = 0,
    int DefaultSiteConnections = 4, int DefaultFileConnections = 4, SiteLimit[]? Sites = null)
{
    internal const int MaxSpeed = 1_048_576;
    internal const int MaxConnections = 32;
    internal NetworkSettings Normalize() => new(
        Math.Clamp(Connections, 1, MaxConnections), Math.Clamp(SpeedKiB, 0, MaxSpeed),
        Math.Clamp(DefaultSiteConnections, 1, MaxConnections), Math.Clamp(DefaultFileConnections, 1, MaxConnections),
        (Sites ?? []).Where(site => site is not null && HostName(site.Host) is not null)
            .Select(site => new SiteLimit(HostName(site.Host)!, Math.Clamp(site.Connections, 1, MaxConnections),
                Math.Clamp(site.SpeedKiB, 0, MaxSpeed)))
            .DistinctBy(site => site.Host).ToArray());

    internal SiteLimit? Site(string host) => Sites?.FirstOrDefault(site => site.Host == host);

    internal static string? HostName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        string text = value.Trim();
        if (text.Any(character => char.IsControl(character) || char.IsWhiteSpace(character))) return null;
        string address = text.Contains("://", StringComparison.Ordinal) ? text : "https://" + text;
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            uri.UserInfo.Length != 0 || uri.Host.Length == 0 || uri.AbsolutePath != "/" ||
            uri.Query.Length != 0 || uri.Fragment.Length != 0 || !uri.IsDefaultPort)
            return null;
        return uri.IdnHost.TrimEnd('.').ToLowerInvariant();
    }
}

internal sealed class TransferLimits
{
    private readonly object gate = new();
    private readonly Dictionary<string, int> activeSites = new();
    private readonly Dictionary<Guid, int> activeFiles = new();
    private readonly Dictionary<string, RateBucket> siteRates = new();
    private readonly Dictionary<Guid, RateBucket> fileRates = new();
    private readonly RateBucket globalRate = new();
    private NetworkSettings settings = new();
    private int active;
    private TaskCompletionSource changed = Signals();

    internal void Configure(NetworkSettings updated)
    {
        lock (gate)
        {
            settings = updated.Normalize();
            foreach (string host in siteRates.Keys.Where(host => settings.Site(host)?.SpeedKiB is not > 0).ToArray())
                siteRates.Remove(host);
            Signal();
        }
    }

    internal void Forget(DownloadJob job)
    {
        lock (gate) fileRates.Remove(job.Id);
    }

    internal void FileChanged()
    {
        lock (gate) Signal();
    }

    internal int WorkerCapacity(DownloadJob job, string host)
    {
        lock (gate)
        {
            int capacity = Math.Min(settings.Connections, FileConnections(job));
            return Math.Min(capacity, settings.Site(host)?.Connections ?? settings.DefaultSiteConnections);
        }
    }

    private int FileConnections(DownloadJob job) =>
        job.ConnectionLimit > 0 ? Math.Clamp(job.ConnectionLimit, 1, NetworkSettings.MaxConnections) : settings.DefaultFileConnections;

    internal async Task<IDisposable> AcquireAsync(string host, DownloadJob? job, CancellationToken token)
    {
        while (true)
        {
            Task wait;
            lock (gate)
            {
                token.ThrowIfCancellationRequested();
                int siteCount = activeSites.GetValueOrDefault(host);
                int siteLimit = settings.Site(host)?.Connections ?? settings.DefaultSiteConnections;
                int fileCount = job is null ? 0 : activeFiles.GetValueOrDefault(job.Id);
                if (active < settings.Connections && siteCount < siteLimit &&
                    (job is null || fileCount < FileConnections(job)))
                {
                    active++;
                    activeSites[host] = siteCount + 1;
                    if (job is not null) activeFiles[job.Id] = fileCount + 1;
                    return new Lease(this, host, job?.Id);
                }
                wait = changed.Task;
            }
            await wait.WaitAsync(token);
        }
    }

    internal async Task ThrottleAsync(string host, DownloadJob job, int bytes, CancellationToken token)
    {
        while (bytes > 0)
        {
            Task signal;
            double seconds;
            lock (gate)
            {
                token.ThrowIfCancellationRequested();
                int siteSpeed = settings.Site(host)?.SpeedKiB ?? 0;
                int fileSpeed = job.SpeedLimitKiB;
                int globalSpeed = settings.SpeedKiB;
                if (siteSpeed <= 0 && fileSpeed <= 0 && globalSpeed <= 0) return;

                long now = Stopwatch.GetTimestamp();
                var site = siteSpeed > 0 ? GetBucket(siteRates, host) : null;
                var file = fileSpeed > 0 ? GetBucket(fileRates, job.Id) : null;
                int chunk = Math.Min(bytes, 8 * 1024);
                if (globalSpeed > 0) chunk = Math.Min(chunk, RateBucket.Capacity(globalSpeed));
                if (siteSpeed > 0) chunk = Math.Min(chunk, RateBucket.Capacity(siteSpeed));
                if (fileSpeed > 0) chunk = Math.Min(chunk, RateBucket.Capacity(fileSpeed));

                seconds = Math.Max(globalRate.WaitSeconds(globalSpeed, chunk, now),
                    Math.Max(site?.WaitSeconds(siteSpeed, chunk, now) ?? 0, file?.WaitSeconds(fileSpeed, chunk, now) ?? 0));
                if (seconds <= 0)
                {
                    globalRate.Consume(chunk);
                    site?.Consume(chunk);
                    file?.Consume(chunk);
                    bytes -= chunk;
                    continue;
                }
                signal = changed.Task;
            }
            try { await signal.WaitAsync(TimeSpan.FromMilliseconds(Math.Clamp(seconds * 1000, 1, 250)), token); }
            catch (TimeoutException) { }
        }
    }

    private static RateBucket GetBucket<TKey>(Dictionary<TKey, RateBucket> buckets, TKey key) where TKey : notnull
    {
        if (!buckets.TryGetValue(key, out var bucket)) buckets[key] = bucket = new();
        return bucket;
    }

    private void Release(string host, Guid? job)
    {
        lock (gate)
        {
            active--;
            if (--activeSites[host] == 0) activeSites.Remove(host);
            if (job.HasValue && --activeFiles[job.Value] == 0) activeFiles.Remove(job.Value);
            Signal();
        }
    }

    private static TaskCompletionSource Signals() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private void Signal()
    {
        var previous = changed;
        changed = Signals();
        previous.TrySetResult();
    }

    private sealed class Lease(TransferLimits owner, string host, Guid? job) : IDisposable
    {
        private int disposed;
        public void Dispose() { if (Interlocked.Exchange(ref disposed, 1) == 0) owner.Release(host, job); }
    }

    private sealed class RateBucket
    {
        private long time = Stopwatch.GetTimestamp();
        private int rate;
        private double balance;

        public static int Capacity(int speedKiB) => Math.Clamp(speedKiB, 1, NetworkSettings.MaxSpeed) * 1024 / 4;

        public double WaitSeconds(int speedKiB, int bytes, long now)
        {
            if (speedKiB <= 0) { rate = 0; balance = 0; time = now; return 0; }
            int speed = Math.Clamp(speedKiB, 1, NetworkSettings.MaxSpeed) * 1024;
            if (rate != speed) { rate = speed; balance = 0; time = now; }
            balance = Math.Min(Capacity(speedKiB), balance + Stopwatch.GetElapsedTime(time, now).TotalSeconds * rate);
            time = now;
            return Math.Max(0, (bytes - balance) / rate);
        }

        public void Consume(int bytes) { if (rate > 0) balance -= bytes; }
    }
}
