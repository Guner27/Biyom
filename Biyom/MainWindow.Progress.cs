using System.Windows;
using System.Windows.Threading;

namespace Biyom;

public partial class MainWindow
{
    private readonly Dictionary<Guid, ProgressWindow> progressWindows = new();
    private readonly Dictionary<Guid, CompletedWindow> completedWindows = new();

    private void ShowProgress_Click(object sender, RoutedEventArgs e)
    {
        if (SingleSelection is { } job) ShowProgress(job, activate: true);
    }

    private void ShowProgress(DownloadJob job, bool activate)
    {
        if (settingsWindow is { IsVisible: true })
        {
            if (activate) QueueSettingsAttention();
            pendingProgress.Add(job);
            return;
        }
        if (job.Status == "Tamamlandı")
        {
            ShowCompleted(job);
            return;
        }
        if (!progressWindows.TryGetValue(job.Id, out var window))
        {
            window = new ProgressWindow(job, () => active.ContainsKey(job.Id), () => ResumeJobs([job]),
                () => PauseJobs([job]), () => CancelJobs([job]), preferences.ShowDownloadCompletion, SetCompletionPreference);
            progressWindows[job.Id] = window;
            GuardSettingsInput(window);
            window.Closed += (_, _) => progressWindows.Remove(job.Id);
            ShowOnTopOnce(window);
        }
        if (activate) { window.WindowState = WindowState.Normal; window.Activate(); }
    }

    private void SetCompletionPreference(bool show)
    {
        if (preferences.ShowDownloadCompletion == show) return;
        preferences.ShowDownloadCompletion = show;
        SavePreferences();
    }

    private void CloseProgress(DownloadJob job)
    {
        if (progressWindows.TryGetValue(job.Id, out var progress)) progress.Close();
    }

    private void CompleteProgress(DownloadJob job)
    {
        if (job.Status is not ("Tamamlandı" or "İptal edildi")) return;
        CloseProgress(job);
        if (job.Status == "Tamamlandı" && !closing && preferences.ShowDownloadCompletion) ShowCompleted(job);
    }

    private void ShowCompleted(DownloadJob job)
    {
        if (settingsWindow is { IsVisible: true })
        {
            pendingCompletions.Add(job);
            return;
        }
        if (completedWindows.TryGetValue(job.Id, out var existing))
        {
            existing.WindowState = WindowState.Normal;
            existing.Activate();
            return;
        }
        var window = new CompletedWindow(job);
        completedWindows[job.Id] = window;
        GuardSettingsInput(window);
        window.Closed += (_, _) => completedWindows.Remove(job.Id);
        ShowOnTopOnce(window);
    }

    internal static void ShowOnTopOnce(Window window)
    {
        window.Topmost = true;
        window.Show();
        window.Activate();
        window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            if (window.IsVisible) window.Topmost = false;
        });
    }
}
