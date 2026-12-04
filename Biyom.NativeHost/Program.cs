using Biyom.Bridge;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;

using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
using var output = Console.OpenStandardOutput();
try
{
    if (!ExtensionIdentity.AllowsHostArguments(args))
        throw new ArgumentException("Bu eklentiye izin verilmiyor.");
    using var input = Console.OpenStandardInput();
    var request = await Protocol.ReadAsync<BrowserRequest>(input, timeout.Token);
    Protocol.Validate(request);
    string executable = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "Biyom.exe"));
    if (!File.Exists(executable)) throw new FileNotFoundException("Biyom uygulaması bulunamadı. Paketi yeniden derleyin veya kurun.");
    BridgeReply reply;
    if (request.Action is "inspect-youtube" or "inspect-stream")
    {
        bool stream = request.Action == "inspect-stream";
        string root = Path.GetDirectoryName(executable)!;
        VideoOption[] video = [];
        int[] audio = [];
        YoutubeSourceAudio[]? sourceAudio = null;
        YoutubeMusicInfo? music = null;
        double? durationSeconds = null;
        long? mp3SourceBytes = null;
        MediaTrackGroup[]? trackGroups = null;
        string? providerDiagnostic = null;
        if (stream && request.Provider != "yt-dlp")
        {
            try { (video, trackGroups) = await StreamManifest.InspectTracksAsync(request.Url, request.Mime, request.SourcePage, timeout.Token, root); }
            catch (InvalidDataException) when (request.Provider != "biyom") { throw; }
            catch (System.Net.Http.HttpRequestException ex)
            {
                providerDiagnostic = ex.StatusCode switch
                {
                    System.Net.HttpStatusCode.Forbidden => "Sunucu yayın listesi isteğini reddetti (HTTP 403). Videoyu yeniden açıp deneyin.",
                    System.Net.HttpStatusCode.Gone => "Yayın listesi adresi artık geçerli değil (HTTP 410). Videoyu yeniden açın.",
                    { } code => $"Yayın listesi alınamadı (HTTP {(int)code}).",
                    _ => "Yayın listesi alınamadı."
                };
            }
            catch (Exception ex) when (ex is NotSupportedException or InvalidDataException or IOException)
            {
                providerDiagnostic = ex switch
                {
                    NotSupportedException => "Yayın listesi yapısı Biyom tarafından desteklenmiyor.",
                    InvalidDataException { Message: StreamManifest.ProtectedStream or StreamManifest.LiveStream } => ex.Message,
                    InvalidDataException => "Yayın listesi geçersiz veya desteklenmeyen bir yayın içeriyor.",
                    _ => "Yayın listesi okunamadı."
                };
            }
        }
        if (video.Length == 0 && request.Provider != "biyom")
        {
            var options = await YoutubeTools.InspectAsync(root, request.Url, timeout.Token, stream ? request.Mime : "", request.SourcePage);
            video = stream ? options.Video.Where(option => option.VideoId.Length > 0).ToArray() : options.Video;
            if (!stream)
            {
                audio = options.AudioBitrates;
                sourceAudio = options.SourceAudio;
                music = options.Music;
                durationSeconds = options.DurationSeconds;
                mp3SourceBytes = options.Mp3SourceBytes;
            }
            trackGroups = options.TrackGroups;
        }
        bool found = video.Length > 0 || audio.Length > 0 || sourceAudio is { Length: > 0 };
        reply = new(found, found ? "Kaliteler bulundu." : "İndirilebilir ses veya görüntü kalitesi bulunamadı.",
            Options: video, AudioBitrates: audio, TrackGroups: trackGroups, SourceAudio: sourceAudio, Music: music,
            DurationSeconds: durationSeconds, Mp3SourceBytes: mp3SourceBytes,
            ProviderDiagnostic: request.Provider == "biyom" && !found ? providerDiagnostic ?? "Yayın listesinde Biyom’un kullanabileceği kalite bulunamadı." : null);
        while (reply.TrackGroups is { Length: > 0 } groups &&
            JsonSerializer.SerializeToUtf8Bytes(reply, Protocol.Json).Length > Protocol.MaxMessage)
        {
            var largest = groups.MaxBy(group => group.Audio.Length + group.Subtitles.Length)!;
            var smaller = largest.Subtitles.Length > largest.Audio.Length
                ? largest with { Subtitles = largest.Subtitles[..^1] }
                : largest with { Audio = largest.Audio[..^1] };
            reply = reply with { TrackGroups = groups.Select(group => group == largest ? smaller : group)
                .Where(group => group.Audio.Length + group.Subtitles.Length > 0).ToArray() };
        }
    }
    else if (request.Action == "ping") reply = new(true, "Biyom uygulama köprüsü hazır (0.8.18).");
    else
    {
        using var pipe = new NamedPipeClientStream(".", Protocol.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try { await pipe.ConnectAsync(800, timeout.Token); }
        catch (TimeoutException)
        {
            var start = new ProcessStartInfo(executable) { UseShellExecute = false };
            start.ArgumentList.Add("--from-browser");
            Process.Start(start)?.Dispose();
            await pipe.ConnectAsync(12000, timeout.Token);
        }
        await Protocol.WriteAsync(pipe, request, timeout.Token);
        if (request.Action == "offer-image")
            await BrowserImage.RelayAsync(input, pipe, request.ImageLength, timeout.Token);
        if (Protocol.WaitsForDownloadConfirmation(request.Action))
            timeout.CancelAfter(Timeout.InfiniteTimeSpan);
        reply = await Protocol.ReadAsync<BridgeReply>(pipe, timeout.Token);
    }
    await Protocol.WriteAsync(output, reply, timeout.Token);
}
catch (Exception ex) when (ex is ArgumentException or IOException or InvalidDataException or JsonException or OperationCanceledException or TimeoutException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
{
    using var failTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
    string message = ex is OperationCanceledException or TimeoutException
        ? "Biyom'a ulaşılamadı. Uygulamayı açıp yeniden deneyin." : ex.Message;
    await Protocol.WriteAsync(output, new BridgeReply(false, message), failTimeout.Token);
}



