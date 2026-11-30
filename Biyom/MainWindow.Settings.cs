using System.Diagnostics;
using System.IO;
using System.Windows;

namespace Biyom;

public partial class MainWindow
{
    private bool mediaMaintenance;

    private void Settings_Click(object sender, RoutedEventArgs e) => CreateSettingsWindow().ShowDialog();

    internal SettingsWindow CreateSettingsWindow()
    {
        var settings = new SettingsWindow(preferences, DefaultFolder, SavePreferences, UpdateTray, RunMaintenanceAsync)
        {
            Owner = this
        };
        settings.QueueButton.Click += (_, args) => QueueSettings_Click(settings, args);
        settings.NetworkButton.Click += (_, args) => NetworkSettings_Click(settings, args);
        return settings;
    }

    private async Task<string> RunMaintenanceAsync(string action, bool restore)
    {
        bool bridge = action == "Bridge";
        if (!bridge && (mediaMaintenance || jobs.Any(job => job.UsesMediaTool && active.ContainsKey(job.Id))))
            return "Medya indirmeleri duraklatıldığında araç güncellemesini yeniden deneyin.";
        try
        {
            mediaMaintenance = !bridge;
            string root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ".."));
            string script = Path.Combine(root, "Kurulum", bridge ? "Install.ps1" : "YouTubeTools.ps1");
            var start = new ProcessStartInfo("powershell.exe")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            foreach (string arg in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script })
                start.ArgumentList.Add(arg);
            if (!bridge)
            {
                start.ArgumentList.Add("-Tool");
                start.ArgumentList.Add(action);
                if (restore) start.ArgumentList.Add("-Restore");
            }
            if (!File.Exists(script)) return "Kurulum betiği bulunamadı. Biyom’u proje klasöründen çalıştırın.";
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            string details = await errors;
            await output;
            if (process.ExitCode == 0) return bridge ? "Tarayıcı köprüsü hazır. Uzantıyı ve açık video sekmelerini yenileyin." :
                restore ? "Önceki araç sürümü geri yüklendi." : "Araç güncellendi.";
            return "İşlem tamamlanamadı. " + details.Trim()[..Math.Min(250, details.Trim().Length)];
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            DownloadStorage.Log(null, ex, "tool-maintenance");
            return "Kurulum işlemi başlatılamadı.";
        }
        finally { mediaMaintenance = false; Pump(); }
    }
}
