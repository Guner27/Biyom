using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Biyom.Bridge;

public sealed record MediaTrackOption(string Id, string Label, string Language = "", bool Automatic = false, bool StandaloneOnly = false);
public sealed record MediaTrackGroup(string Id, MediaTrackOption[] Audio, MediaTrackOption[] Subtitles);

public sealed record PageSubtitle(string Id, string Url, string Label, string Language = "");

public sealed record MediaSelection(string[] Audio, string[] Subtitles, PageSubtitle[]? External = null)
{
    public const int MaxPerKind = 8;
    private static readonly Regex TrackKey = new(@"^[A-Za-z0-9][A-Za-z0-9_.:-]{0,79}\z", RegexOptions.CultureInvariant);
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsValid => Valid(Audio) && Valid(Subtitles) && Audio.Length + Subtitles.Length > 0 &&
        (External is null || External.Length <= MaxPerKind && External.All(track => track is not null &&
            Subtitles.Contains(track.Id) && track.Url is { Length: <= 4096 } && track.Label is { Length: <= 64 } &&
            track.Language is { Length: <= 32 } && track.Id == "page:" + Key(track.Url).ToLowerInvariant()) &&
            External.Select(track => track.Id).Distinct().Count() == External.Length);

    public bool IsStandalone(string container) => IsValid && (container switch
    {
        "mka" => Audio.Length == 1 && Subtitles.Length == 0,
        "srt" => Audio.Length == 0 && Subtitles.Length == 1,
        _ => false
    });

    internal static string Key(params string?[] values) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', values))));

    internal static MediaTrackOption[] Resolve(string[] ids, MediaTrackOption[] available) =>
        ids.Select(id => available.FirstOrDefault(option => option.Id == id) ??
            throw new InvalidDataException("Seçilen ses veya altyazı artık kaynakta yok. Yayını yeniden seçin.")).ToArray();

    private static bool Valid(string[]? ids) => ids is { Length: <= MaxPerKind } &&
        ids.All(id => id is not null && TrackKey.IsMatch(id)) && ids.Distinct(StringComparer.Ordinal).Count() == ids.Length;
}
