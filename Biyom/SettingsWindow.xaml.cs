using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;

namespace Biyom;

public partial class SettingsWindow : Window
{
    private readonly Func<string, bool, Task<string>> maintain;
    private bool working;
    private readonly CancellationTokenSource updateLifetime = new();
    private WindowsUpdates.Release? downloadUpdate;

    internal void HighlightAttention()
    {
        var pulse = new DoubleAnimationUsingKeyFrames();
        pulse.KeyFrames.Add(new DiscreteDoubleKeyFrame(0.95, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        pulse.KeyFrames.Add(new DiscreteDoubleKeyFrame(0.95, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(550))));
        TimeSpan end = TimeSpan.FromMilliseconds(950);
        pulse.KeyFrames.Add(SystemParameters.ClientAreaAnimation
            ? new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(end))
            : new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(end)));
        pulse.FillBehavior = FillBehavior.Stop;
        AttentionGlow.BeginAnimation(OpacityProperty, pulse);
    }

    internal SettingsWindow(DownloadPreferences preferences, string root, Action save, Action tray, Func<string, bool, Task<string>> maintain)
    {
        this.maintain = maintain;
        InitializeComponent();
        InstalledVersion.Text = F("Yüklü sürüm {0}", WindowsUpdates.InstalledText);
        LanguageChoice.ItemsSource = Localization.AvailableLanguages;
        LanguageChoice.SelectedValue = Localization.Normalize(preferences.Language);
        ShowLanguageNotice();
        LanguageChoice.SelectionChanged += (_, _) =>
        {
            if (LanguageChoice.SelectedValue is not string language) return;
            preferences.Language = language;
            save();
            ShowLanguageNotice();
        };
        Closed += (_, _) =>
        {
            updateLifetime.Cancel();
            updateLifetime.Dispose();
        };
        void ShowLanguageNotice() => LanguageNotice.Visibility =
            preferences.Language == Localization.Language ? Visibility.Collapsed : Visibility.Visible;
        foreach (var (theme, option) in new[]
        {
            (ThemePreference.Light, LightTheme), (ThemePreference.Dark, DarkTheme), (ThemePreference.System, SystemTheme)
        })
        {
            option.IsChecked = preferences.Theme == theme;
            option.Checked += (_, _) =>
            {
                preferences.Theme = theme;
                ((App)Application.Current).SetTheme(theme);
                save();
            };
        }
        Closing += (_, args) => { if (working) args.Cancel = true; };
        var icons = (FileIconConverter)FindResource("FileIcon");
        foreach (string category in DownloadPreferences.Categories)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 5) };
            row.ColumnDefinitions.Add(new() { Width = new GridLength(110) });
            row.ColumnDefinitions.Add(new());
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            var label = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            label.Children.Add(new Image { Source = icons.Icon(category), Width = 21, Height = 21, Margin = new Thickness(0, 0, 7, 0) });
            label.Children.Add(new TextBlock { Text = T(category), VerticalAlignment = VerticalAlignment.Center });
            var path = new TextBox { IsReadOnly = true, Text = preferences.FolderForCategory(category, root), MinHeight = 33 };
            path.SetBinding(ToolTipProperty, new System.Windows.Data.Binding(nameof(TextBox.Text)) { Source = path });
            System.Windows.Automation.AutomationProperties.SetName(path, F("{0} kayıt klasörü", T(category)));
            var browse = new Button { Content = T("Klasör seç…"), Margin = new Thickness(7, 0, 0, 0), Padding = new Thickness(10, 5, 10, 5) };
            System.Windows.Automation.AutomationProperties.SetName(browse, F("{0} kayıt klasörünü seç", T(category)));
            browse.Click += (_, _) =>
            {
                var dialog = new Microsoft.Win32.OpenFolderDialog { Title = F("{0} kayıt klasörü", T(category)), InitialDirectory = path.Text };
                if (dialog.ShowDialog(this) != true) return;
                path.Text = dialog.FolderName;
                preferences.RememberFolder(category, path.Text);
                save();
            };
            Grid.SetColumn(path, 1);
            Grid.SetColumn(browse, 2);
            row.Children.Add(label); row.Children.Add(path); row.Children.Add(browse);
            FolderRows.Children.Add(row);
        }
        KeepInTray.IsChecked = preferences.KeepInTray;
        NotifyDownloads.IsChecked = preferences.NotifyDownloads;
        OpenProgress.IsChecked = preferences.OpenProgressOnStart;
        PrefetchHttp.IsChecked = preferences.PrefetchHttpBeforeApproval;
        ShowCompletion.IsChecked = preferences.ShowDownloadCompletion;
        foreach (var option in new[] { KeepInTray, NotifyDownloads, OpenProgress, ShowCompletion, PrefetchHttp })
        {
            option.Checked += Changed;
            option.Unchecked += Changed;
        }
        Loaded += async (_, _) => await VersionsAsync();

        void Changed(object sender, RoutedEventArgs args)
        {
            preferences.KeepInTray = KeepInTray.IsChecked == true;
            preferences.NotifyDownloads = NotifyDownloads.IsChecked == true;
            preferences.OpenProgressOnStart = OpenProgress.IsChecked == true;
            preferences.PrefetchHttpBeforeApproval = PrefetchHttp.IsChecked == true;
            preferences.ShowDownloadCompletion = ShowCompletion.IsChecked == true;
            save(); tray();
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        var token = updateLifetime.Token;
        CheckUpdatesButton.IsEnabled = false;
        DownloadUpdateButton.Visibility = Visibility.Collapsed;
        downloadUpdate = null;
        UpdateStatus.Text = T("Güncellemeler denetleniyor…");
        try
        {
            var release = await WindowsUpdates.CheckAsync(token);
            if (token.IsCancellationRequested) return;
            if (release is null) UpdateStatus.Text = T("Güncelleme bilgisi henüz yayımlanmadı.");
            else if (release.Version <= WindowsUpdates.Installed) UpdateStatus.Text = T("Biyom güncel.");
            else
            {
                downloadUpdate = release;
                DownloadUpdateButton.Visibility = Visibility.Visible;
                UpdateStatus.Text = F("{0} sürümü indirilebilir.", release.Version.ToString(3));
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or JsonException or OperationCanceledException)
        {
            if (!token.IsCancellationRequested) UpdateStatus.Text = T("Güncellemeler denetlenemedi. Daha sonra yeniden deneyin.");
        }
        finally { if (!token.IsCancellationRequested) CheckUpdatesButton.IsEnabled = true; }
    }

    private async void DownloadUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (downloadUpdate is not { } release || Owner is not MainWindow main) return;
        var token = updateLifetime.Token;
        DownloadUpdateButton.IsEnabled = CheckUpdatesButton.IsEnabled = false;
        UpdateStatus.Text = T("Güncelleme indiriliyor ve doğrulanıyor…");
        string? installer = null;
        try
        {
            installer = await WindowsUpdates.DownloadAsync(release, token);
            token.ThrowIfCancellationRequested();
            string? directory = WindowsUpdates.InstalledDirectory();
            if (directory is not null && !main.CanApplyUpdate())
            {
                UpdateStatus.Text = T("Açık indirmeleri ve işlemleri bitirdikten sonra yeniden deneyin.");
                return;
            }

            var start = new ProcessStartInfo(installer) { UseShellExecute = true, Verb = "runas" };
            if (directory is not null)
            {
                start.ArgumentList.Add("/SILENT");
                start.ArgumentList.Add("/SP-");
                start.ArgumentList.Add("/NORESTART");
                start.ArgumentList.Add("/DIR=" + directory);
                start.ArgumentList.Add($"/BiyomUpdatePid={Environment.ProcessId}");
            }

            using var process = Process.Start(start) ?? throw new IOException("Setup could not be started.");
            installer = null;
            UpdateStatus.Text = T("Güncelleme kurulumu başlatıldı.");
            if (directory is not null) main.ExitForUpdate();
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            UpdateStatus.Text = T("Güncelleme iptal edildi.");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or
            UnauthorizedAccessException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            if (!token.IsCancellationRequested)
            {
                DownloadStorage.Log(null, ex, "windows-update");
                UpdateStatus.Text = T("Güncelleme yüklenemedi. Daha sonra yeniden deneyin.");
            }
        }
        finally
        {
            if (installer is not null) WindowsUpdates.DeleteDownload(installer);
            if (!token.IsCancellationRequested) DownloadUpdateButton.IsEnabled = CheckUpdatesButton.IsEnabled = true;
        }
    }

    private void BrowserGuide_Click(object sender, RoutedEventArgs e) => OpenLink(WindowsUpdates.BrowserGuide);

    private void OpenLink(Uri uri)
    {
        try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception)
        { MessageBox.Show(this, T("İndirme bağlantısı açılamadı."), "Biyom"); }
    }

    private async Task VersionsAsync()
    {
        var versions = await Task.WhenAll(Version("yt-dlp", "--version"), Version("ffmpeg", "-version"));
        YtVersion.Text = "yt-dlp · " + versions[0];
        FfmpegVersion.Text = "FFmpeg · " + versions[1];
    }

    private static async Task<string> Version(string name, string flag)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Araclar", name + ".exe");
        if (!File.Exists(path)) return T("Kurulu değil");
        try
        {
            var start = new ProcessStartInfo(path, flag) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            using var process = Process.Start(start)!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try
            {
                string output = await process.StandardOutput.ReadToEndAsync(timeout.Token);
                await process.WaitForExitAsync(timeout.Token);
                return process.ExitCode == 0 ? output.Split('\n', 2)[0].Trim() : T("Sürüm okunamadı");
            }
            catch (OperationCanceledException) { if (!process.HasExited) process.Kill(); return T("Sürüm okunamadı"); }
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception)
        { return T("Sürüm okunamadı"); }
    }

    private async void Tool_Click(object sender, RoutedEventArgs e)
    {
        if (working || sender is not Button { Tag: string command }) return;
        var parts = command.Split(':');
        working = true;
        ToolStatus.Text = T("İşlem sürüyor…");
        try { ToolStatus.Text = await maintain(parts[0], parts.Length > 1); await VersionsAsync(); }
        finally { working = false; }
    }
}
