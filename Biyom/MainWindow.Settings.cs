using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Biyom;

public partial class MainWindow
{

    private bool mediaMaintenance;
    private SettingsWindow? settingsWindow;
    private TaskCompletionSource? settingsClosed;
    private readonly HashSet<UIElement> settingsBlockedContent = [];
    private readonly HashSet<DownloadJob> pendingProgress = [];
    private readonly HashSet<DownloadJob> pendingCompletions = [];
    private bool settingsAttentionQueued, redirectingSettingsFocus;
    private readonly Stopwatch settingsAttentionClock = new();

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        if (settingsWindow is { IsVisible: true }) { QueueSettingsAttention(); return; }
        var window = CreateSettingsWindow();
        settingsWindow = window;
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        settingsClosed = closed;
        bool restoreMainFocus = false;
        window.Closing += (_, args) =>
        {
            restoreMainFocus = !args.Cancel && window.IsActive && IsVisible && !closing;
            if (!restoreMainFocus) return;
            // Hand over foreground ownership before Windows destroys the owned window.
            redirectingSettingsFocus = true;
            try { Activate(); }
            finally { redirectingSettingsFocus = false; }
        };
        window.Closed += (_, _) =>
        {
            settingsWindow = null;
            settingsClosed = null;
            foreach (var element in settingsBlockedContent)
                element.SetCurrentValue(IsHitTestVisibleProperty, true);
            settingsBlockedContent.Clear();
            closed.TrySetResult();
            var progress = pendingProgress.ToArray();
            var completions = pendingCompletions.ToArray();
            pendingProgress.Clear();
            pendingCompletions.Clear();
            if (closing) return;
            if (restoreMainFocus)
                Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
                {
                    if (settingsWindow is null && IsVisible && !closing) Activate();
                });
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                if (closing) return;
                foreach (var job in progress.Where(job => active.ContainsKey(job.Id))) ShowProgress(job, activate: false);
                foreach (var job in completions.Where(job => job.Status == "Tamamlandı" && preferences.ShowDownloadCompletion))
                    ShowCompleted(job);
            });
        };

        // Leave themed controls enabled while disabling hit testing in their content.
        BlockContent(this);
        if (downloadDialog is { } add) BlockContent(add);
        foreach (var progress in progressWindows.Values) BlockContent(progress);
        foreach (var completed in completedWindows.Values) BlockContent(completed);
        ShowOnTopOnce(window);
    }

    private void BlockContent(Window window)
    {
        if (window.Content is not UIElement { IsHitTestVisible: true } content) return;
        settingsBlockedContent.Add(content);
        content.SetCurrentValue(IsHitTestVisibleProperty, false);
    }

    private async Task<bool> WaitForSettingsAsync(CancellationToken token)
    {
        while (settingsClosed is { } closed)
        {
            QueueSettingsAttention();
            try { await closed.Task.WaitAsync(token); }
            catch (OperationCanceledException) { return false; }
        }
        return !closing && !token.IsCancellationRequested;
    }

    private void GuardSettingsInput(Window window)
    {
        window.SourceInitialized += (_, _) =>
            HwndSource.FromHwnd(new WindowInteropHelper(window).Handle)?.AddHook(SettingsInputHook);
        window.Activated += (_, _) => QueueSettingsAttention();
    }

    private IntPtr SettingsInputHook(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int mouseActivate = 0x0021, systemCommand = 0x0112;
        const int mouseDown = 0x0201, rightMouseDown = 0x0204, middleMouseDown = 0x0207, nonClientMouseDown = 0x00A1;
        const int keyDown = 0x0100, systemKeyDown = 0x0104, character = 0x0102, noActivateAndEat = 4;
        if (settingsWindow is not { IsVisible: true } || message is not
            (mouseActivate or systemCommand or mouseDown or rightMouseDown or middleMouseDown or nonClientMouseDown or keyDown or systemKeyDown or character))
            return IntPtr.Zero;
        handled = true;
        QueueSettingsAttention();
        return message == mouseActivate ? new IntPtr(noActivateAndEat) : IntPtr.Zero;
    }

    private void QueueSettingsAttention()
    {
        if (settingsWindow is not { IsVisible: true } window || settingsAttentionQueued || redirectingSettingsFocus)
            return;
        settingsAttentionQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            settingsAttentionQueued = false;
            if (settingsWindow != window || !window.IsVisible || closing) return;
            redirectingSettingsFocus = true;
            try
            {
                Window target = window;
                while (!target.IsEnabled && target.OwnedWindows.Cast<Window>().LastOrDefault(child => child.IsVisible) is { } child)
                    target = child;
                if (!target.IsActive)
                {
                    if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                    if (IsEnabled) Activate();
                    if (target.IsEnabled) target.Activate();
                }
                if (!settingsAttentionClock.IsRunning || settingsAttentionClock.ElapsedMilliseconds >= 350)
                {
                    settingsAttentionClock.Restart();
                    System.Media.SystemSounds.Exclamation.Play();
                    window.HighlightAttention();
                }
            }
            finally { redirectingSettingsFocus = false; }
        });
    }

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

    internal bool CanApplyUpdate() =>
        !closing && active.Count == 0 && renewing.Count == 0 && downloadDialog is null && !mediaMaintenance && TrySaveState();

    internal void ExitForUpdate()
    {
        exitRequested = true;
        Close();
    }

    private async Task<string> RunMaintenanceAsync(string action, bool restore)
    {
        bool bridge = action == "Bridge";
        if (!bridge && (mediaMaintenance || downloadPreparation?.IsRunning == true ||
            jobs.Any(job => job.UsesMediaTool && active.ContainsKey(job.Id) || job.YoutubePreparation?.IsRunning == true)))
            return T("Medya indirmeleri duraklatıldığında araç güncellemesini yeniden deneyin.");
        try
        {
            mediaMaintenance = !bridge;
            string scriptName = bridge ? "BrowserHost.ps1" : "YouTubeTools.ps1";
            string script = Path.Combine(AppContext.BaseDirectory, "Kurulum", scriptName);
            if (!File.Exists(script))
                script = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "Kurulum", scriptName));
            bool needsElevation = !bridge && IsInstalledInProgramFiles(script);
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
            {
                UseShellExecute = needsElevation,
                CreateNoWindow = !needsElevation,
                RedirectStandardOutput = !needsElevation,
                RedirectStandardError = !needsElevation
            };
            if (needsElevation) start.Verb = "runas";
            foreach (string arg in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script })
                start.ArgumentList.Add(arg);
            start.ArgumentList.Add("-AppDirectory");
            start.ArgumentList.Add(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory));
            if (!bridge)
            {
                start.ArgumentList.Add("-Tool");
                start.ArgumentList.Add(action);
                if (restore) start.ArgumentList.Add("-Restore");
            }
            if (!File.Exists(script)) return T("Kurulum betiği bulunamadı. Biyom’u proje klasöründen çalıştırın.");
            using var process = Process.Start(start)!;
            var output = needsElevation ? Task.CompletedTask : process.StandardOutput.ReadToEndAsync();
            var errors = needsElevation ? Task.FromResult("") : process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            string details = await errors;
            await output;
            if (process.ExitCode == 0) return bridge ? T("Tarayıcı köprüsü hazır. Uzantıyı ve açık video sekmelerini yenileyin.") :
                restore ? T("Önceki araç sürümü geri yüklendi.") : T("Araç güncellendi.");
            return T("İşlem tamamlanamadı. ") + details.Trim()[..Math.Min(250, details.Trim().Length)];
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            DownloadStorage.Log(null, ex, "tool-maintenance");
            return T("Kurulum işlemi başlatılamadı.");
        }
        finally { mediaMaintenance = false; Pump(); }
    }

    private static bool IsInstalledInProgramFiles(string script)
    {
        var app = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        if (!string.Equals(script, Path.Combine(app, "Kurulum", "YouTubeTools.ps1"), StringComparison.OrdinalIgnoreCase))
            return false;

        foreach (var folder in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
        {
            string root = Environment.GetFolderPath(folder);
            if (root.Length != 0 && app.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}
