using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Biyom;

internal static class SubtitleTimeline
{
    private const int MaxInputBytes = 4 * 1024 * 1024;
    private const int MaxCues = 250_000;
    private const double MpegWrapSeconds = (1L << 33) / 90000d;
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private static readonly Regex Timing = new(@"^(?<start>\S+)\s+-->\s+(?<end>\S+)(?<settings>.*)$", RegexOptions.CultureInvariant);
    private readonly record struct Cue(double Start, double End, string Payload, string Settings = "");

    internal static async Task WriteHlsAsync(string output, (string Path, double Duration, bool Header)[] parts,
        double videoStart, double videoDuration, CancellationToken token)
    {
        var cues = new HashSet<Cue>();
        string header = "";
        double elapsed = 0;
        foreach (var part in parts)
        {
            string text = await ReadAsync(part.Path, token);
            if (part.Header)
            {
                header = text.TrimEnd() + "\n\n";
                continue;
            }
            string source = text.StartsWith("WEBVTT", StringComparison.Ordinal) ? text : header + text;
            var (entries, local, clock) = ParseVtt(source);
            double epoch = clock.HasValue ? Unwrap(clock.Value, videoStart + elapsed) : 0;
            double offset = Math.Round(epoch - local - videoStart, 3);
            foreach (var cue in entries)
            {
                double start = Math.Round(cue.Start + offset, 3);
                double end = Math.Round(cue.End + offset, 3);
                if (end <= 0 || start > videoDuration + 0.5 || end > videoDuration + 2)
                    throw new InvalidDataException("HLS altyazısının zaman damgaları görüntüyle eşleşmiyor.");
                cues.Add(cue with { Start = Math.Max(0, start), End = end });
                if (cues.Count > MaxCues) throw new InvalidDataException("Altyazı çok fazla satır içeriyor.");
            }
            elapsed += part.Duration;
        }
        await WriteAsync(output, cues, token);
    }

    internal static async Task<string> PreparePageSubtitleAsync(string input, string format, string work, CancellationToken token)
    {
        if (format == "ttml")
        {
            string prepared = Path.Combine(work, "subtitle-prepared.vtt");
            await WriteTtmlAsync(input, prepared, token);
            return prepared;
        }
        string text = await ReadAsync(input, token);
        if (format == "vtt")
        {
            var (cues, _, transportTime) = ParseVtt(text);
            if (transportTime.HasValue)
                throw new InvalidDataException("Kaynak, tek başına bir altyazı yerine HLS altyazı parçası içeriyor.");
            if (cues.Count == 0) throw new InvalidDataException("Altyazıda gösterilebilir satır bulunamadı.");
        }
        else
        {
            foreach (var (_, start, end) in ParseSrt(text))
                if (end <= start) throw new InvalidDataException("SRT altyazısının zaman aralığı geçersiz.");
        }
        return input;
    }

    internal static async Task WriteCeaSrtAsync(string input, string output, CancellationToken token)
    {
        var captions = ParseSrt(await ReadAsync(input, token)).ToArray();
        await using var writer = new StreamWriter(output, false, new UTF8Encoding(false));
        int index = 0;
        foreach (var (lines, start, end) in captions)
        {
            token.ThrowIfCancellationRequested();
            // CCExtractor can emit window initialization events at the first timestamp.
            if (end <= start && start <= .001 && end <= .001 && index == 0) continue;
            if (end <= start) throw new InvalidDataException("CEA altyazısının zaman aralığı geçersiz.");
            await writer.WriteLineAsync($"{++index}\n{string.Join('\n', lines.Skip(1))}\n".AsMemory(), token);
        }
        if (index == 0) throw new InvalidDataException("Seçilen CEA kanalında oynatılabilir altyazı bulunamadı.");
    }

