using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Biyom;

internal static class WindowsUpdates
{
    private const string Repository = "https://github.com/Guner27/Biyom";
    private const string ManifestUrl = "https://raw.githubusercontent.com/Guner27/Biyom/main/release/windows/version.json";
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 16 * 1024 };

    public static Version Installed { get; } = typeof(WindowsUpdates).Assembly.GetName().Version!;
    public static string InstalledText => Installed.ToString(3);
    public static Uri BrowserGuide { get; } = new(Repository + "/blob/main/README.md#tarayıcı-eklentileri");

    public static async Task<(Version Version, Uri Download)?> CheckAsync(CancellationToken token)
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
        return (new Version(latest.Major, latest.Minor, latest.Build, 0), new Uri($"{Repository}/releases/download/v{version}/Biyom-Setup.exe"));
    }

    private sealed record ReleaseManifest(
        [property: JsonPropertyName("version")] string? Version,
        [property: JsonPropertyName("architecture")] string? Architecture,
        [property: JsonPropertyName("sha256")] string? Sha256);
}
