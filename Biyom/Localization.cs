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

    private static readonly Lazy<Dictionary<string, string>> EnglishStrings = new(() =>
    {
        using var stream = typeof(Localization).Assembly.GetManifestResourceStream("Biyom.Localization.en.json")
            ?? throw new InvalidOperationException("English localization resource is missing.");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!;
    });

    public static string Language { get; private set; } = Turkish;
    public static CultureInfo Culture => CultureInfo.GetCultureInfo(Language == English ? "en-US" : "tr-TR");

    public static string InstalledLanguage()
    {
        try { return Normalize(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "language.txt")).Trim()); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Turkish; }
    }

    public static string Normalize(string? language) => language == English ? English : Turkish;

    public static void Use(string language)
    {
        Language = Normalize(language);
        CultureInfo.DefaultThreadCurrentUICulture = Culture;
        CultureInfo.CurrentUICulture = Culture;
    }

    public static string T(string text) =>
        Language == English && EnglishStrings.Value.TryGetValue(text, out var translated) ? translated : text;

    public static string F(string text, params object?[] arguments) => string.Format(Culture, T(text), arguments);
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