    private static IEnumerable<(string[] Lines, double Start, double End)> ParseSrt(string text)
    {
        foreach (string block in Regex.Split(text.Trim(), @"\n[ \t]*\n"))
        {
            var lines = block.Split('\n');
            if (lines.Length < 3 || !int.TryParse(lines[0].Trim(), out _) ||
                Timing.Match(lines[1].Replace(',', '.')) is not { Success: true } match ||
                !lines.Skip(2).Any(line => !string.IsNullOrWhiteSpace(line)))
                throw new InvalidDataException("SRT altyazısının bir satırı eksik veya geçersiz.");
            yield return (lines, ReadTime(match.Groups["start"].Value), ReadTime(match.Groups["end"].Value));
        }
    }

    internal static async Task ValidateVttAsync(string path, CancellationToken token)
    {
        if (ParseVtt(await ReadAsync(path, token)).Cues.Count == 0)
            throw new InvalidDataException("Seçilen altyazıda gösterilebilir satır bulunamadı.");
    }

    internal static async Task WriteTtmlAsync(string input, string output, CancellationToken token)
    {
        string text = await ReadAsync(input, token);
        using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings
        { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxInputBytes });
        var document = XElement.Load(reader);
        var cues = new List<Cue>();
        foreach (var paragraph in document.Descendants().Where(node => node.Name.LocalName == "p"))
        {
            if (paragraph.Ancestors().Concat(paragraph.Descendants()).Any(node =>
                    node.Attribute("begin") is not null || node.Attribute("end") is not null || node.Attribute("dur") is not null))
                throw new NotSupportedException("Bu TTML altyazısında iç içe zamanlama desteklenmiyor.");
            double start = ReadTime((string?)paragraph.Attribute("begin"));
            double end = paragraph.Attribute("end") is { } finish ? ReadTime(finish.Value) :
                start + ReadTime((string?)paragraph.Attribute("dur"));
            var content = string.Concat(paragraph.DescendantNodes().Select(node => node switch
            {
                XText value => value.Value.Replace("\r", "").Replace('\n', ' '),
                XElement { Name.LocalName: "br" } => "\n",
                _ => ""
            })).Trim();
            if (end <= start || content == "") throw new InvalidDataException("TTML altyazısında geçersiz satır var.");
            cues.Add(new(start, end, content));
            if (cues.Count > MaxCues) throw new InvalidDataException("Altyazı çok fazla satır içeriyor.");
        }
        await WriteAsync(output, cues, token);
    }

    private static async Task<string> ReadAsync(string path, CancellationToken token)
    {
        if (new FileInfo(path).Length > MaxInputBytes) throw new InvalidDataException("Altyazı parçası beklenenden büyük.");
        return (await File.ReadAllTextAsync(path, token)).TrimStart('\uFEFF').ReplaceLineEndings("\n");
    }

    private static (List<Cue> Cues, double Local, double? Clock) ParseVtt(string text)
    {
        // A space-only payload line is still a line of WebVTT cue text.
        var blocks = Regex.Split(text.Trim('\n'), @"\n{2,}");
        var header = blocks[0].Split('\n');
        if (header[0] != "WEBVTT" && !header[0].StartsWith("WEBVTT ") && !header[0].StartsWith("WEBVTT\t"))
            throw new InvalidDataException("Beklenen WebVTT altyazısı okunamadı.");
        double local = 0;
        double? clock = null;
        var timestamp = header.Skip(1).FirstOrDefault(line => line.StartsWith("X-TIMESTAMP-MAP=", StringComparison.Ordinal));
        if (timestamp is not null)
        {
            string[] values = timestamp["X-TIMESTAMP-MAP=".Length..].Split(',');
            string? mpeg = values.FirstOrDefault(value => value.TrimStart().StartsWith("MPEGTS:", StringComparison.Ordinal))?.Trim()[7..];
            string? start = values.FirstOrDefault(value => value.TrimStart().StartsWith("LOCAL:", StringComparison.Ordinal))?.Trim()[6..];
            if (!long.TryParse(mpeg, NumberStyles.None, Invariant, out long raw) || raw < 0 || raw >= 1L << 33)
                throw new InvalidDataException("WebVTT zaman eşlemesi geçersiz.");
            clock = raw / 90000d;
            local = ReadTime(start);
        }
        var cues = new List<Cue>();
        foreach (string block in blocks.Skip(1))
        {
            var lines = block.Split('\n');
            string marker = lines[0].TrimEnd(' ', '\t');
            if (marker is "STYLE" or "REGION" or "NOTE" || marker.StartsWith("NOTE ") || marker.StartsWith("NOTE\t")) continue;
            int timing = lines[0].Contains("-->") ? 0 : 1;
            if (lines.Length <= timing || Timing.Match(lines[timing]) is not { Success: true } match)
                throw new InvalidDataException("WebVTT altyazısının bir satırı eksik veya geçersiz.");
            double from = ReadTime(match.Groups["start"].Value), to = ReadTime(match.Groups["end"].Value);
            if (to <= from) throw new InvalidDataException("WebVTT altyazısında geçersiz zaman aralığı var.");
            string payload = string.Join('\n', lines.Skip(timing + 1));
            if (!string.IsNullOrWhiteSpace(payload)) cues.Add(new(from, to, payload, match.Groups["settings"].Value));
        }
        return (cues, local, clock);
    }

    private static double ReadTime(string? value)
    {
        var fields = (value ?? "").Split(':');
        if (fields.Length is 2 or 3 && fields.Take(fields.Length - 1).All(field => int.TryParse(field, NumberStyles.None, Invariant, out _)) &&
            double.TryParse(fields[^1], NumberStyles.AllowDecimalPoint, Invariant, out double seconds) && seconds is >= 0 and < 60)
        {
            foreach (var (field, index) in fields.Take(fields.Length - 1).Reverse().Select((field, index) => (field, index)))
                seconds += int.Parse(field, Invariant) * Math.Pow(60, index + 1);
            if (seconds <= 7 * 86400) return seconds;
        }
        if (value is not null)
        {
            int suffix = value.EndsWith("ms", StringComparison.Ordinal) ? 2 : value.EndsWith('s') ? 1 : 0;
            if (suffix > 0 && double.TryParse(value[..^suffix], NumberStyles.AllowDecimalPoint, Invariant, out double offset) &&
                offset >= 0 && (suffix == 2 ? offset / 1000 : offset) <= 7 * 86400)
                return suffix == 2 ? offset / 1000 : offset;
        }
        throw new InvalidDataException("Altyazı zaman damgası geçersiz veya desteklenmiyor.");
    }

    private static double Unwrap(double timestamp, double expected) =>
        timestamp + Math.Round((expected - timestamp) / MpegWrapSeconds) * MpegWrapSeconds;

    private static async Task WriteAsync(string output, IEnumerable<Cue> cues, CancellationToken token)
    {
        var ordered = cues.OrderBy(cue => cue.Start).ThenBy(cue => cue.End).ToArray();
        if (ordered.Length == 0) throw new InvalidDataException("Seçilen altyazıda gösterilebilir satır bulunamadı.");
        await using var writer = new StreamWriter(output, false, new UTF8Encoding(false));
        await writer.WriteLineAsync("WEBVTT\n");
        foreach (var cue in ordered)
        {
            token.ThrowIfCancellationRequested();
            await writer.WriteLineAsync($"{Time(cue.Start)} --> {Time(cue.End)}{cue.Settings}\n{cue.Payload}\n".AsMemory(), token);
        }

        static string Time(double seconds)
        {
            var time = TimeSpan.FromMilliseconds(Math.Round(seconds * 1000));
            return $"{(long)time.TotalHours:D2}:{time.Minutes:D2}:{time.Seconds:D2}.{time.Milliseconds:D3}";
        }
    }
}
