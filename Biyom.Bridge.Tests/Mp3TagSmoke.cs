using Biyom;
using Biyom.Bridge;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;

internal static class Mp3TagSmoke
{
    internal static async Task RunAsync(string root)
    {
        string tools = Path.Combine(root, "Uygulama", "Araclar");
        string ffmpeg = Path.Combine(tools, "ffmpeg.exe"), ffprobe = Path.Combine(tools, "ffprobe.exe");
        string work = Path.Combine(root, "Biyom.Bridge.Tests", "test-data", "mp3-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        string file = Path.Combine(work, "input.mp3"), art = Path.Combine(work, "original.webp");
        var panel = new YoutubeMusicInfo("Özgün parça ♫", "Çağla & Şahin", "İlk Albüm", 2024,
            "https://lh3.googleusercontent.com/cover=w96-h96-l90-rj");
        var source = new YoutubeMusicInfo("Video başlığı", "Kanal", "", 0, "https://i.ytimg.com/vi/BiyomSong01/maxresdefault.jpg");
        var job = new DownloadJob { Folder = work, Music = panel };
        await Run(ffmpeg, "-f", "lavfi", "-i", "color=teal:s=1536x1536", "-frames:v", "1", "-c:v", "libwebp", art);
        foreach (int rate in new[] { 128, 256, 320 })
        {
            await Run(ffmpeg, "-y", "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=1.2",
                "-c:a", "libmp3lame", "-b:a", rate.ToString(CultureInfo.InvariantCulture) + "k", file);
            using var handler = new CoverHandler(await File.ReadAllBytesAsync(art));
            using var client = new HttpClient(handler);
            string result = await YoutubeMp3Tags.WriteAsync(ffmpeg, job, file, source, CancellationToken.None, client);
            Check(handler.Requests.SequenceEqual(["https://lh3.googleusercontent.com/cover=s0"]), "Tam boy kapak öncelikli değil.");
            await VerifyAsync(result, rate, hasCover: true);
        }

        using (var handler = new CoverHandler([0, 1, 2]))
        using (var client = new HttpClient(handler))
        {
            string result = await YoutubeMp3Tags.WriteAsync(ffmpeg, job, file, source, CancellationToken.None, client);
            Check(handler.Requests.Count == 3, "Geçersiz kapaktan sonra diğer kaynaklar denenmedi.");
            await VerifyAsync(result, 320, hasCover: false);
        }
        Console.WriteLine("PASS ID3v2.3 metadata, 1536×1536 front cover, MP3 bitrates, identical audio packets and missing-cover fallback.");
        return;

        async Task VerifyAsync(string result, int rate, bool hasCover)
        {
            const string entries = "format_tags:stream=codec_type,codec_name,bit_rate,width,height:stream_disposition=attached_pic";
            using var info = JsonDocument.Parse(await Run(ffprobe, "-v", "error", "-show_entries", entries, "-of", "json", result));
            var tags = info.RootElement.GetProperty("format").GetProperty("tags");
            Check(tags.GetProperty("title").GetString() == panel.Title && tags.GetProperty("artist").GetString() == panel.Artist &&
                tags.GetProperty("album").GetString() == panel.Album && tags.GetProperty("date").GetString() == "2024", "ID3 bilgileri eksik.");
            var streams = info.RootElement.GetProperty("streams").EnumerateArray().ToArray();
            Check(streams.Length == (hasCover ? 2 : 1), "Beklenmedik akış sayısı.");
            Check(streams[0].GetProperty("bit_rate").GetString() == (rate * 1000).ToString(CultureInfo.InvariantCulture), "MP3 bit hızı değişti.");
            if (hasCover)
                Check(streams[1].GetProperty("width").GetInt32() == 1536 && streams[1].GetProperty("height").GetInt32() == 1536 &&
                    streams[1].GetProperty("disposition").GetProperty("attached_pic").GetInt32() == 1, "Kapak eksik veya çözünürlüğü değişti.");
            Check((await File.ReadAllBytesAsync(result)).Take(4).SequenceEqual(new byte[] { 73, 68, 51, 3 }), "ID3v2.3 başlığı eksik.");
            Check(await AudioHashesAsync(file) == await AudioHashesAsync(result), "MP3 ses paketleri değişti.");
        }

        Task<string> AudioHashesAsync(string path) =>
            Run(ffprobe, "-v", "error", "-select_streams", "a:0", "-show_packets", "-show_data_hash", "sha256",
                "-show_entries", "packet=data_hash", "-of", "json", path);
    }

    private static async Task<string> Run(string executable, params string[] args)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8
        };
        foreach (string argument in args) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
        Check(process.ExitCode == 0, await error);
        return await output;
    }

    private static void Check(bool success, string message) { if (!success) throw new Exception(message); }

    private sealed class CoverHandler(byte[] art) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!.AbsoluteUri);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(art) });
        }
    }
}
