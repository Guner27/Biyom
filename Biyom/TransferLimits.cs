using System.Diagnostics;
using System.Net;

namespace Biyom;

internal sealed record SiteLimit(string Host, int Connections, int SpeedKiB);
internal sealed record NetworkSettings(int Connections = 16, int SpeedKiB = 0,
    int DefaultSiteConnections = 16, int DefaultFileConnections = 16, SiteLimit[]? Sites = null)
{
    internal const int MaxSpeed = 1_048_576;
    internal const int MaxConnections = 64;
    internal static IReadOnlyList<int> FileConnectionChoices { get; } = [1, 2, 4, 8, 16, 32, 64];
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

internal sealed class TransferLimits(TimeProvider? clock = null)
{
    private static readonly TimeSpan DefaultOverloadWait = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaxCooldownWait = TimeSpan.FromMinutes(1);
    private readonly TimeProvider time = clock ?? TimeProvider.System;
    private readonly object gate = new();
    private readonly Dictionary<string, int> activeSites = new();
    private readonly Dictionary<string, HostPressure> sitePressure = new();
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

    internal int WorkerCapacity(DownloadJob job, string host, bool includeLearnedLimit = true)
    {
        lock (gate)
        {
            int capacity = Math.Min(settings.Connections, FileConnections(job));
            return Math.Min(capacity, includeLearnedLimit ? SiteCapacity(host) : ConfiguredSiteCapacity(host));
        }
    }

    private int FileConnections(DownloadJob job) =>
        job.ConnectionLimit > 0 ? Math.Clamp(job.ConnectionLimit, 1, NetworkSettings.MaxConnections) : settings.DefaultFileConnections;

    private int ConfiguredSiteCapacity(string host) => settings.Site(host)?.Connections ?? settings.DefaultSiteConnections;

    private int SiteCapacity(string host) => Math.Min(ConfiguredSiteCapacity(host),
        sitePressure.GetValueOrDefault(host)?.Limit ?? NetworkSettings.MaxConnections);

    internal async Task<Lease> AcquireAsync(string host, DownloadJob? job, CancellationToken token)
    {
        while (true)
        {
            Task wait;
            TimeSpan cooldown;
            lock (gate)
            {
                token.ThrowIfCancellationRequested();
                int siteCount = activeSites.GetValueOrDefault(host);
                var pressure = sitePressure.GetValueOrDefault(host);
                long now = time.GetTimestamp();
                cooldown = pressure?.TimeRemaining(time, now) ?? TimeSpan.Zero;
                int fileCount = job is null ? 0 : activeFiles.GetValueOrDefault(job.Id);
                if (cooldown <= TimeSpan.Zero && active < settings.Connections && siteCount < SiteCapacity(host) &&
                    (job is null || fileCount < FileConnections(job)))
                {
                    active++;
                    activeSites[host] = siteCount + 1;
                    if (job is not null) activeFiles[job.Id] = fileCount + 1;
                    return new Lease(this, host, job?.Id, pressure?.Generation ?? 0, now, siteCount + 1);
                }
                wait = changed.Task;
            }
            if (cooldown <= TimeSpan.Zero)
            {
                await wait.WaitAsync(token);
                continue;
            }

            var waitTime = cooldown < MaxCooldownWait ? cooldown : MaxCooldownWait;
            try { await wait.WaitAsync(waitTime, time, token); }
            catch (TimeoutException) { }
        }
    }

    internal void ObserveResponse(Lease lease, HttpStatusCode status, TimeSpan? retryAfter)
    {
        lock (gate)
        {
            string host = lease.Host;
            long now = time.GetTimestamp();
            if (status is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
            {
                if (!sitePressure.TryGetValue(host, out var pressure))
                    sitePressure[host] = pressure = new();

                var wait = retryAfter ?? DefaultOverloadWait;
                if (wait > pressure.TimeRemaining(time, now))
                {
                    pressure.WaitFrom = now;
                    pressure.Wait = wait;
                }
                pressure.LastOverload = now;

                // Responses from a batch already in flight can extend its delay, but can
                // only lower the connection limit once.
                if (lease.Generation == pressure.Generation)
                {
                    int observed = Math.Max(lease.SiteConcurrency, activeSites.GetValueOrDefault(host));
                    pressure.PeakOnOverload = Math.Max(pressure.PeakOnOverload, observed);
                    if (++pressure.ConsecutiveOverloads >= 2)
                    {
                        pressure.Limit = Math.Max(1, Math.Min(SiteCapacity(host), pressure.PeakOnOverload) / 2);
                        pressure.NextGeneration();
                    }
                }
                Signal();
                return;
            }

            if ((int)status is < 200 or >= 300 || !sitePressure.TryGetValue(host, out var recovering) ||
                lease.Generation != recovering.Generation || lease.AdmittedAt <= recovering.LastOverload ||
                recovering.TimeRemaining(time, now) > TimeSpan.Zero) return;

            recovering.ConsecutiveOverloads = 0;
            recovering.PeakOnOverload = 0;
            // A successful request admitted at the current limit opens one additional slot.
            // Responses admitted at an earlier step cannot advance the new limit.
            if (recovering.Limit is int learned && learned < ConfiguredSiteCapacity(host) &&
                lease.SiteConcurrency >= learned)
            {
                recovering.Limit = learned + 1;
                Signal();
            }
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

    internal sealed class Lease(TransferLimits owner, string host, Guid? job, long generation, long admittedAt,
        int siteConcurrency) : IDisposable
    {
        private int disposed;
        internal string Host { get; } = host;
        internal long Generation { get; } = generation;
        internal long AdmittedAt { get; } = admittedAt;
        internal int SiteConcurrency { get; } = siteConcurrency;
        public void Dispose() { if (Interlocked.Exchange(ref disposed, 1) == 0) owner.Release(Host, job); }
    }

    private sealed class HostPressure
    {
        internal int? Limit { get; set; }
        internal long Generation { get; private set; }
        internal int ConsecutiveOverloads { get; set; }
        internal int PeakOnOverload { get; set; }
        internal long WaitFrom { get; set; }
        internal TimeSpan Wait { get; set; }
        internal long LastOverload { get; set; }

        internal TimeSpan TimeRemaining(TimeProvider time, long now) =>
            Wait == TimeSpan.Zero ? TimeSpan.Zero : Wait - time.GetElapsedTime(WaitFrom, now);

        internal void NextGeneration()
        {
            Generation++;
            ConsecutiveOverloads = 0;
            PeakOnOverload = 0;
        }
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
