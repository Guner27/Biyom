using Biyom;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

internal static class DashboardSmoke
{
    internal static string Prepare(string state, string downloads, string baseUrl)
    {
        Directory.CreateDirectory(state);
        string folder = Path.Combine(downloads, "Video");
        Directory.CreateDirectory(folder);
        string completed = Path.Combine(folder, "ornek.webm");
        File.WriteAllText(completed, "İlk çıktı");
        var jobs = new[]
        {
            Seed("ornek.webm", "Tamamlandı", completed),
            Seed("duraklatildi.webm", "Duraklatıldı", ""),
            Seed("bekletiliyor.webm", "Bekletiliyor", ""),
            Seed("ikinci.webm", "Duraklatıldı", "")
        };
        File.WriteAllText(Path.Combine(state, "downloads.json"), JsonSerializer.Serialize(jobs));
        File.WriteAllText(Path.Combine(state, "preferences.json"), """{"ShowDownloadCompletion":false,"OpenProgressOnStart":false}""");
        return completed;

        object Seed(string name, string status, string saved) => new
        {
            Id = Guid.NewGuid(), Url = baseUrl + name, Folder = folder, FileName = name, Status = status,
            FinalPath = saved, Total = 65536, Received = saved.Length > 0 ? new FileInfo(saved).Length : 0,
            GeneralFile = true
        };
    }

