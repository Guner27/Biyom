using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.IO;
using System.IO.Pipes;
using Biyom.Bridge;
namespace Biyom;
public partial class App : Application
{
    private Mutex? singleton;
    private BrowserBridge? bridge;
    protected override async void OnStartup(StartupEventArgs e)
    {
        singleton = new Mutex(true, @"Local\" + Biyom.Bridge.Protocol.PipeName, out bool first);
        if (!first)
        {
            if (!e.Args.Contains("--from-browser"))
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                using var pipe = new NamedPipeClientStream(".", Protocol.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                try
                {
                    await pipe.ConnectAsync(timeout.Token);
                    await Protocol.WriteAsync(pipe, new BrowserRequest("show"), timeout.Token);
                    await Protocol.ReadAsync<BridgeReply>(pipe, timeout.Token);
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException)
                { MessageBox.Show(T("Biyom zaten açık. Sistem tepsisinden pencereyi açabilirsiniz."), "Biyom"); }
            }
            Shutdown();
            return;
        }
        base.OnStartup(e);
        DownloadStorage.LogDirectory = Protocol.DataDirectory;
        var window = new MainWindow();
        MainWindow = window;
        if (e.Args.Length is 2 or 3 && e.Args[0] == "--preview")
        {
            window.Loaded += async (_, _) =>
            {
                string? screen = e.Args.ElementAtOrDefault(2);
                await Task.Delay(screen == "liste" ? 4500 : 400);
                Window preview = window;
                using var previewEngine = screen == "onay" ? new DownloadEngine() : null;
                if (screen == "onay")
                {
                    preview = new AddWindow(previewEngine!, new DownloadPreferences(),
                        Environment.GetEnvironmentVariable("BIYOM_DOWNLOAD_HOME") ?? Path.GetTempPath(), DownloadPreferences.DefaultQueue,
                        address: "https://example.invalid/muzik/gun-batimi.mp3", name: "Gün batımı.mp3",
                        requiredExtension: ".mp3", formatDescription: "MP3 · 320 kbps");
                }
                else if (screen == "ilerleme")
                {
                    var entry = new DownloadJob
                    {
                        FileName = "Gün batımı.mp4", Total = 80000000, Received = 31200000, Speed = 4100000, Status = "İndiriliyor",
                        Parts = [new(0, 19999999, 20000000, "Hazır"), new(20000000, 39999999, 8600000, "İndiriliyor"),
                            new(40000000, 59999999, 2600000, "İndiriliyor"), new(60000000, 79999999, 0, "Bekliyor")]
                    };
                    preview = new ProgressWindow(entry, () => true, () => {}, () => {}, () => {}, true, _ => {});
                }
                else if (screen == "tamamlandi")
                {
                    var entry = new DownloadJob
                    {
                        FileName = "Gün batımı.mp4", Received = 80000000, Status = "Tamamlandı",
                        Url = "https://example.invalid/video/gun-batimi.mp4",
                        FinalPath = Path.Combine(Environment.GetEnvironmentVariable("BIYOM_DOWNLOAD_HOME") ?? Path.GetTempPath(),
                            "Video", "Gün batımı.mp4")
                    };
                    preview = new CompletedWindow(entry);
                }
                else if (screen == "ayarlar")
                {
                    preview = window.CreateSettingsWindow();
                }
                if (preview != window) { preview.Show(); await Task.Delay(300); }
                var surface = (FrameworkElement)preview.Content;
                var bitmap = new RenderTargetBitmap((int)surface.ActualWidth, (int)surface.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(surface);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using (var file = File.Create(e.Args[1])) encoder.Save(file);
                if (preview != window) preview.Close();
                window.Close();
            };
        }
        bridge = new BrowserBridge((request, imagePath, token) => window.Dispatcher.InvokeAsync(() => window.AcceptBrowserRequest(request, token, imagePath), cancellationToken: token, priority: System.Windows.Threading.DispatcherPriority.Normal).Task.Unwrap());
        if (e.Args.Contains("--from-browser")) window.StartInBackground();
        else window.Show();
    }
    protected override void OnExit(ExitEventArgs e)
    {
        systemThemeTimer.Stop();
        bridge?.Dispose();
        singleton?.Dispose();
        base.OnExit(e);
    }
}



