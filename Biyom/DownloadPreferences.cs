using System.IO;
using System.Text.Json;

namespace Biyom;

internal enum ThemePreference { System, Light, Dark }

internal sealed class DownloadPreferences
{
    public const string DefaultQueue = "Genel";
    public static IReadOnlyList<string> Categories { get; } =
        ["Video", "Müzik", "Belge", "Arşiv", "Görüntü", "APK", "Program", "Disk Kalıbı", "Diğer"];
    public int Limit { get; set; } = 2;
    public NetworkSettings Network { get; set; } = new();
    public List<DownloadQueue> Queues { get; set; } = [new(DefaultQueue, 2)];
    public Dictionary<string, string> Folders { get; set; } = new();
    public bool KeepInTray { get; set; }
    public bool NotifyDownloads { get; set; }
    public bool OpenProgressOnStart { get; set; } = true;
    public bool PrefetchHttpBeforeApproval { get; set; }
    public bool ShowDownloadCompletion { get; set; } = true;
    public ThemePreference Theme { get; set; } = ThemePreference.System;
    public string? Language { get; set; }

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".apng", ".jpg", ".jpeg", ".jpe", ".jfif", ".pjpeg", ".pjp", ".gif", ".webp", ".avif", ".svg", ".svgz",
        ".bmp", ".dib", ".tif", ".tiff", ".ico", ".cur", ".icns", ".jxl", ".jp2", ".j2k", ".jpf", ".jpm", ".jpx", ".j2c",
        ".heic", ".heics", ".heif", ".heifs", ".hif", ".xbm", ".xpm", ".pbm", ".pgm", ".ppm", ".pnm", ".pam",
        ".tga", ".psd", ".psb", ".xcf", ".eps", ".wmf", ".emf", ".exr", ".hdr", ".dds", ".ktx", ".ktx2", ".qoi",
        ".dng", ".raw", ".arw", ".sr2", ".cr2", ".cr3", ".nef", ".nrw", ".orf", ".raf", ".rw2", ".pef", ".x3f", ".dcm"
    };

    internal static bool IsImageName(string fileName) => ImageExtensions.Contains(Path.GetExtension(fileName));

    public static string Category(string fileName) => IsImageName(fileName) ? "Görüntü" : Path.GetExtension(fileName).ToLowerInvariant() switch
    {
        ".mp4" or ".mkv" or ".webm" or ".mov" or ".avi" or ".m4v" or ".ogv" or ".wmv" => "Video",
        ".mp3" or ".wav" or ".m4a" or ".mka" or ".flac" or ".aac" or ".ogg" or ".opus" or ".wma" => "Müzik",
        ".zip" or ".rar" or ".7z" or ".tar" or ".gz" or ".bz2" or ".xz" => "Arşiv",
        ".pdf" or ".doc" or ".docx" or ".xls" or ".xlsx" or ".ppt" or ".pptx" or ".txt" or ".csv" or ".odt" or ".epub" or ".rtf" => "Belge",
        ".apk" => "APK",
        ".iso" or ".img" or ".dmg" => "Disk Kalıbı",
        ".exe" or ".msi" or ".msix" or ".appx" or ".msixbundle" => "Program",
        _ => "Diğer"
    };

    public string Folder(string fileName, string root) => FolderForCategory(Category(fileName), root);

    public string FolderForCategory(string category, string root)
    {
        return Folders.TryGetValue(category, out var folder) && Path.IsPathFullyQualified(folder) ? folder :
            category == "Diğer" ? root : Path.Combine(root, category);
    }

    public void Remember(string fileName, string folder) => Folders[Category(fileName)] = folder;
    public void RememberFolder(string category, string folder) => Folders[category] = folder;

    public static DownloadPreferences Load(string path)
    {
        if (!File.Exists(path)) return new();
        var result = JsonSerializer.Deserialize<DownloadPreferences>(File.ReadAllText(path)) ?? new();
        if (!Enum.IsDefined(result.Theme)) result.Theme = ThemePreference.System;
        result.Limit = Math.Clamp(result.Limit, 1, 8);
        result.Network = (result.Network ?? new()).Normalize();
        result.Queues = (result.Queues ?? []).Where(queue => queue is not null && ValidQueueName(queue.Name))
            .DistinctBy(queue => queue.Name, StringComparer.OrdinalIgnoreCase)
            .Select(queue => queue with { Limit = Math.Clamp(queue.Limit, 1, 8), Schedule = queue.Schedule is { Valid: true } ? queue.Schedule : null }).ToList();
        if (!result.Queues.Any(queue => queue.Name == DefaultQueue)) result.Queues.Insert(0, new(DefaultQueue, 2));
        result.Folders ??= new();
        return result;
    }

    internal static bool ValidQueueName(string name) => !string.IsNullOrWhiteSpace(name) && name.Length <= 40 &&
        name == name.Trim() && !name.Equals("Tüm kuyruklar", StringComparison.OrdinalIgnoreCase) && !name.Any(char.IsControl);

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(this));
        File.Move(temporary, path, overwrite: true);
    }

    internal IEnumerable<DownloadJob> ReadyJobs(IEnumerable<DownloadJob> jobs, IEnumerable<Guid> running, bool allowMedia = true)
    {
        var activeIds = running.ToHashSet();
        var entries = jobs.ToArray();
        int slots = Limit - activeIds.Count;
        var counts = entries.Where(job => activeIds.Contains(job.Id)).GroupBy(job => job.QueueName)
            .ToDictionary(group => group.Key, group => group.Count());
        var now = DateTime.Now;
        foreach (var job in entries.Where(job => job.Status == "Kuyrukta" && !activeIds.Contains(job.Id) && (allowMedia || !job.UsesMediaTool))
                     .OrderByDescending(job => job.HighPriority))
        {
            if (slots <= 0) yield break;
            var queue = Queues.FirstOrDefault(queue => queue.Name == job.QueueName);
            if (queue is null || queue.Stopped || queue.Schedule?.IsOpen(now) == false || counts.GetValueOrDefault(queue.Name) >= queue.Limit) continue;
            counts[queue.Name] = counts.GetValueOrDefault(queue.Name) + 1;
            slots--;
            yield return job;
        }
    }
}

internal sealed record DownloadQueue(string Name, int Limit, bool Stopped = false,
    QueueSchedule? Schedule = null, bool NotifyFinished = false);

internal sealed record QueueSchedule(int StartMinute, int StopMinute, int Days)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Valid => StartMinute is >= 0 and < 1440 && StopMinute is >= 0 and < 1440 &&
        StartMinute != StopMinute && Days is > 0 and <= 127;

    public bool IsOpen(DateTime local)
    {
        int day = (int)local.DayOfWeek;
        int minute = local.Hour * 60 + local.Minute;
        if (StartMinute < StopMinute)
            return (Days & (1 << day)) != 0 && minute >= StartMinute && minute < StopMinute;
        if (minute < StopMinute) return (Days & (1 << ((day + 6) % 7))) != 0;
        return minute >= StartMinute && (Days & (1 << day)) != 0;
    }
}


