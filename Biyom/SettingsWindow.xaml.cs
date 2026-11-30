using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace Biyom;

public partial class SettingsWindow : Window
{
    private readonly Func<string, bool, Task<string>> maintain;
    private bool working;

    internal SettingsWindow(DownloadPreferences preferences, string root, Action save, Action tray, Func<string, bool, Task<string>> maintain)
    {
        this.maintain = maintain;
        InitializeComponent();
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
            label.Children.Add(new TextBlock { Text = category, VerticalAlignment = VerticalAlignment.Center });
            var path = new TextBox { IsReadOnly = true, Text = preferences.FolderForCategory(category, root), MinHeight = 33 };
            path.SetBinding(ToolTipProperty, new System.Windows.Data.Binding(nameof(TextBox.Text)) { Source = path });
            System.Windows.Automation.AutomationProperties.SetName(path, category + " kayıt klasörü");
            var browse = new Button { Content = "Klasör seç…", Margin = new Thickness(7, 0, 0, 0), Padding = new Thickness(10, 5, 10, 5) };
            System.Windows.Automation.AutomationProperties.SetName(browse, category + " kayıt klasörünü seç");
            browse.Click += (_, _) =>
            {
                var dialog = new Microsoft.Win32.OpenFolderDialog { Title = category + " kayıt klasörü", InitialDirectory = path.Text };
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
        ShowCompletion.IsChecked = preferences.ShowDownloadCompletion;
        foreach (var option in new[] { KeepInTray, NotifyDownloads, OpenProgress, ShowCompletion })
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
            preferences.ShowDownloadCompletion = ShowCompletion.IsChecked == true;
            save(); tray();
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private async Task VersionsAsync()
    {
        var versions = await Task.WhenAll(Version("yt-dlp", "--version"), Version("ffmpeg", "-version"));
        YtVersion.Text = "yt-dlp · " + versions[0];
        FfmpegVersion.Text = "FFmpeg · " + versions[1];
    }

    private static async Task<string> Version(string name, string flag)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Araclar", name + ".exe");
        if (!File.Exists(path)) return "Kurulu değil";
        try
        {
            var start = new ProcessStartInfo(path, flag) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            using var process = Process.Start(start)!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try
            {
                string output = await process.StandardOutput.ReadToEndAsync(timeout.Token);
                await process.WaitForExitAsync(timeout.Token);
                return process.ExitCode == 0 ? output.Split('\n', 2)[0].Trim() : "Sürüm okunamadı";
            }
            catch (OperationCanceledException) { if (!process.HasExited) process.Kill(); return "Sürüm okunamadı"; }
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception)
        { return "Sürüm okunamadı"; }
    }

    private async void Tool_Click(object sender, RoutedEventArgs e)
    {
        if (working || sender is not Button { Tag: string command }) return;
        var parts = command.Split(':');
        working = true;
        ToolStatus.Text = "İşlem sürüyor…";
        try { ToolStatus.Text = await maintain(parts[0], parts.Length > 1); await VersionsAsync(); }
        finally { working = false; }
    }
}
