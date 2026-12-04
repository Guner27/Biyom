using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows.Data;
using System.Windows.Markup;

namespace Biyom;

internal static class Localization
{
    public const string Turkish = "tr";
    public const string English = "en";

    private static readonly LanguagePack SourceLanguage = new(Turkish, "Türkçe",
        CultureInfo.GetCultureInfo("tr-TR"), new Dictionary<string, string>());
    private static readonly Lazy<IReadOnlyList<LanguagePack>> Packs = new(LoadPacks);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static LanguagePack active = SourceLanguage;

    internal sealed record LanguagePack(string Code, string Name, CultureInfo Culture,
        IReadOnlyDictionary<string, string> Strings);

    private sealed record LanguageFile(string Name, string Culture, Dictionary<string, string> Strings);

    internal static IReadOnlyList<LanguagePack> AvailableLanguages => Packs.Value;
    public static string Language => active.Code;
    public static CultureInfo Culture => active.Culture;

    public static string InstalledLanguage()
    {
        try { return Normalize(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "language.txt"))); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Turkish; }
    }

    public static string Normalize(string? language) => FindPack(language).Code;

    public static void Use(string language)
    {
        active = FindPack(language);
        CultureInfo.DefaultThreadCurrentUICulture = Culture;
        CultureInfo.CurrentUICulture = Culture;
    }

    private static LanguagePack FindPack(string? code) =>
        AvailableLanguages.FirstOrDefault(pack => string.Equals(pack.Code, code?.Trim(), StringComparison.OrdinalIgnoreCase))
        ?? AvailableLanguages[0];

    private static IReadOnlyList<LanguagePack> LoadPacks()
    {
        string folder = Path.Combine(AppContext.BaseDirectory, "Languages");
        string[] paths;
        try { paths = Directory.GetFiles(folder, "*.json"); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return [SourceLanguage]; }

        var packs = new Dictionary<string, LanguagePack>(StringComparer.OrdinalIgnoreCase) { [Turkish] = SourceLanguage };
        foreach (string path in paths)
        {
            try
            {
                var file = JsonSerializer.Deserialize<LanguageFile>(File.ReadAllText(path), JsonOptions);
                if (file?.Strings is null || string.IsNullOrWhiteSpace(file.Name) || string.IsNullOrWhiteSpace(file.Culture))
                    continue;

                string code = CultureInfo.GetCultureInfo(Path.GetFileNameWithoutExtension(path)).Name;
                var culture = CultureInfo.GetCultureInfo(file.Culture);
                if (code.Length > 0 && culture.Name.Length > 0)
                    packs[code] = new(code, file.Name, culture, file.Strings);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or CultureNotFoundException)
            {
                // An unreadable or invalid language file does not prevent Biyom from opening.
            }
        }

        return packs.Values.OrderBy(pack => pack.Code == Turkish ? 0 : pack.Code == English ? 1 : 2)
            .ThenBy(pack => pack.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static string T(string text) =>
        active.Strings.TryGetValue(text, out var translated) && !string.IsNullOrWhiteSpace(translated) ? translated : text;

    public static string F(string text, params object?[] arguments)
    {
        string translation = T(text);
        try { return string.Format(Culture, translation, arguments); }
        catch (FormatException) when (translation != text) { return string.Format(Culture, text, arguments); }
    }
}

[MarkupExtensionReturnType(typeof(string))]
public sealed class TranslateExtension(string text) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider serviceProvider) => Localization.T(text);
}

public sealed class TranslateConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string text ? Localization.T(text) : value;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
