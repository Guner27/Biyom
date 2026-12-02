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

    private static async Task<Choice[]> FillMissingHeightsAsync(Choice[] choices, object document, Uri manifest, string sourcePage,
        string? toolsRoot, CancellationToken token)
    {
        if (toolsRoot is null || choices.All(choice => choice.Height > 0)) return choices;
        string probe = Path.Combine(toolsRoot, "Araclar", "ffprobe.exe");
        if (!File.Exists(probe)) return choices;

        using var client = new HttpClient(new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = false });
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        var measured = new Dictionary<string, int>();
        for (int index = 0; index < choices.Length && !timeout.IsCancellationRequested; index++)
        {
            var choice = choices[index];
            if (choice.Height > 0) continue;
            string key = choice.Video?.AbsoluteUri ?? choice.VideoId;
            if (!measured.TryGetValue(key, out int height))
            {
                if (measured.Count == ProbeLimit) continue;
                height = await MeasureAsync(choice);
                measured.Add(key, height);
            }
            if (height > 0) choices[index] = choice with { Height = height };
        }
        token.ThrowIfCancellationRequested();
        return choices;

        async Task<int> MeasureAsync(Choice choice)
        {
            try
            {
                StreamPiece sample;
                if (document is DashDocument dash)
                    sample = dash.Plan(choice).Tracks[0].Pieces[0];
                else
                {
                    var (uri, lines) = ((Uri, string[]))document;
                    if (!SameOrigin(uri, manifest) || !SameOrigin(choice.Video!, uri)) return 0;
                    var pieces = choice.Video == uri ? ParseHlsTrack(uri, lines) :
                        await ReadHlsTrackAsync(choice.Video!, (address, cancellation) => FetchAsync(address, null, cancellation), timeout.Token);
                    sample = pieces[0];
                }
                if (!SameOrigin(sample.Address, manifest)) return 0;
                return await ProbeHeightAsync(probe, sample, FetchAsync, timeout.Token);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { return 0; }
            catch (Exception ex) when (ex is IOException or HttpRequestException or InvalidDataException or
                NotSupportedException or Win32Exception or JsonException) { return 0; }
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

    private static async Task<int> ProbeHeightAsync(string probe, StreamPiece piece,
        Func<Uri, RangeHeaderValue?, CancellationToken, Task<HttpResponseMessage>> fetch, CancellationToken token)
    {
        long start = piece.Offset ?? 0;
        int size = (int)Math.Min(SampleLimit, piece.Length ?? SampleLimit);
        using var response = await fetch(piece.Address, new RangeHeaderValue(start, start + size - 1), token);
        if (response.StatusCode == HttpStatusCode.PartialContent)
        {
            var range = response.Content.Headers.ContentRange;
            if (range?.Unit != "bytes" || range.From != start || range.To is not long end || end < start || end - start >= size)
                return 0;
            size = (int)(end - start + 1);
        }
        else if (response.StatusCode != HttpStatusCode.OK || start != 0) return 0;
        if (response.Content.Headers.ContentEncoding.Any(value => !value.Equals("identity", StringComparison.OrdinalIgnoreCase))) return 0;

        await using var body = await response.Content.ReadAsStreamAsync(token);
        var buffer = new byte[size];
        int length = await body.ReadAtLeastAsync(buffer, size, false, token);
        if (length == 0) return 0;
        var startInfo = new ProcessStartInfo(probe)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (string arg in new[] { "-v", "error", "-protocol_whitelist", "pipe", "-probesize", SampleLimit.ToString(Invariant),
            "-analyzeduration", "1000000", "-f", piece.Initialization ? "mov" : "mpegts", "-select_streams", "v:0",
            "-show_entries", "stream=height", "-of", "json", "-i", "pipe:0" })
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
            if (process.ExitCode != 0) return 0;
            using var data = JsonDocument.Parse(json);
            if (!data.RootElement.TryGetProperty("streams", out var streams) || streams.GetArrayLength() == 0 ||
                !streams[0].TryGetProperty("height", out var value) || !value.TryGetInt32(out int height))
                return 0;
            return height is > 0 and <= 8640 ? height : 0;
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