    internal static Task Run(string output, string state, string downloads, string completed)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ui = new Thread(() =>
        {
            try
            {
                Environment.SetEnvironmentVariable("BIYOM_DATA_HOME", state);
                Environment.SetEnvironmentVariable("BIYOM_DOWNLOAD_HOME", downloads);
                var app = new App();
                app.InitializeComponent();
                app.Startup += (_, _) => app.Dispatcher.InvokeAsync(async () =>
                {
                    try
                    {
                        await Test((MainWindow)app.MainWindow, output, state, completed);
                        done.TrySetResult();
                    }
                    catch (Exception ex) { done.TrySetException(ex); }
                    finally { app.MainWindow?.Close(); }
                }, DispatcherPriority.ApplicationIdle);
                app.Run();
            }
            catch (Exception ex) { done.TrySetException(ex); }
        }) { IsBackground = true };
        ui.SetApartmentState(ApartmentState.STA);
        ui.Start();
        return done.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    private static async Task Test(MainWindow main, string output, string state, string completed)
    {
        var grid = Control<DataGrid>(main, "Downloads");
        var canvas = Control<Canvas>(main, "MarqueeLayer");
        var marquee = Control<FrameworkElement>(main, "Marquee");
        var menu = grid.ContextMenu;
        TestAppearance(main, grid, output, state);
        main.WindowState = WindowState.Maximized;
        await Task.Delay(120);
        Check(main.WindowState == WindowState.Maximized, "Ana pencere büyütülemedi.");
        main.WindowState = WindowState.Normal;
        await Task.Delay(120);

        grid.SelectedItem = grid.Items[0];
        Check(!Enabled("ResumeAction") && !Enabled("PauseAction") && !Enabled("CancelAction") && Enabled("RemoveAction"),
            "Tamamlanan kaydın araç çubuğu hatalı.");
        grid.SelectedItem = grid.Items[1];
        Check(Enabled("ResumeAction") && Enabled("CancelAction") && !Enabled("PauseAction"), "Duraklatılan kaydın araç çubuğu hatalı.");

        var first = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(1);
        var last = (DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(2);
        Call("PrepareMarquee", first.TranslatePoint(new Point(26, 15), canvas), false);
        Call("UpdateMarquee", last.TranslatePoint(new Point(315, 38), canvas));
        Check(marquee.Visibility == Visibility.Visible && marquee.Width > 200 && grid.SelectedItems.Count == 2 &&
            grid.SelectedItems.Contains(first.Item) && grid.SelectedItems.Contains(last.Item), "Seçim çerçevesi iki satırı kapsamadı.");
        Check(!Enabled("PauseAction") && !Enabled("FolderAction") && Enabled("RemoveAction"), "Çoklu seçim kuralları hatalı.");
        main.UpdateLayout();
        SaveImage((FrameworkElement)main.Content, Path.Combine(output, "Biyom-coklu-secim.png"));
        Call("EndMarquee");
        Call("SelectContextRow", last.Item);
        Check(grid.SelectedItems.Count == 2, "Sağ tık mevcut çoklu seçimi bozdu.");
        Call("SelectContextRow", grid.Items[0]);
        Check(grid.SelectedItems.Count == 1 && Menu("MenuOpen").IsEnabled && !Menu("MenuPause").IsEnabled,
            "Sağ tık başka satırı seçmedi veya menü kuralları hatalı.");

        main.UpdateLayout();
        SaveImage((FrameworkElement)main.Content, Path.Combine(output, "Biyom-ana-pencere.png"));
        menu.PlacementTarget = first;
        menu.IsOpen = true;
        await Task.Delay(175);
        menu.UpdateLayout();
        SaveImage(menu, Path.Combine(output, "Biyom-sag-tik.png"));
        menu.IsOpen = false;

        var renameInput = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(45) };
        Exception? renameError = null;
        renameInput.Tick += (_, _) =>
        {
            var dialog = Application.Current.Windows.OfType<Window>().FirstOrDefault(child => child.Title == "Yeniden adlandır" && child.IsLoaded);
            if (dialog is null) return;
            renameInput.Stop();
            try
            {
                Control<TextBox>(dialog, "FileStem").Text = "yeni-ad";
                Control<Button>(dialog, "SaveDownloadName").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            catch (Exception ex) { renameError = ex; dialog.Close(); }
        };
        renameInput.Start();
        try { Click("MenuRename"); }
        finally { renameInput.Stop(); }
        if (renameError is not null) throw renameError;
        string renamed = Path.Combine(Path.GetDirectoryName(completed)!, "yeni-ad.webm");
        Check(File.Exists(renamed) && !File.Exists(completed) && File.ReadAllText(renamed) == "İlk çıktı", "Yeniden adlandırma kaydedilmedi.");

        Click("MenuRedownload");
        string duplicate = Path.Combine(Path.GetDirectoryName(renamed)!, "yeni-ad (1).webm");
        await Until(() => File.Exists(duplicate), "Tekrar indir yeni bir dosya üretmedi.");
        Check(File.ReadAllText(renamed) == "İlk çıktı" && new FileInfo(duplicate).Length == 65536, "Tekrar indir önceki çıktının üzerine yazdı.");

        var original = grid.Items.OfType<DownloadJob>().Single(job => job.FinalPath == renamed);
        var downloaded = grid.Items.OfType<DownloadJob>().Single(job => job.FinalPath == duplicate);
        var paused = grid.Items.OfType<DownloadJob>().Single(job => job.FileName == "duraklatildi.webm");
        var held = grid.Items.OfType<DownloadJob>().Single(job => job.FileName == "bekletiliyor.webm");

        grid.SelectedItem = original;
        DeleteSelection(includeFiles: false, cancel: true);
        Check(grid.Items.Contains(original) && File.Exists(renamed), "Vazgeç, seçili dosyayı etkiledi.");

        grid.SelectedItems.Add(paused);
        DeleteSelection(includeFiles: false);
        Check(!grid.Items.Contains(original) && !grid.Items.Contains(paused) && File.Exists(renamed) && File.Exists(duplicate),
            "Varsayılan çoklu silme listeyi ve diski doğru ayırmadı.");

        grid.SelectedItem = downloaded;
        grid.SelectedItems.Add(held);
        DeleteSelection(includeFiles: true);
        Check(!File.Exists(duplicate) && File.Exists(renamed), "Diskten silme beklenen dosyayla sınırlı kalmadı.");

        using var list = JsonDocument.Parse(File.ReadAllText(Path.Combine(state, "downloads.json")));
        var names = list.RootElement.EnumerateArray().Select(job => job.GetProperty("FileName").GetString()).ToArray();
        Check(!names.Contains(original.FileName) && !names.Contains(downloaded.FileName) &&
            !names.Contains(paused.FileName) && !names.Contains(held.FileName), "Silinen kayıtlar listede kalmış.");
        Console.WriteLine("PASS Ana pencere, seçim, yeniden adlandırma, tekrar indirme, silmeden vazgeçme ve isteğe bağlı diskten silme");

        void DeleteSelection(bool includeFiles, bool cancel = false)
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(45) };
            Exception? error = null;
            bool opened = false;
            timer.Tick += (_, _) =>
            {
                var dialog = Application.Current.Windows.OfType<DeleteDownloadWindow>().FirstOrDefault(child => child.IsLoaded);
                if (dialog is null) return;
                timer.Stop();
                opened = true;
                try
                {
                    var checkbox = Control<CheckBox>(dialog, "DeleteFiles");
                    Check(checkbox.IsEnabled && checkbox.IsChecked == false, "Diskten silme başlangıçta kapalı olmalı.");
                    if (cancel) SaveImage((FrameworkElement)dialog.Content, Path.Combine(output, "Biyom-silme-onayi.png"));
                    checkbox.IsChecked = includeFiles;
                    Control<Button>(dialog, cancel ? "CancelDeletion" : "ConfirmDeletion").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                catch (Exception ex) { error = ex; dialog.Close(); }
            };
            var delete = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(grid), 0, Key.Delete)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            timer.Start();
            try { grid.RaiseEvent(delete); }
            finally { timer.Stop(); }
            if (error is not null) throw error;
            Check(delete.Handled && opened, "Delete Biyom’un onay penceresini açmadı.");
        }

