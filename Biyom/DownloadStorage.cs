using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Biyom;

internal static class DownloadStorage
{
    private static readonly object LogGate = new();
    private static readonly Regex ArtifactName = new(@"^\.(?:(?<id>[a-f0-9]{32})\.(?:akis|biyom)-(?:part|state(?:\.tmp)?|chunks)|(?:akis|biyom)-youtube-(?<id>[a-f0-9]{32}))$",
        RegexOptions.CultureInvariant);
    private static readonly Regex ChunkName = new(@"^\d{4}\.part(?:\.tmp|\.hash)?$", RegexOptions.CultureInvariant);

    internal static string? LogDirectory { get; set; }

    internal static string StatePath(DownloadJob job) => Path.Combine(job.Folder, $".{job.Id:N}.{job.ArtifactBrand}-state");
    internal static string ChunkFolder(DownloadJob job) => Path.Combine(job.Folder, $".{job.Id:N}.{job.ArtifactBrand}-chunks");
    internal static string ChunkPath(DownloadJob job, int index) => Path.Combine(ChunkFolder(job), $"{index:D4}.part");
    internal static string YoutubeFolder(DownloadJob job) => Path.Combine(job.Folder, $".{job.ArtifactBrand}-youtube-{job.Id:N}");

    internal static void UseExistingArtifacts(DownloadJob job)
    {
        if (HasArtifacts()) return;
        job.ArtifactBrand = "akis";
        if (!HasArtifacts()) job.ArtifactBrand = "biyom";

        bool HasArtifacts() => job.UsesMediaTool ? Directory.Exists(YoutubeFolder(job)) :
            File.Exists(StatePath(job)) || File.Exists(job.PartPath) || Directory.Exists(ChunkFolder(job));
    }

    internal static bool HasSpace(string folder, long bytes)
    {
        const long reserve = 8 * 1024 * 1024;
        long? available = AvailableSpace(folder);
        return !available.HasValue || (available.Value >= reserve && Math.Max(0L, bytes) <= available.Value - reserve);
    }

