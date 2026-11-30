using Biyom.Bridge;
using System.IO;
using System.Windows;

namespace Biyom;

public partial class MainWindow
{
    private void Bulk_Click(object sender, RoutedEventArgs e)
    {
        var result = ShowBulkDialog([], "", "", CancellationToken.None);
        if (!result.Ok && result.Message != "Toplu ekleme iptal edildi.") MessageBox.Show(this, result.Message, "Biyom");
    }

    private BridgeReply ShowBulkDialog(IReadOnlyList<string> links, string page, string requestId, CancellationToken token)
    {
        if (bulkDialogOpen || downloadDialog is not null) return new(false, "Biyom’da dosya seçme penceresi zaten açık.");
        bulkDialogOpen = true;
        try
        {
            BringToFront();
            var dialog = new BulkWindow(preferences, QueueSelected ?? DownloadPreferences.DefaultQueue, links) { Owner = this };
            using var registration = token.Register(() => Dispatcher.BeginInvoke(() => { if (dialog.IsVisible) dialog.Close(); }));
            if (token.IsCancellationRequested || dialog.ShowDialog() != true || token.IsCancellationRequested)
                return new(false, "Toplu ekleme iptal edildi.");
            var dateAdded = DateTimeOffset.UtcNow;
            var batch = dialog.Chosen.Select((link, index) => new DownloadJob
            {
                DateAdded = dateAdded,
                Url = link.Address,
                FileName = link.FileName,
                Folder = dialog.Folder ?? preferences.Folder(link.FileName, DefaultFolder),
                GeneralFile = true,
                QueueName = dialog.QueueName,
                Status = dialog.StartNow ? "Kuyrukta" : "Bekletiliyor",
                SourcePage = Protocol.TryFileUri(page, out _) ? page : "",
                UseServerName = true,
                BrowserRequestId = index == 0 ? requestId : ""
            }).ToArray();
            try
            {
                foreach (var job in batch) Directory.CreateDirectory(job.Folder);
                foreach (var job in batch) jobs.Add(job);
                PersistJobList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                foreach (var job in batch) jobs.Remove(job);
                DownloadStorage.Log(null, ex, "batch-save");
                return new(false, "Toplu indirme listesi kaydedilemedi. Kayıt klasörünü ve disk erişimini kontrol edin.");
            }
            if (dialog.Folder is not null)
            {
                foreach (var job in batch) preferences.Remember(job.FileName, job.Folder);
                SavePreferences();
            }
            UpdateView();
            Downloads.SelectedItem = batch[0];
            Pump();
            return new(true, $"{batch.Length} dosya Biyom'a eklendi.", batch[0].Id.ToString());
        }
        finally { bulkDialogOpen = false; }
    }
}