        bool Enabled(string id) => Control<Button>(main, id).IsEnabled;
        MenuItem Menu(string id) => Control<MenuItem>(main, id);
        void Click(string id) => Menu(id).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        void Call(string name, params object[] args) =>
            typeof(MainWindow).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(main, args);
    }

    private static void TestAppearance(MainWindow main, DataGrid downloads, string output, string state)
    {
        var settings = (SettingsWindow)typeof(MainWindow).GetMethod("CreateSettingsWindow", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(main, null)!;
        settings.Show();
        try
        {
            var appearance = Control<TabItem>(settings, "AppearanceTab");
            appearance.IsSelected = true;
            settings.UpdateLayout();
            var light = Control<RadioButton>(settings, "LightTheme");
            var dark = Control<RadioButton>(settings, "DarkTheme");
            var system = Control<RadioButton>(settings, "SystemTheme");
            var mainBody = (Border)main.Content;
            var settingsBody = (Border)settings.Content;
            var heading = ((StackPanel)appearance.Content).Children.OfType<TextBlock>().First();
            Check(system.IsChecked == true, "Önceki ayar dosyası Sistem temasıyla açılmadı.");

            light.IsChecked = true;
            Color lightCanvas = ((SolidColorBrush)mainBody.Background).Color;
            Color lightTable = ((SolidColorBrush)downloads.Background).Color;
            settings.UpdateLayout();
            SaveImage(settingsBody, Path.Combine(output, "Biyom-tema-acik.png"));

            dark.IsChecked = true;
            settings.UpdateLayout();
            main.UpdateLayout();
            Color darkCanvas = ((SolidColorBrush)mainBody.Background).Color;
            var firstRow = (DataGridRow)downloads.ItemContainerGenerator.ContainerFromIndex(0);
            SaveImage(mainBody, Path.Combine(output, "Biyom-koyu.png"));
            SaveImage(settingsBody, Path.Combine(output, "Biyom-tema-koyu.png"));
            Check(dark.IsChecked == true && light.IsChecked == false && system.IsChecked == false && darkCanvas != lightCanvas &&
                ((SolidColorBrush)settingsBody.Background).Color == darkCanvas &&
                ((SolidColorBrush)downloads.Background).Color != lightTable, "Koyu tema açık pencerelere uygulanmadı.");
            Check(((SolidColorBrush)firstRow.Background).Color == ((SolidColorBrush)downloads.Background).Color,
                $"Koyu tema indirme satırına uygulanmadı ({firstRow.Background}, {downloads.Background}).");
            Check(((SolidColorBrush)heading.Foreground).Color == ((SolidColorBrush)settings.Foreground).Color,
                $"Koyu tema ayar metnine uygulanmadı ({heading.Foreground}, {settings.Foreground}).");
            using (var preferences = JsonDocument.Parse(File.ReadAllText(Path.Combine(state, "preferences.json"))))
                Check(preferences.RootElement.GetProperty("Theme").GetInt32() == 2 &&
                    !preferences.RootElement.GetProperty("ShowDownloadCompletion").GetBoolean(),
                    "Tema kaydedilmedi veya kayıtlı indirme tercihleri değişti.");

            system.IsChecked = true;
            const string themeKey = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
            bool windowsDark = Registry.GetValue(themeKey, "AppsUseLightTheme", 1) is 0;
            Check(((SolidColorBrush)mainBody.Background).Color == (windowsDark ? darkCanvas : lightCanvas),
                "Sistem teması Windows uygulama modu ile eşleşmedi.");
            Console.WriteLine("PASS Açık, Koyu ve Sistem seçimi, tema geçişi ve tercih kaydı");
        }
        finally { settings.Close(); }
    }

    private static T Control<T>(FrameworkElement scope, string id) where T : FrameworkElement =>
        scope.FindName(id) as T ?? throw new Exception("Denetim bulunamadı: " + id);

    private static void SaveImage(FrameworkElement surface, string path)
    {
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(surface.ActualWidth), (int)Math.Ceiling(surface.ActualHeight),
            96, 96, PixelFormats.Pbgra32);
        bitmap.Render(surface);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static async Task Until(Func<bool> condition, string message)
    {
        for (int n = 0; n < 65; n++)
        {
            if (condition()) return;
            await Task.Delay(100);
        }
        throw new Exception(message);
    }
}
