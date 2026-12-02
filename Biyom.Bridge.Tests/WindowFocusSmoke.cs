
using Biyom;
using Biyom.Bridge;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

internal static class WindowFocusSmoke
{
    internal static void Run(string root)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { CheckFocus(root); }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(20))) throw new InvalidOperationException("Window test timed out.");
        if (failure is not null) throw new InvalidOperationException("Window test failed.", failure);
    }

    private static void CheckFocus(string root)
    {
        Environment.SetEnvironmentVariable("BIYOM_DATA_HOME", Path.Combine(root, "focus-test-data"));
        var app = new App();
        app.InitializeComponent();
        var main = new MainWindow();
        app.MainWindow = main;
        app.SetTheme(ThemePreference.Dark);
        main.Show();
        var job = new DownloadJob { FileName = "Deneme.mp4", Status = "Duraklatıldı" };
        Call(main, "ShowProgress", job, true);
        var reply = main.AcceptBrowserRequest(new BrowserRequest("download", "https://example.invalid/deneme.mp4",
            Mime: "video/mp4", RequestId: Guid.NewGuid().ToString()), CancellationToken.None);
        Drain();
        var add = app.Windows.OfType<AddWindow>().Single();
        var progress = app.Windows.OfType<ProgressWindow>().Single();
        Check(!add.Topmost && add.IsVisible, "Download confirmation stays topmost.");
        Check((main.FindResource("HeaderLogo") as BitmapImage)?.PixelWidth == 160, "Wrong transparent logo decode size.");
        var transferLogo = (BitmapImage)main.FindResource("TransferHeaderLogo");
        Check(transferLogo.PixelWidth == 96 && transferLogo.UriSource.OriginalString.EndsWith("biyom.png", StringComparison.Ordinal),
            "Brown logo is not loaded at the intended size.");

        Call(main, "Settings_Click", main, new RoutedEventArgs());
        Drain();
        var settings = app.Windows.OfType<SettingsWindow>().Single();
        using var comparison = new ComparisonWindow();
        comparison.Window.Show();
        comparison.Window.Activate();
        Drain();
        Check(comparison.Window.IsActive, "Comparison window did not become active.");
        Check(settings.IsVisible && !settings.Topmost && settings.Owner == main, "Wrong settings window ownership.");
        Check(settings.Content is Border { BorderThickness: var thickness } && thickness == new Thickness(0),
            "Settings root unexpectedly draws a second outline.");
        VerifyOutlines(app, main, settings, root);
        foreach (Window window in new Window[] { main, progress, add })
        {
            Check(window.Content is UIElement { IsHitTestVisible: false, IsEnabled: true }, "Blocked content changed its enabled appearance or accepts hits.");
            Check(SendMessage(new WindowInteropHelper(window).Handle, 0x0021, IntPtr.Zero, (IntPtr)0x02010001) == (IntPtr)4,
                "Blocked click is allowed to activate its target.");
        }
        Drain();
        Check(settings.IsActive && !progress.IsActive && !add.IsActive, "Settings did not get focus.");
        var dashboard = Render(main);
        foreach (string name in new[] { "Categories", "Downloads" })
        {
            var region = (FrameworkElement)main.FindName(name);
            var point = region.TranslatePoint(new Point(region.ActualWidth / 2, region.ActualHeight - 8), (UIElement)main.Content);
            var pixel = new byte[4];
            dashboard.CopyPixels(new Int32Rect((int)point.X, (int)point.Y, 1, 1), pixel, 4, 0);
            Check(pixel.Take(3).Max() < 96, "A dashboard list lost its dark background.");
        }
        Check(settings.FindName("AttentionGlow") is Border { Opacity: > 0, CornerRadius.TopLeft: 22,
                CornerRadius.BottomRight: 22, BorderThickness.Left: 2, BorderThickness.Bottom: 2 },
            "Settings attention outline did not use all four rounded edges.");
        Save(settings, Path.Combine(root, "settings-focus.png"));
        var footer = ((Grid)((Border)settings.Content).Child).Children.OfType<Border>()
            .Single(border => Grid.GetRow(border) == 2);
        typeof(Button).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(footer.Child, null);
        Drain();
        Check(main.IsActive && !comparison.Window.IsActive && !settings.IsVisible, "Closing Settings did not activate Biyom.");
        Check(new Window[] { main, progress, add }.All(w => w.Content is UIElement { IsHitTestVisible: true, IsEnabled: true }), "Windows stayed blocked.");
        add.Close();
        Drain();
        Check(reply.IsCompletedSuccessfully && !reply.Result.Ok, "Cancelled confirmation was not released.");
        progress.Close();
        app.Shutdown();
        Console.WriteLine("PASS Native focus redirection, activation cue, blocked and restored controls, first-show topmost, logo and border.");
    }

    private static void VerifyOutlines(App app, MainWindow main, SettingsWindow settings, string root)
    {
        var outlines = new Window[] { main, settings }.Select(window => (Border)window.FindName("WindowOutline")).ToArray();
        foreach (var theme in new[] { ThemePreference.Light, ThemePreference.Dark })
        {
            app.SetTheme(theme);
            Drain();
            var brush = (LinearGradientBrush)app.FindResource("WindowOutlineBrush");
            var expected = (Color)ColorConverter.ConvertFromString(theme == ThemePreference.Light ? "#CFC3D9" : "#45384E");
            Check(brush.GradientStops.Last().Color == expected, "Window outline brush does not match the selected theme.");
            Check(outlines.All(outline => outline is { BorderThickness.Left: 1, CornerRadius.TopRight: 22,
                IsHitTestVisible: false } && ReferenceEquals(outline.BorderBrush, brush)), "A window outline is missing or uses the wrong style.");
            Save(main, Path.Combine(root, $"dashboard-{theme}.png"));
            Save(settings, Path.Combine(root, $"settings-{theme}.png"));
        }
    }

    private sealed class ComparisonWindow : IDisposable
    {
        public Window Window { get; } = new() { Title = "Focus test window", Width = 300, Height = 180, ShowInTaskbar = false };
        public void Dispose() { if (Window.IsVisible) Window.Close(); }
    }

    private static void Call(MainWindow main, string method, params object[] arguments) =>
        typeof(MainWindow).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(main, arguments);

    private static void Drain() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.SystemIdle);

    private static RenderTargetBitmap Render(Window window)
    {
        var surface = (FrameworkElement)window.Content;
        var bitmap = new RenderTargetBitmap((int)surface.ActualWidth, (int)surface.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(surface);
        return bitmap;
    }

    private static void Save(Window window, string path)
    {
        var bitmap = Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
}
