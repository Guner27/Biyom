using Microsoft.Win32;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Biyom;

internal static class WindowsUpdates
{
    private const string Repository = "https://github.com/Guner27/Biyom";
    private const string ManifestUrl = "https://raw.githubusercontent.com/Guner27/Biyom/main/release/windows/version.json";
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 16 * 1024 };

    private const int MaxInstallerBytes = 512 * 1024 * 1024;
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{620C2CFA-B67C-46D6-A6A1-EFB1246CD33F}_is1";

    internal sealed record Release(Version Version, Uri Download, string Sha256);

    public static Version Installed { get; } = typeof(WindowsUpdates).Assembly.GetName().Version!;
    public static string InstalledText => Installed.ToString(3);
    public static Uri BrowserGuide { get; } = new(Repository + "/blob/main/README.md#tarayıcı-eklentileri");

    public static async Task<Release?> CheckAsync(CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ManifestUrl);
        request.Headers.CacheControl = new() { NoCache = true };
        using var response = await Client.SendAsync(request, token);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        var manifest = await response.Content.ReadFromJsonAsync<ReleaseManifest>(cancellationToken: token);
        if (manifest is not { Version: { } version, Sha256: { } hash, Architecture: "win-x64" } ||
            !Version.TryParse(version, out var latest) || latest.Build < 0 || latest.Revision != -1 ||
            latest.ToString(3) != version || !Regex.IsMatch(hash, @"\A[0-9a-fA-F]{64}\z"))
            throw new InvalidDataException("Invalid Windows release manifest.");
        return new(new Version(latest.Major, latest.Minor, latest.Build, 0),
            new Uri($"{Repository}/releases/download/v{version}/Biyom-Setup.exe"), hash);
    }

    public static string? InstalledDirectory()
    {
        string runningFrom = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var key = hive.OpenSubKey(UninstallKey);
            if (key?.GetValue("InstallLocation") is string path &&
                string.Equals(Path.TrimEndingDirectorySeparator(path), runningFrom, StringComparison.OrdinalIgnoreCase))
                return runningFrom;
        }
        return null;
    }

    public static async Task<string> DownloadAsync(Release release, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(15));
        using var response = await Client.GetAsync(release.Download, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is <= 0 or > MaxInstallerBytes)
            throw new InvalidDataException("Invalid update installer length.");

        string directory = Directory.CreateTempSubdirectory("Biyom-Update-").FullName;
        string installer = Path.Combine(directory, "Biyom-Setup.exe");
        try
        {
            await using var source = await response.Content.ReadAsStreamAsync(timeout.Token);
            await using var file = new FileStream(installer, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true);
            await CopyVerifiedAsync(source, file, release.Sha256, timeout.Token);
            return installer;
        }
        catch
        {
            DeleteDownload(installer);
            throw;
        }
    }

    internal static async Task CopyVerifiedAsync(Stream source, Stream destination, string expectedHash, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[64 * 1024];
        long length = 0;
        int read;
        while ((read = await source.ReadAsync(buffer.AsMemory(), token)) != 0)
        {
            length += read;
            if (length > MaxInstallerBytes) throw new InvalidDataException("Update installer is too large.");
            hash.AppendData(buffer, 0, read);
            await destination.WriteAsync(buffer.AsMemory(0, read), token);
        }
        if (length == 0 || !string.Equals(Convert.ToHexString(hash.GetHashAndReset()), expectedHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Update installer SHA-256 verification failed.");
    }

    public static void DeleteDownload(string installer)
    {
        try
        {
            File.Delete(installer);
            Directory.Delete(Path.GetDirectoryName(installer)!);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private sealed record ReleaseManifest(
        [property: JsonPropertyName("version")] string? Version,
        [property: JsonPropertyName("architecture")] string? Architecture,
        [property: JsonPropertyName("sha256")] string? Sha256);
}
