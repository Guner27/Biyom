using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Biyom.Bridge;

public static partial class StreamManifest
{
    private const int SampleLimit = 256 * 1024;
    private const int ProbeLimit = 2;
    private readonly record struct VideoMetadata(int Height, double Fps, string? Codec);

    private static async Task<Choice[]> FillMissingMetadataAsync(Choice[] choices, object document, Uri manifest, string sourcePage,
        string? toolsRoot, CancellationToken token)
    {
        if (toolsRoot is null || choices.All(choice => choice.Height > 0 && choice.Fps > 0 && choice.Codec.Length > 0)) return choices;
        string probe = Path.Combine(toolsRoot, "Araclar", "ffprobe.exe");
        if (!File.Exists(probe)) return choices;

        using var client = new HttpClient(new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = false });
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        var measured = new Dictionary<string, VideoMetadata>();
        for (int index = 0; index < choices.Length && !timeout.IsCancellationRequested; index++)
        {
            var choice = choices[index];
            if (choice.Height > 0 && choice.Fps > 0 && choice.Codec.Length > 0) continue;
            string key = choice.Video?.AbsoluteUri ?? choice.VideoId;
            if (!measured.TryGetValue(key, out var metadata))
            {
                if (measured.Count == ProbeLimit) continue;
                metadata = await MeasureAsync(choice);
                measured.Add(key, metadata);
            }
            choices[index] = choice with { Height = choice.Height > 0 ? choice.Height : metadata.Height,
                Fps = choice.Fps > 0 ? choice.Fps : metadata.Fps, Codec = choice.Codec.Length > 0 ? choice.Codec : metadata.Codec ?? "" };
        }
        token.ThrowIfCancellationRequested();
        return choices;

        async Task<VideoMetadata> MeasureAsync(Choice choice)
        {
            try
            {
                StreamPiece sample;
                if (document is DashDocument dash)
                    sample = dash.Plan(choice).Tracks[0].Pieces[0];
                else
                {
                    var (uri, lines) = ((Uri, string[]))document;
                    if (!SameOrigin(uri, manifest) || !SameOrigin(choice.Video!, uri)) return default;
                    var pieces = choice.Video == uri ? ParseHlsTrack(uri, lines) :
                        await ReadHlsTrackAsync(choice.Video!, (address, cancellation) => FetchAsync(address, null, cancellation), timeout.Token);
                    sample = pieces[0];
                }
                if (!SameOrigin(sample.Address, manifest)) return default;
                return await ProbeMetadataAsync(probe, sample, FetchAsync, timeout.Token);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { return default; }
            catch (Exception ex) when (ex is IOException or HttpRequestException or InvalidDataException or
                NotSupportedException or Win32Exception or JsonException) { return default; }
        }

        async Task<HttpResponseMessage> FetchAsync(Uri uri, RangeHeaderValue? range, CancellationToken cancellation)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Range = range;
            request.Headers.Referrer = Referrer(sourcePage, uri);
            request.Headers.AcceptEncoding.ParseAdd("identity");
            return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation);
        }
    }

    private static async Task<VideoMetadata> ProbeMetadataAsync(string probe, StreamPiece piece,
        Func<Uri, RangeHeaderValue?, CancellationToken, Task<HttpResponseMessage>> fetch, CancellationToken token)
    {
        long start = piece.Offset ?? 0;
        int size = (int)Math.Min(SampleLimit, piece.Length ?? SampleLimit);
        using var response = await fetch(piece.Address, new RangeHeaderValue(start, start + size - 1), token);
        if (response.StatusCode == HttpStatusCode.PartialContent)
        {
            var range = response.Content.Headers.ContentRange;
            if (range?.Unit != "bytes" || range.From != start || range.To is not long end || end < start || end - start >= size)
                return default;
            size = (int)(end - start + 1);
        }
        else if (response.StatusCode != HttpStatusCode.OK || start != 0) return default;
        if (response.Content.Headers.ContentEncoding.Any(value => !value.Equals("identity", StringComparison.OrdinalIgnoreCase))) return default;

        await using var body = await response.Content.ReadAsStreamAsync(token);
        var buffer = new byte[size];
        int length = await body.ReadAtLeastAsync(buffer, size, false, token);
        if (length == 0) return default;
        var startInfo = new ProcessStartInfo(probe)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (string arg in new[] { "-v", "error", "-protocol_whitelist", "pipe", "-probesize", SampleLimit.ToString(Invariant),
            "-analyzeduration", "1000000", "-f", piece.Initialization ? "mov" : "mpegts", "-select_streams", "v:0",
            "-show_entries", "stream=height,avg_frame_rate,r_frame_rate,codec_name", "-of", "json", "-i", "pipe:0" })
            startInfo.ArgumentList.Add(arg);
        using var process = Process.Start(startInfo)!;
        try
        {
            Task<string> output = process.StandardOutput.ReadToEndAsync(token);
            Task<string> errors = process.StandardError.ReadToEndAsync(token);
            await process.StandardInput.BaseStream.WriteAsync(buffer.AsMemory(0, length), token);
            process.StandardInput.Close();
            await process.WaitForExitAsync(token);
            string json = await output;
            await errors;
            if (process.ExitCode != 0) return default;
            using var data = JsonDocument.Parse(json);
            if (!data.RootElement.TryGetProperty("streams", out var streams) || streams.GetArrayLength() == 0) return default;
            var stream = streams[0];
            int height = stream.TryGetProperty("height", out var value) && value.TryGetInt32(out int number) && number is > 0 and <= 8640 ? number : 0;
            double fps = FrameRate(Text("avg_frame_rate"));
            if (fps == 0 && !piece.Initialization) fps = FrameRate(Text("r_frame_rate"));
            return new(height, fps, Text("codec_name"));

            string? Text(string name) => stream.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.String ? field.GetString() : null;
        }
        finally
        {
            try { if (!process.HasExited) process.Kill(true); }
            catch (InvalidOperationException) { }
        }
    }

    private static bool SameOrigin(Uri left, Uri right) =>
        string.Equals(left.GetLeftPart(UriPartial.Authority), right.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase);
}
