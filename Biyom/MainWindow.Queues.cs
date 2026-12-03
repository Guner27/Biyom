using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace Biyom;

public partial class MainWindow
{
    private void BringToFront()
    {
        if (settingsWindow is { IsVisible: true }) { QueueSettingsAttention(); return; }
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Show();
        Activate();
    }

    private void SavePreferences()
    {
        foreach (var progress in progressWindows.Values) progress.SetCompletionPreference(preferences.ShowDownloadCompletion);
        try { preferences.Save(preferencesPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            DownloadStorage.Log(null, ex, "preferences-save");
            MessageBox.Show(this, T("İndirme tercihleri bu oturum için değişti. Ayarlar diske kaydedilemedi."), "Biyom");
        }
    }

    private void RefreshQueueFilter(string? name = null)
    {
        name ??= QueueSelected;
        QueueFilter.ItemsSource = new[] { T("Tüm kuyruklar") }.Concat(preferences.Queues.Select(queue => queue.Name)).ToList();
        QueueFilter.SelectedItem = name;
        if (QueueFilter.SelectedIndex < 0) QueueFilter.SelectedIndex = 0;
    }

    private void QueueFilter_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (ready) UpdateView();
    }

    private void NetworkSettings_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new NetworkWindow(preferences.Network) { Owner = sender as Window ?? this };
        if (dialog.ShowDialog() != true) return;
        preferences.Network = dialog.Settings;
        engine.ConfigureLimits(preferences.Network);
        SavePreferences();
    }

    private void FileNetworkSettings_Click(object sender, RoutedEventArgs e)
    {
        if (SingleSelection is not { Status: not "Tamamlandı" } job) return;
        if (job.UsesMediaTool)
        {
            MessageBox.Show(this, T("Bu sınırlar Biyom'un HTTP/HTTPS dosya motoruna uygulanır."), "Biyom");
            return;
        }
        var dialog = new NetworkWindow(preferences.Network, job) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        job.ConnectionLimit = dialog.FileConnections;
        job.SpeedLimitKiB = dialog.FileSpeed;
        engine.FileLimitsChanged();
        SaveState();
    }
    private void QueueSettings_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new QueueWindow(preferences, QueueSelected ?? DownloadPreferences.DefaultQueue) { Owner = sender as Window ?? this };
        if (dialog.ShowDialog() != true) return;
        preferences.Limit = dialog.Global;
        int index = preferences.Queues.FindIndex(queue => queue.Name.Equals(dialog.NameOfQueue, StringComparison.OrdinalIgnoreCase));
        if (index < 0) preferences.Queues.Add(new(dialog.NameOfQueue, dialog.Limit, Schedule: dialog.Schedule, NotifyFinished: dialog.NotifyFinished));
        else preferences.Queues[index] = preferences.Queues[index] with
            { Limit = dialog.Limit, Schedule = dialog.Schedule, NotifyFinished = dialog.NotifyFinished };
        SavePreferences();
        RefreshQueueFilter();
        ApplySchedules();
        Pump();
        UpdateView();
    }

    private void StartQueue_Click(object sender, RoutedEventArgs e) => SetQueuesStopped(stopped: false);
    private void StopQueue_Click(object sender, RoutedEventArgs e) => SetQueuesStopped(stopped: true);

    private void SetQueuesStopped(bool stopped)
    {
        string? name = QueueSelected;
        var affected = preferences.Queues.Where(queue => name is null || name == queue.Name).Select(queue => queue.Name).ToHashSet();
        for (int i = 0; i < preferences.Queues.Count; i++)
        {
            if (affected.Contains(preferences.Queues[i].Name))
                preferences.Queues[i] = preferences.Queues[i] with { Stopped = stopped };
        }
        foreach (var job in jobs.Where(job => affected.Contains(job.QueueName)))
        {
            if (stopped && active.ContainsKey(job.Id) && CanPause(job)) PauseJob(job);
            if (!stopped && job.Status is "Bekletiliyor" or "Duraklatıldı" && Idle(job))
            { job.ResumeOnSchedule = false; job.Status = "Kuyrukta"; job.Error = ""; job.Refresh(); }
        }
        SavePreferences();
        SaveState();
        Pump();
        UpdateView();
    }

    private void MoveToQueue_Click(object sender, RoutedEventArgs e)
    {
        var chosen = SelectedJobs.Where(CanMoveToQueue).ToArray();
        if (chosen.Length == 0) return;
        var panel = new StackPanel { Margin = new Thickness(20) };
        var picker = new ComboBox { ItemsSource = preferences.Queues, DisplayMemberPath = "Name", SelectedValuePath = "Name",
            SelectedValue = chosen[0].QueueName, Margin = new Thickness(0, 8, 0, 15) };
        var button = new Button { Content = T("Taşı"), IsDefault = true, HorizontalAlignment = HorizontalAlignment.Right };
        panel.Children.Add(new TextBlock { Text = "Hedef kuyruk" });
        panel.Children.Add(picker);
        panel.Children.Add(button);
        var dialog = new Window { Title = T("Kuyruğa taşı"), Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 350, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, Content = panel };
        button.Click += (_, _) => { if (picker.SelectedValue is string) dialog.DialogResult = true; };
        if (dialog.ShowDialog() != true || picker.SelectedValue is not string name) return;
        foreach (var job in chosen.Where(CanMoveToQueue)) { job.QueueName = name; job.Refresh(); }
        SaveState();
        Pump();
        UpdateView();
    }

    private void MoveEarlier_Click(object sender, RoutedEventArgs e) => MoveSelected(earlier: true);
    private void MoveLater_Click(object sender, RoutedEventArgs e) => MoveSelected(earlier: false);

    private void MoveSelected(bool earlier)
    {
        if (SingleSelection is not { } job || QueueNeighbor(job, earlier) is not { } neighbor) return;
        jobs.Move(jobs.IndexOf(job), jobs.IndexOf(neighbor));
        CollectionViewSource.GetDefaultView(jobs).SortDescriptions.Clear();
        Downloads.SelectedItem = job;
        SaveState();
        UpdateView();
    }

    private DownloadJob? QueueNeighbor(DownloadJob job, bool earlier)
    {
        if (!CanMoveToQueue(job)) return null;
        int step = earlier ? -1 : 1;
        for (int index = jobs.IndexOf(job) + step; index >= 0 && index < jobs.Count; index += step)
            if (jobs[index].QueueName == job.QueueName && jobs[index].Status != "Tamamlandı") return jobs[index];
        return null;
    }

    private void HighPriority_Click(object sender, RoutedEventArgs e) => SetPriority(high: true);
    private void NormalPriority_Click(object sender, RoutedEventArgs e) => SetPriority(high: false);

    private void SetPriority(bool high)
    {
        foreach (var job in SelectedJobs.Where(CanMoveToQueue)) { job.HighPriority = high; job.Refresh(); }
        SaveState();
        Pump();
        UpdateView();
    }

    private bool CanRenew(DownloadJob? job) => job is { UsesMediaTool: false, IsBrowserImage: false } && Idle(job) &&
        job.Status is "Duraklatıldı" or "Hata" or "Bekletiliyor" or "İptal edildi";

    private void OpenSource_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } job || !Biyom.Bridge.Protocol.TryFileUri(job.SourcePage, out var page))
        {
            MessageBox.Show(this, T("Bu kaydın tarayıcı kaynak sayfası yok."), "Biyom");
            return;
        }
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(page!.AbsoluteUri) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception ex)
        { DownloadStorage.Log(job, ex, "open-source"); MessageBox.Show(this, T("Kaynak sayfa açılamadı."), "Biyom"); }
    }
    private void ArmRenew_Click(object sender, RoutedEventArgs e)
    {
        if (!CanRenew(Selected))
        {
            MessageBox.Show(this, T("Bağlantıyı yenilemek için önce indirmeyi duraklatın."), "Biyom");
            return;
        }
        renewalTarget = Selected!.Id;
        UpdateView();
    }

    private async void Renew_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } job || !CanRenew(job))
        {
            MessageBox.Show(this, T("Bağlantıyı yenilemek için önce indirmeyi duraklatın."), "Biyom");
            return;
        }
        var dialog = new AddWindow(engine, preferences, DefaultFolder, job.QueueName, replacement: true) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var result = await RenewAsync(job, dialog.Address, "", timeout.Token);
        if (!result.Ok && !closing) MessageBox.Show(this, result.Message, T("Bağlantıyı yenile"));
    }

    private async Task<Biyom.Bridge.BridgeReply> RenewAsync(DownloadJob job, string url, string cookie, CancellationToken token,
        string? sourcePage = null, string referer = "")
    {
        if (!CanRenew(job)) return new(false, "Bağlantısı yenilenecek indirmeyi duraklatın.");
        renewing.Add(job.Id);
        try
        {
            var replacement = await engine.InspectReplacementAsync(job, url, cookie, token, referer);
            if (closing || token.IsCancellationRequested) return new(false, "Bağlantı yenileme iptal edildi.");
            BringToFront();
            if (!replacement.CanPreserve &&
                MessageBox.Show(this, T("Yeni adresin aynı dosyayı verdiği doğrulanamadı. Kaydedilmiş parçalar silinsin ve indirme yeni adresle baştan başlasın mı?"),
                    T("Bağlantıyı yenile"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                return new(false, "Mevcut bağlantı ve parçalar korundu.");
            token.ThrowIfCancellationRequested();
            DownloadEngine.ApplyReplacement(job, replacement);
            if (Biyom.Bridge.Protocol.TryFileUri(sourcePage, out _)) job.SourcePage = sourcePage!;
            renewalTarget = null;
            SaveState();
            UpdateView();
            return new(true, replacement.PreservesProgress ? "Bağlantı yenilendi. Mevcut ilerleme korundu. Devam Et ile başlayın." :
                "Bağlantı yenilendi. Devam Et ile başlayın.", job.Id.ToString());
        }
        catch (OperationCanceledException) { return new(false, "Yeni adresin kontrolü zaman aşımına uğradı veya iptal edildi."); }
        catch (Exception ex) when (ex is IOException or HttpRequestException or UnauthorizedAccessException)
        {
            DownloadStorage.Log(job, ex, "refresh-url");
            return new(false, "Yeni adres doğrulanamadı. Geçerli dosya bağlantısını veya tarayıcı oturumunu kontrol edin.");
        }
        finally { renewing.Remove(job.Id); Pump(); UpdateView(); }
    }
}


