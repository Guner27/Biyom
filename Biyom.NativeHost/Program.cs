using Biyom.Bridge;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;

using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
using var output = Console.OpenStandardOutput();
try
{
    if (args.Length == 0 || !ExtensionIdentity.Allows(args[0]))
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
        var options = await YoutubeTools.InspectAsync(Path.GetDirectoryName(executable)!, request.Url, timeout.Token, stream ? request.Mime : "");
        var video = stream ? options.Video.Where(option => option.VideoId.Length > 0).ToArray() : options.Video;
        int[] audio = stream ? [] : options.AudioBitrates;
        bool found = video.Length > 0 || audio.Length > 0;
        reply = new(found, found ? "Kaliteler bulundu." : "İndirilebilir ses veya görüntü kalitesi bulunamadı.",
            Options: video, AudioBitrates: audio);
    }
    else if (request.Action == "ping") reply = new(true, "Biyom uygulama köprüsü hazır (0.8.6).");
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



