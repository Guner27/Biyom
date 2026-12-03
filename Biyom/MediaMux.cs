using Biyom.Bridge;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace Biyom;

internal static class MediaMux
{
    internal static string Language(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "und";
        try { return CultureInfo.GetCultureInfo(value).ThreeLetterISOLanguageName; }
        catch (CultureNotFoundException)
        {
            string primary = value.Split('-', '_')[0];
            if (primary != value) return Language(primary);
            return primary.Length == 3 && primary.All(char.IsAsciiLetter) ? primary.ToLowerInvariant() : "und";
        }
    }

    internal static void Tag(List<string> arguments, char kind, int index, string language, string title)
    {
        string specifier = $"{kind}:{index}";
        arguments.AddRange(["-metadata:s:" + specifier, "language=" + Language(language),
            "-metadata:s:" + specifier, "title=" + title,
            "-disposition:" + specifier, kind == 'a' && index == 0 ? "default" : "0"]);
    }

    internal static async Task<double> StartAsync(string root, string input, CancellationToken token)
    {
        using var probe = await ProbeAsync(root, input, "format=start_time", token);
        return probe.RootElement.TryGetProperty("format", out var format) &&
            format.TryGetProperty("start_time", out var start) &&
            double.TryParse(start.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) &&
            double.IsFinite(value) ? value : 0;
    }

    internal static async Task<double> DurationAsync(string root, string input, CancellationToken token)
    {
        using var probe = await ProbeAsync(root, input, "format=duration", token);
        if (!probe.RootElement.TryGetProperty("format", out var format) || !format.TryGetProperty("duration", out var duration) ||
            !double.TryParse(duration.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ||
            !double.IsFinite(value) || value <= 0)
            throw new InvalidDataException("Medya süresi doğrulanamadı.");
        return value;
    }

    internal static async Task<string?> FirstAudioCodecAsync(string root, string input, CancellationToken token)
    {
        using var probe = await ProbeAsync(root, input, "stream=codec_name", token, "a:0");
        var streams = probe.RootElement.GetProperty("streams");
        return streams.GetArrayLength() > 0 && streams[0].TryGetProperty("codec_name", out var codec) ? codec.GetString() : null;
    }

    internal static async Task ValidateAsync(string root, string output, int? audio, int subtitles, CancellationToken token)
    {
        using var probe = await ProbeAsync(root, output, "stream=codec_type", token);
        var streams = probe.RootElement.GetProperty("streams").EnumerateArray()
            .Select(stream => stream.GetProperty("codec_type").GetString()).ToArray();
        if (streams.Count(type => type == "video") != 1 || audio is { } count && streams.Count(type => type == "audio") != count ||
            streams.Count(type => type == "subtitle") != subtitles)
            throw new InvalidDataException("Çıktının ses veya altyazı parçaları eksik. Dosya kaydedilmedi.");
    }

    internal static async Task ValidateStandaloneAsync(string root, string output, string kind, CancellationToken token)
    {
        using var probe = await ProbeAsync(root, output, "stream=codec_type", token);
        var streams = probe.RootElement.GetProperty("streams");
        if (streams.GetArrayLength() != 1 || streams[0].GetProperty("codec_type").GetString() != kind)
            throw new InvalidDataException("Seçilen ses veya altyazı dosyası doğrulanamadı.");
    }

    internal static async Task ValidateAudioEndsAsync(string root, string output, double tolerance, CancellationToken token)
    {
        using var probe = await ProbeAsync(root, output, "stream=codec_type,start_time,duration:stream_tags=DURATION", token);
        var streams = probe.RootElement.GetProperty("streams").EnumerateArray().ToArray();
        var videoEnd = End(streams.Single(stream => stream.GetProperty("codec_type").GetString() == "video"));
        if (videoEnd is null || streams.Where(stream => stream.GetProperty("codec_type").GetString() == "audio")
                .Any(stream => End(stream) is not { } audioEnd || Math.Abs(audioEnd - videoEnd.Value) > tolerance))
            throw new InvalidDataException("İndirilen HLS sesinin bitişi görüntüyle eşleşmiyor. Dosya yayımlanmadı.");

        static double? End(JsonElement stream)
        {
            var culture = CultureInfo.InvariantCulture;
            if (stream.TryGetProperty("duration", out var duration) && double.TryParse(duration.GetString(), culture, out double length) && length > 0)
                return length + (stream.TryGetProperty("start_time", out var start) && double.TryParse(start.GetString(), culture, out double offset) ? offset : 0);
            if (!stream.TryGetProperty("tags", out var tags) || !tags.TryGetProperty("DURATION", out var tag)) return null;
            var time = tag.GetString()?.Split(':');
            return time is { Length: 3 } && double.TryParse(time[0], culture, out double hours) &&
                double.TryParse(time[1], culture, out double minutes) && double.TryParse(time[2], culture, out double seconds)
                ? hours * 3600 + minutes * 60 + seconds : null;
        }
    }

    private static async Task<JsonDocument> ProbeAsync(string root, string input, string entries, CancellationToken token, string? selector = null)
    {
        var start = new ProcessStartInfo(YoutubeTools.Tool(root, "ffprobe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        string[] selection = selector is null ? [] : ["-select_streams", selector];
        foreach (string argument in (string[])["-v", "error", "-protocol_whitelist", "file", ..selection, "-show_entries", entries, "-of", "json", input])
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException("FFprobe başlatılamadı.");
        using var cancel = token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(true); }
            catch (InvalidOperationException) { }
        });
        var output = process.StandardOutput.ReadToEndAsync(token);
        var error = process.StandardError.ReadToEndAsync(token);
        await process.WaitForExitAsync(token);
        if (process.ExitCode != 0 || (await error).Length > 0)
            throw new InvalidDataException("İndirilen medya parçası doğrulanamadı.");
        return JsonDocument.Parse(await output);
    }
}
