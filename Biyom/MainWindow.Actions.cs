using Biyom.Bridge;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Biyom;

public partial class MainWindow
{
    private DownloadJob? SingleSelection => Downloads.SelectedItems.Count == 1 ? Selected : null;
    private bool Idle(DownloadJob job) => !active.ContainsKey(job.Id) && !renewing.Contains(job.Id);
    private bool CanResume(DownloadJob job) => Idle(job) && (job.Status is "Duraklatıldı" or "Bekletiliyor" or "Hata" ||
        !job.IsBrowserImage && job.Status == "İptal edildi");
    private bool CanPause(DownloadJob job) => !renewing.Contains(job.Id) &&
        (job.Status == "Kuyrukta" || !job.IsLiveRecording && job.Status is "İndiriliyor" or "Bağlanıyor" or "Yeniden denenecek");
    private bool CanCancel(DownloadJob job) => !renewing.Contains(job.Id) &&
        job.Status is not ("Tamamlandı" or "İptal edildi" or "İptal ediliyor" or "Duraklatılıyor");
    private static bool HasSavedFile(DownloadJob job) => job.Status == "Tamamlandı" && File.Exists(job.FinalPath);
    private bool CanRename(DownloadJob job) => Idle(job) && (job.Status != "Tamamlandı" || HasSavedFile(job));
    private bool CanRedownload(DownloadJob job) => !job.IsBrowserImage && Idle(job) && job.Status is "Tamamlandı" or "İptal edildi" or "Hata";
    private bool CanMoveToQueue(DownloadJob job) => Idle(job) && job.Status != "Tamamlandı";

    private void RefreshSelectionActions()
    {
        var selection = SelectedJobs;
        var single = SingleSelection;
        bool hasFile = single is not null && HasSavedFile(single);
        bool canRenew = CanRenew(single);
        bool canUseNetwork = single is { UsesMediaTool: false, IsBrowserImage: false, Status: not "Tamamlandı" };
        bool hasSource = single is not null && Protocol.TryFileUri(single.SourcePage, out _);
        bool canQueue = selection.Any(CanMoveToQueue);
        ResumeAction.IsEnabled = MenuResume.IsEnabled = selection.Any(CanResume);
        PauseAction.IsEnabled = MenuPause.IsEnabled = selection.Any(CanPause);
        CancelAction.IsEnabled = MenuCancel.IsEnabled = selection.Any(CanCancel);
        RemoveAction.IsEnabled = MenuRemove.IsEnabled = selection.Any(Idle);
        FolderAction.IsEnabled = MenuFolder.IsEnabled = single is not null && Directory.Exists(single.Folder);
        ProgressAction.IsEnabled = MenuProgress.IsEnabled = single is not null;
        MenuOpen.IsEnabled = MenuOpenWith.IsEnabled = hasFile;
        MenuRename.IsEnabled = single is not null && Idle(single) && (single.Status != "Tamamlandı" || hasFile);
        MenuRedownload.IsEnabled = single is not null && CanRedownload(single);
        MenuConnectionGroup.IsEnabled = hasSource || canRenew || canUseNetwork;
        MenuQueueGroup.IsEnabled = canQueue;
        MenuNetwork.IsEnabled = canUseNetwork;
        MenuRenew.IsEnabled = MenuArmRenew.IsEnabled = canRenew;
        MenuSource.IsEnabled = hasSource;
        MenuQueue.IsEnabled = canQueue;
        MenuEarlier.IsEnabled = single is not null && QueueNeighbor(single, earlier: true) is not null;
        MenuLater.IsEnabled = single is not null && QueueNeighbor(single, earlier: false) is not null;
        MenuHigh.IsEnabled = selection.Any(job => CanMoveToQueue(job) && !job.HighPriority);
        MenuNormal.IsEnabled = selection.Any(job => CanMoveToQueue(job) && job.HighPriority);
    }

    private void OpenFile_Click(object sender, RoutedEventArgs e) => OpenSelectedFile(chooseApplication: false);
    private void OpenWith_Click(object sender, RoutedEventArgs e) => OpenSelectedFile(chooseApplication: true);
    private void OpenSelectedFile(bool chooseApplication)
    {
        if (SingleSelection is { Status: "Tamamlandı" } job)
            DownloadFileActions.Open(this, job.FinalPath, chooseApplication);
    }

    private void Folder_Click(object sender, RoutedEventArgs e)
    {
        if (SingleSelection is { } job) DownloadFileActions.OpenFolder(this, job.Folder);
    }

    private void Remove_Click(object sender, RoutedEventArgs e) => RemoveSelected();

