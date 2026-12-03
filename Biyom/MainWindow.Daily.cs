using System.Windows;
using Forms = System.Windows.Forms;

namespace Biyom;

public partial class MainWindow
{
    private Forms.NotifyIcon? tray;
    private System.Drawing.Icon? trayIcon;
    private bool exitRequested;

    private void InitializeTray()
    {
        if (tray is not null) return;
        trayIcon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        tray = new Forms.NotifyIcon
        {
            Text = T("Biyom · İndirme Yöneticisi"),
            Icon = trayIcon ?? System.Drawing.SystemIcons.Application,
            ContextMenuStrip = new Forms.ContextMenuStrip()
        };
        tray.ContextMenuStrip.Items.Add(T("Biyom’u aç"), null, (_, _) => Dispatcher.InvokeAsync(BringToFront));
        tray.ContextMenuStrip.Items.Add(T("Çıkış"), null, (_, _) => Dispatcher.InvokeAsync(() => { exitRequested = true; Close(); }));
        tray.MouseClick += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Left) Dispatcher.InvokeAsync(BringToFront);
        };
        tray.BalloonTipClicked += (_, _) => Dispatcher.InvokeAsync(BringToFront);
    }

    private void UpdateTray()
    {
        bool enabled = backgroundLaunch || preferences.KeepInTray || preferences.NotifyDownloads || preferences.Queues.Any(queue => queue.NotifyFinished);
        if (enabled) InitializeTray();
        if (tray is not null) tray.Visible = enabled;
    }

    internal void StartInBackground()
    {
        backgroundLaunch = true;
        UpdateTray();
        ApplySchedules();
    }

    private void NotifyFinished(DownloadJob job)
    {
        if (closing || job.Status != "Tamamlandı") return;
        bool queueFinished = preferences.Queues.Any(q => q.Name == job.QueueName && q.NotifyFinished) &&
            !jobs.Any(item => item.QueueName == job.QueueName && item.Status is not ("Tamamlandı" or "İptal edildi"));
        if (queueFinished) Notify(T("Kuyruk tamamlandı"), job.QueueName);
        else if (preferences.NotifyDownloads) Notify(T("İndirme tamamlandı"), job.FileName);
    }

    private void Notify(string title, string message)
    {
        InitializeTray();
        tray!.Visible = true;
        tray.ShowBalloonTip(4000, title, message, Forms.ToolTipIcon.Info);
    }

    private void ApplySchedules()
    {
        if (closing) return;
        bool changed = false;
        var now = DateTime.Now;
        foreach (var queue in preferences.Queues.Where(q => !q.Stopped))
        {
            bool open = queue.Schedule?.IsOpen(now) != false;
            foreach (var job in jobs.Where(j => j.QueueName == queue.Name && !renewing.Contains(j.Id)))
            {
                bool running = active.ContainsKey(job.Id);
                if (!open && running && !job.IsLiveRecording && job.Status is not ("Duraklatılıyor" or "İptal ediliyor"))
                {
                    job.ResumeOnSchedule = true;
                    PauseJob(job);
                }
                else if (open && !running && (job.ResumeOnSchedule || (queue.Schedule is not null && job.Status == "Bekletiliyor")))
                {
                    job.ResumeOnSchedule = false;
                    job.Status = "Kuyrukta";
                    job.Refresh();
                }
                else continue;
                changed = true;
            }
        }
        if (changed) SaveState();
        Pump();
    }
}