    internal static void RequireSpace(string folder, long bytes)
    {
        if (!HasSpace(folder, bytes))
            throw new IOException("İndirme klasörünün diskinde yeterli boş alan yok.");
    }
    private static long? AvailableSpace(string folder)
    {
        if (OperatingSystem.IsWindows())
            return GetDiskFreeSpaceEx(folder, out long available, out _, out _) ? available : null;
        try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!).AvailableFreeSpace; }
        catch (IOException) { return null; }
    }

    [DllImport("kernel32.dll", EntryPoint = "GetDiskFreeSpaceExW", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDiskFreeSpaceEx(string folder, out long available, out long size, out long free);

    internal static void EnsureRegularDirectory(string folder)
    {
        if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("İndirme için güvenli bir geçici klasör açılamadı.");
    }

    internal static void RemoveParts(DownloadJob job)
    {
        File.Delete(job.PartPath);
        RemoveChunks(job);
        File.Delete(StatePath(job) + ".tmp");
        File.Delete(StatePath(job));
    }

    private static void RemoveChunks(DownloadJob job)
    {
        string folder = ChunkFolder(job);
        if (!Directory.Exists(folder)) return;
        EnsureRegularDirectory(folder);
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles())
        {
            if (ChunkName.IsMatch(file.Name) && (file.Attributes & FileAttributes.ReparsePoint) == 0)
                file.Delete();
        }
        if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
    }

    internal static void TryCleanupCompleted(DownloadJob job, bool listPersisted = false)
    {
        try
        {
            RemoveChunks(job);
            File.Delete(StatePath(job) + ".tmp");
            if (listPersisted) File.Delete(StatePath(job));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log(job, ex, "cleanup"); }
    }

    internal static void RemoveYoutubeParts(DownloadJob job)
    {
        string folder = YoutubeFolder(job);
        if (Directory.Exists(folder)) RemoveRegularTree(new DirectoryInfo(folder));
    }

    internal static long WorkBytes(string folder)
    {
        EnsureRegularDirectory(folder);
        return new DirectoryInfo(folder).EnumerateFiles()
            .Where(file => (file.Attributes & FileAttributes.ReparsePoint) == 0)
            .Sum(file => file.Length);
    }

    private static bool CanRemoveTree(DirectoryInfo folder, DateTime? before = null)
    {
        var pending = new Stack<FileSystemInfo>();
        pending.Push(folder);
        while (pending.TryPop(out var entry))
        {
            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0 || entry.LastWriteTimeUtc > before)
                return false;
            if (entry is DirectoryInfo directory)
                foreach (var child in directory.EnumerateFileSystemInfos()) pending.Push(child);
        }
        return true;
    }

    private static void RemoveRegularTree(DirectoryInfo folder)
    {
        if (!CanRemoveTree(folder))
            throw new IOException("Geçici klasörde bir dosya sistemi bağlantısı var.");
        folder.Delete(recursive: true);
    }
    internal static void CleanupOrphans(IEnumerable<DownloadJob> jobs, IEnumerable<string> folders, DateTime utcNow)
    {
        var protectedIds = jobs.Select(job => job.Id).ToHashSet();
        foreach (string folder in folders.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (!Directory.Exists(folder)) continue;
                foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos())
                {
                    var match = ArtifactName.Match(entry.Name);
                    if (!match.Success || !Guid.TryParseExact(match.Groups["id"].Value, "N", out var id) ||
                        protectedIds.Contains(id) || (entry.Attributes & FileAttributes.ReparsePoint) != 0 ||
                        entry.LastWriteTimeUtc > utcNow.AddDays(-7))
                        continue;
                    if (entry is DirectoryInfo directory)
                    {
                        if (CanRemoveTree(directory, utcNow.AddDays(-7))) directory.Delete(recursive: true);
                    }
                    else entry.Delete();
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log(null, ex, "cleanup"); }
        }
    }

    internal static void Log(DownloadJob? job, Exception error, string stage)
    {
        try
        {
            lock (LogGate)
            {
                string folder = LogDirectory ?? Environment.GetEnvironmentVariable("BIYOM_DATA_HOME") ?? Environment.GetEnvironmentVariable("AKIS_DATA_HOME") ??
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Biyom");
                Directory.CreateDirectory(folder);
                string path = Path.Combine(folder, "download-errors.log");
                if (File.Exists(path) && new FileInfo(path).Length >= 512 * 1024)
                    File.Move(path, path + ".previous", overwrite: true);
                // Log safe descriptions rather than source URLs, paths, or raw tool output.
                var status = ((error as HttpRequestException) ?? error.InnerException as HttpRequestException)?.StatusCode;
                var detail = error switch
                {
                    MediaToolFailure tool => tool.Diagnostic,
                    _ when status.HasValue => $"Sunucu HTTP {(int)status.Value} yanıtı verdi.",
                    FileNotFoundException => "Beklenen dosya bulunamadı.",
                    DirectoryNotFoundException => "Beklenen klasör bulunamadı.",
                    UnauthorizedAccessException => "Dosya veya klasöre erişim reddedildi.",
                    Win32Exception windows => $"Windows hata kodu {windows.NativeErrorCode}.",
                    OperationCanceledException => "İşlem zaman aşımına uğradı.",
                    InvalidDataException => "Kaynak içeriği doğrulanamadı.",
                    HttpRequestException => "HTTP isteği tamamlanamadı.",
                    IOException => "Dosya veya veri aktarım işlemi tamamlanamadı.",
                    _ => "İşlem tamamlanamadı."
                };
                File.AppendAllText(path, $"{DateTimeOffset.UtcNow:O} {stage} job={job?.Id:N} error={error.GetType().Name} http={(int?)status} hresult=0x{error.HResult:X8} mesaj={detail}{Environment.NewLine}");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

internal sealed class MediaToolFailure(string message, string tool, int exitCode, string? reason) : IOException(message)
{
    internal string Diagnostic => $"{tool} çıkış kodu {exitCode}. {reason ?? "Ayrıntı sınıflandırılamadı."}";

    private static readonly (string Marker, string Reason)[] Reasons =
    [
        ("Could not find tag for codec", "Seçilen dosya biçimi kullanılan codec’i desteklemiyor."),
        ("codec not currently supported in container", "Seçilen dosya biçimi kullanılan codec’i desteklemiyor."),
        ("non-monoton", "Medya zaman damgaları sıralı değil."),
        ("invalid dts", "Medya zaman damgaları geçersiz."),
        ("No space left on device", "Yeterli disk alanı yok."),
        ("Permission denied", "Giriş veya çıkış dosyasına erişim reddedildi."),
        ("matches no streams", "Beklenen ses veya görüntü akışı yok."),
        ("Could not find codec parameters", "Akışın codec bilgileri okunamadı."),
        ("Error when loading first segment", "Yayının ilk parçası okunamadı."),
        ("Invalid data found when processing input", "Medya parçası geçersiz veya bozuk."),
        ("Packet corrupt", "Medya parçasında bozuk paket bulundu."),
        ("No such file or directory", "Gerekli medya dosyası bulunamadı."),
        ("Error opening input", "Giriş akışı açılamadı."),
        ("Error writing trailer", "Çıktı dosyasının sonu yazılamadı."),
        ("could not write header", "Çıktı dosyasının başlığı yazılamadı."),
        ("HTTP Error 403", "Medya sunucusu HTTP 403 döndürdü."),
        ("unavailable fragments", "Yayının gereken parçalarından biri alınamadı.")
    ];

    internal static string? Classify(string diagnostic)
    {
        foreach (var (marker, reason) in Reasons)
            if (diagnostic.Contains(marker, StringComparison.OrdinalIgnoreCase)) return reason;
        return null;
    }
}