    private void RemoveSelected()
    {
        var removable = SelectedJobs.Where(Idle).ToArray();
        if (removable.Length == 0) return;
        var diskTargets = removable.Where(job => HasSavedFile(job) && HasRecordedDestination(job))
            .ToDictionary(job => job, job => job.FinalPath);
        var dialog = new DeleteDownloadWindow(removable, diskTargets.Count > 0) { Owner = this };
        if (dialog.ShowDialog() != true) return;

        foreach (var job in removable.Where(job => jobs.Contains(job) && Idle(job)))
        {
            if (job.Status == "Tamamlandı")
            {
                try
                {
                    DownloadStorage.RemoveArtifacts(job);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    DownloadStorage.Log(job, ex, "discard");
                    MessageBox.Show(this, T("Geçici indirme dosyaları silinemedi."), "Biyom");
                    continue;
                }
                if (dialog.IncludeFiles && diskTargets.TryGetValue(job, out var path))
                {
                    try
                    {
                        if (!string.Equals(path, job.FinalPath, StringComparison.OrdinalIgnoreCase) || !HasRecordedDestination(job))
                            throw new IOException(T("Dosyanın kayıt yolu değişti."));
                        File.Delete(path);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        DownloadStorage.Log(job, ex, "delete-file");
                        MessageBox.Show(this, $"“{job.FileName}” diskten silinemedi.\n{ex.Message}", "Dosya silinemedi");
                        continue;
                    }
                }
            }
            else
            {
                Discard(job);
                if (job.Status == "Hata")
                {
                    MessageBox.Show(this, job.Error, "Biyom");
                    continue;
                }
            }
            if (renewalTarget == job.Id) renewalTarget = null;
            if (progressWindows.TryGetValue(job.Id, out var progress)) progress.Close();
            if (completedWindows.TryGetValue(job.Id, out var completed)) completed.Close();
            jobs.Remove(job);
        }
        SaveState();
        UpdateView();
    }

    private static bool HasRecordedDestination(DownloadJob job)
    {
        if (!Path.IsPathFullyQualified(job.FinalPath) || !Path.IsPathFullyQualified(job.Folder)) return false;
        try
        {
            return string.Equals(Path.GetFullPath(job.FinalPath), Path.GetFullPath(Path.Combine(job.Folder, job.FileName)),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        { return false; }
    }

    private void Rename_Click(object sender, RoutedEventArgs e)
    {
        if (SingleSelection is not { } job || !CanRename(job)) return;
        var dialog = new RenameWindow(job.FileName) { Owner = this };
        if (dialog.ShowDialog() != true || !jobs.Contains(job) || !CanRename(job) || dialog.FileName == job.FileName) return;

        string oldName = job.FileName;
        string original = job.FinalPath;
        string destination = original;
        bool useServerName = job.UseServerName;
        try
        {
            if (job.Status == "Tamamlandı")
            {
                destination = Path.Combine(Path.GetDirectoryName(original)!, dialog.FileName);
                File.Move(original, destination);
            }
            job.FileName = dialog.FileName;
            job.FinalPath = destination;
            job.UseServerName = false;
            try { PersistJobList(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (destination != original) File.Move(destination, original);
                job.FileName = oldName;
                job.FinalPath = original;
                job.UseServerName = useServerName;
                throw;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            DownloadStorage.Log(job, ex, "rename");
            MessageBox.Show(this, ex.Message, T("Dosya adı değiştirilemedi"));
        }
        job.Refresh();
        UpdateView();
    }

    private void Redownload_Click(object sender, RoutedEventArgs e)
    {
        if (SingleSelection is not { } original || !CanRedownload(original)) return;
        bool needsNewSession = original.NeedsSession && original.Cookie.Length == 0;
        var job = new DownloadJob
        {
            DateAdded = DateTimeOffset.UtcNow,
            Url = original.Url, SourcePage = original.SourcePage, Folder = original.Folder, FileName = original.FileName,
            QueueName = original.QueueName, CategoryOverride = original.CategoryOverride, MediaOnly = original.MediaOnly, ImageOnly = original.ImageOnly,
            GeneralFile = original.GeneralFile, Cookie = original.Cookie, NeedsSession = original.NeedsSession, Referer = original.Referer,
            Youtube = original.Youtube, Container = original.Container, StreamMime = original.StreamMime, RecordingSeconds = original.RecordingSeconds,
            SubtitleFormat = original.SubtitleFormat, SubtitleBytes = original.SubtitleBytes, VideoHeight = original.VideoHeight,
            VideoId = original.VideoId, AudioId = original.AudioId, AudioBitrate = original.AudioBitrate,
            SelectedMediaTracks = original.SelectedMediaTracks, Music = original.Music,
            StreamKey = original.StreamKey, HlsVideoPlaylist = original.HlsVideoPlaylist, HlsAudioPlaylist = original.HlsAudioPlaylist,
            SpeedLimitKiB = original.SpeedLimitKiB, ConnectionLimit = original.ConnectionLimit,
            Status = needsNewSession ? "Bekletiliyor" : "Kuyrukta"
        };
        jobs.Add(job);
        try { PersistJobList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            jobs.Remove(job);
            DownloadStorage.Log(job, ex, "redownload");
            MessageBox.Show(this, "Yeni indirme listeye kaydedilemedi.", "Tekrar indir");
            return;
        }
        if (needsNewSession)
        {
            renewalTarget = job.Id;
            MessageBox.Show(this, T("Tarayıcıda yeni dosya bağlantısına sağ tıklayıp Biyom’a yenileme bağlantısı gönderin."), T("Oturumu yenile"));
        }
        Downloads.SelectedItem = job;
        UpdateView();
        Pump();
    }
}
