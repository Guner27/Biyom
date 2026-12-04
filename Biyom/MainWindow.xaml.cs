using Biyom.Bridge;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;

namespace Biyom;
public partial class MainWindow : Window
{
    private readonly ObservableCollection<DownloadJob> jobs = new();
    private readonly DownloadEngine engine = new();
    private readonly Dictionary<Guid, CancellationTokenSource> active = new();
    private readonly HashSet<Guid> cancelled = new();
    private readonly string statePath = Path.Combine(Protocol.DataDirectory, "downloads.json");
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly string preferencesPath = Path.Combine(Protocol.DataDirectory, "preferences.json");
    private DownloadPreferences preferences = new();
    private bool closing, ready, pumping, backgroundLaunch, bulkDialogOpen;
    private AddWindow? downloadDialog;
    private DownloadPreparation<PreparedYoutubeSource>? downloadPreparation;
    private Guid? renewalTarget;
    private readonly HashSet<Guid> renewing = new();
    private string? QueueSelected => QueueFilter.SelectedIndex > 0 ? QueueFilter.SelectedItem as string : null;
    private string filter = "Tüm indirmeler";
    private string? fileCategory;
    private string search = "";
    public MainWindow()
    {
        try { preferences = DownloadPreferences.Load(preferencesPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { DownloadStorage.Log(null, ex, "preferences-load"); }
        preferences.Language = Localization.Normalize(preferences.Language ?? Localization.InstalledLanguage());
        Localization.Use(preferences.Language);
        ((App)Application.Current).SetTheme(preferences.Theme);
        InitializeComponent();
        GuardSettingsInput(this);
        AppVersion.Text = WindowsUpdates.InstalledText;
        marqueeTimer.Tick += (_, _) => ScrollMarquee();
        var icons = (FileIconConverter)FindResource("FileIcon");
        foreach (string category in DownloadPreferences.Categories)
        {
            var label = new StackPanel { Orientation = Orientation.Horizontal };
            label.Children.Add(new Image { Source = icons.Icon(category), Width = 22, Height = 22, Margin = new Thickness(0, 0, 7, 0) });
            label.Children.Add(new TextBlock { Text = T(category), VerticalAlignment = VerticalAlignment.Center });
            var item = new ListBoxItem { Tag = category, Content = label };
            System.Windows.Automation.AutomationProperties.SetName(item, T(category));
            Categories.Items.Add(item);
        }
        engine.ConfigureLimits(preferences.Network);
        RefreshQueueFilter();
        Downloads.ItemsSource = jobs;
        CollectionViewSource.GetDefaultView(jobs).Filter = item => item is DownloadJob j &&
            (QueueSelected is null || j.QueueName == QueueSelected) &&
            (fileCategory is null || j.DisplayCategory == fileCategory) &&
            (search.Length == 0 || j.FileName.Contains(search, StringComparison.CurrentCultureIgnoreCase) ||
             T(j.DisplayCategory).Contains(search, StringComparison.CurrentCultureIgnoreCase) ||
             j.DisplayCategory.Contains(search, StringComparison.CurrentCultureIgnoreCase)) && (filter switch
        {
            "Devam edenler" => j.Status is "Kuyrukta" or "İndiriliyor" or "Bağlanıyor" or "Yeniden denenecek",
            "Tamamlananlar" => j.Status == "Tamamlandı",
            "Durdurulanlar" => j.Status is "Duraklatıldı" or "Hata" or "İptal edildi" or "Bekletiliyor",
            _ => true
        });
        LoadState();
        if (stateWritable)
        {
            foreach (var job in jobs.Where(job => job.Status == "Tamamlandı"))
                DownloadStorage.TryCleanupCompleted(job, listPersisted: true);
            DownloadStorage.CleanupOrphans(jobs, jobs.Select(job => job.Folder).Append(DefaultFolder), DateTime.UtcNow);
        }
        ready = true; UpdateView();
        timer.Tick += (_, _) => { ApplySchedules(); if (active.Count > 0) SaveState(); UpdateView(); };
        timer.Start();
        Closing += OnClosing;
        Loaded += (_, _) => { backgroundLaunch = false; UpdateTray(); ApplySchedules(); };
        Closed += (_, _) => { marqueeTimer.Stop(); if (tray is not null) { tray.Visible = false; tray.Dispose(); } trayIcon?.Dispose(); };
    }
    private void LoadState()
    {
        try
        {
            if (!File.Exists(statePath)) return;
            var saved = JsonSerializer.Deserialize<List<DownloadJob>>(File.ReadAllText(statePath)) ?? [];
            foreach (var j in saved)
            {
                if (j.IsBrowserImage ? j.Url is not ("blob:" or "data:") || j.BrowserImageLength > BrowserImage.MaxBytes :
                    !Uri.TryCreate(j.Url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) continue;
                if (!Path.IsPathFullyQualified(j.Folder)) continue;
                j.FileName = DownloadEngine.SafeName(j.FileName);
                DownloadStorage.UseExistingArtifacts(j);
                if (!preferences.Queues.Any(queue => queue.Name == j.QueueName))
                    j.QueueName = DownloadPreferences.DefaultQueue;
                if (j.Status is "Kuyrukta" or "Bağlanıyor" or "İndiriliyor" or "Yeniden denenecek" &&
                    preferences.Queues.Any(queue => queue.Name == j.QueueName && queue.Schedule is not null)) j.ResumeOnSchedule = true;
                if (j.Status is not ("Tamamlandı" or "İptal edildi" or "Bekletiliyor")) j.Status = "Duraklatıldı";
                if (!j.UsesMediaTool && j.Status is not ("Tamamlandı" or "İptal edildi"))
                {
                    try { j.Received = DownloadEngine.RestoreProgress(j); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    { DownloadStorage.Log(j, ex, "restore"); }
                }
                jobs.Add(j);
            }
        }
        catch (Exception ex) { MessageBox.Show(T("Önceki liste okunamadı. Liste dosyası korunuyor.") + "\n" + ex.Message, "Biyom"); stateWritable = false; }
    }
    private static string DefaultFolder
    {
        get
        {
            var configured = Environment.GetEnvironmentVariable("BIYOM_DOWNLOAD_HOME") ?? Environment.GetEnvironmentVariable("AKIS_DOWNLOAD_HOME");
            if (!string.IsNullOrWhiteSpace(configured)) return configured;
            var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            var previous = Path.Combine(downloads, "Akis");
            return Directory.Exists(previous) ? previous : Path.Combine(downloads, "Biyom");
        }
    }
    private bool stateWritable = true;
    private void SaveState() => TrySaveState();

    private bool TrySaveState()
    {
        if (!stateWritable) return false;
        try { PersistJobList(); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Footer.Text = T("İndirme listesi kaydedilemedi.");
            DownloadStorage.Log(null, ex, "list-save");
            return false;
        }
    }

    private void PersistJobList()
    {
        if (!stateWritable) throw new IOException("İndirme listesi kullanılamıyor.");
        Directory.CreateDirectory(Path.GetDirectoryName(statePath)!);
        var temporary = statePath + ".tmp";
        using (var file = File.Create(temporary))
        {
            JsonSerializer.Serialize(file, jobs);
            file.Flush(true);
        }
        File.Move(temporary, statePath, overwrite: true);
    }

    private async void Add_Click(object sender, RoutedEventArgs e) => await ShowAddDialogAsync(null, CancellationToken.None);

    private async Task<BridgeReply> ShowAddDialogAsync(BrowserRequest? request, CancellationToken token, string? imagePath = null)
    {
        if (!await WaitForSettingsAsync(token)) return new(false, "Aktarım iptal edildi.");
        if (downloadDialog is not null || bulkDialogOpen)
        {
            downloadDialog?.Activate();
            return new(false, "Biyom’da indirme ayarları penceresi zaten açık.");
        }
        DownloadPreparation<DownloadEngine.PrefetchedFile>? httpPreparation = null;
        try
        {
            bool youtube = request?.Action == "download-youtube";
            bool stream = request?.Action == "download-stream";
            bool subtitle = request?.Action == "download-subtitle";
            bool media = youtube || stream || subtitle || request?.Action == "download";
            bool browserImage = request?.Action == "offer-image";
            bool image = browserImage || request is { Action: "offer-file", Mime: "image/*" };
            int imageLength = browserImage ? request!.ImageLength : 0;
            string extension = browserImage ? DownloadEngine.BrowserImageExtension(request!.Mime) : "";
            string name = browserImage ? "görsel" + extension : media ? MediaName(request!, youtube || stream || subtitle) : request?.FileName ?? "";
            bool sourceAudio = youtube && YoutubeTools.IsSourceAudio(request!.Container);
            string format = sourceAudio ? $"{request!.Container.ToUpperInvariant()} · {T("Ses")}" : request is { AudioBitrate: > 0 } ? $"MP3 · {request.AudioBitrate} kbps" :
                request is { Container: "mka" } ? "MKA · Ses" : request is { Container: "srt" } ? "SRT · Altyazı" :
                youtube || stream ? $"{request!.Container.ToUpperInvariant()} · {(request.Height > 0 ? $"{request.Height}p" : "Kaynak kalitesi")}" : "";
            var dialog = new AddWindow(engine, preferences, DefaultFolder, QueueSelected ?? DownloadPreferences.DefaultQueue,
                request?.Url ?? "", name, media ? "" : request?.Cookie ?? "",
                requiredExtension: youtube || stream || subtitle ? "." + request!.Container : extension, formatDescription: format,
                image: image, sourcePage: request?.SourcePage ?? "", browserImageBytes: imageLength,
                allowLiveRecording: request is null, suggestedCategory: sourceAudio ? "Müzik" : null);
            downloadDialog = dialog;
            GuardSettingsInput(dialog);
            using var registration = token.Register(() => Dispatcher.BeginInvoke(() =>
            {
                if (dialog.IsVisible) dialog.Close();
            }));
            if (token.IsCancellationRequested) return new(false, "Aktarım iptal edildi.");
            var job = new DownloadJob
            {
                Url = request?.Url ?? "", FileName = name, QueueName = dialog.QueueName, GeneralFile = !media,
                SourcePage = Protocol.TryFileUri(request?.SourcePage, out _) ? request!.SourcePage : youtube ? request!.Url : "",
                Youtube = youtube, StreamMime = stream ? request!.Mime : "",
                SubtitleFormat = subtitle ? request!.Mime : "", SubtitleBytes = subtitle ? request!.SubtitleBytes : 0, VideoHeight = request?.Height ?? 0,
                AudioBitrate = request?.AudioBitrate ?? 0, Container = request?.Container ?? "mkv", Music = request?.Music,
                VideoId = request?.VideoId ?? "", AudioId = request?.AudioId ?? "", SelectedMediaTracks = request?.MediaTracks, StreamKey = request?.StreamKey ?? "",
                HlsVideoPlaylist = request?.HlsVideoPlaylist ?? "", HlsAudioPlaylist = request?.HlsAudioPlaylist ?? ""
            };
            var confirmation = dialog.ShowConfirmationAsync();
            if (!mediaMaintenance && (youtube || stream && !job.UsesNativeStream))
                downloadPreparation = YoutubePreparation.Begin(AppContext.BaseDirectory, job, request!.SourceEstimate);
            if (preferences.PrefetchHttpBeforeApproval && request is { Action: "offer-file", Cookie.Length: 0 } &&
                !image && Protocol.TryFileUri(job.Url, out _))
            {
                job.Status = "Kuyrukta";
                if (preferences.ReadyJobs(jobs.Where(entry => !renewing.Contains(entry.Id)).Append(job),
                        active.Keys, allowMedia: !mediaMaintenance).Contains(job))
                    httpPreparation = engine.BeginHttpPreparation(job);
            }
            if (!await confirmation || closing || token.IsCancellationRequested)
                return new(false, "Aktarım iptal edildi.");

            media |= dialog.RecordingSeconds > 0;
            job.DateAdded = DateTimeOffset.UtcNow;
            job.Url = dialog.Address;
            job.Folder = dialog.Destination;
            job.FileName = dialog.DownloadName;
            job.MediaOnly = media;
            job.ImageOnly = image;
            job.GeneralFile = !media;
            job.QueueName = dialog.QueueName;
            job.CategoryOverride = dialog.SelectedCategory;
            job.BrowserImageLength = imageLength;
            job.Total = browserImage ? imageLength : null;
            job.Status = dialog.StartNow ? "Kuyrukta" : "Bekletiliyor";
            job.UseServerName = !media && !browserImage && dialog.UseServerName;
            job.BrowserRequestId = request?.RequestId ?? "";
            job.Cookie = media ? "" : request?.Cookie ?? "";
            job.NeedsSession = !media && request?.Cookie.Length > 0;
            job.Referer = request?.Action == "download" && dialog.Address == request.Url ? request.Referer : "";
            job.RecordingSeconds = dialog.RecordingSeconds;
            try
            {
                if (browserImage)
                {
                    if (imagePath is null || new FileInfo(imagePath).Length != imageLength)
                        throw new IOException("Tarayıcı görseli eksik aktarıldı.");
                    DownloadStorage.PrepareArtifacts(job);
                    DownloadStorage.RequireSpace(DownloadStorage.ArtifactFolder(job), imageLength);
                    File.Move(imagePath, job.PartPath, overwrite: false);
                }
                jobs.Add(job);
                PersistJobList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                jobs.Remove(job);
                if (browserImage) Discard(job);
                DownloadStorage.Log(job, ex, "list-save");
                var message = T("İndirme kaydedilemedi.");
                if (request is null) MessageBox.Show(this, message, "Biyom");
                return new(false, message);
            }
            if (dialog.RememberCategoryFolder)
            {
                preferences.RememberFolder(job.DisplayCategory, job.Folder);
                SavePreferences();
            }
            if (dialog.StartNow)
            {
                job.YoutubePreparation = downloadPreparation;
                downloadPreparation = null;
                job.HttpPreparation = httpPreparation;
                httpPreparation = null;
            }
            Downloads.SelectedItem = job;
            UpdateView();
            if (dialog.StartNow && preferences.OpenProgressOnStart) ShowProgress(job, activate: true);
            Pump();
            if (!active.ContainsKey(job.Id)) ReleaseHttpPreparation(job);
            return new(true, "İndirme Biyom’a eklendi.", job.Id.ToString());
        }
        finally
        {
            httpPreparation?.Dispose();
            downloadPreparation?.Dispose();
            downloadPreparation = null;
            downloadDialog = null;
        }
    }

    public async Task<BridgeReply> AcceptBrowserRequest(BrowserRequest request, CancellationToken token, string? imagePath = null)
    {
        if (closing || token.IsCancellationRequested) return new(false, "Biyom kapanıyor. Yeniden deneyin.");
        Protocol.Validate(request);
        if (request.Action == "ping") return new(true, "Biyom hazır.");
        if (request.Action == "show") { BringToFront(); return new(true, "Biyom açıldı."); }
        if (request.Action == "refresh-file")
        {
            var target = jobs.FirstOrDefault(job => job.Id == renewalTarget);
            if (!CanRenew(target)) return new(false, "Biyom'ta bağlantısı yenilenecek indirmeyi seçin.");
            return await RenewAsync(target!, request.Url, request.Cookie, token, request.SourcePage);
        }
        if (request.Action == "download" && renewalTarget is Guid targetId &&
            jobs.FirstOrDefault(job => job.Id == targetId) is { } mediaTarget && CanRenew(mediaTarget) &&
            DownloadEngine.SameResourcePath(mediaTarget.Url, request.Url))
            return await RenewAsync(mediaTarget, request.Url, request.Cookie, token, request.SourcePage, request.Referer);
        var existing = jobs.FirstOrDefault(job => job.BrowserRequestId == request.RequestId);
        if (existing != null) return new(true, "İstek daha önce alındı.", existing.Id.ToString());
        if (request.Action == "offer-batch")
        {
            if (!await WaitForSettingsAsync(token)) return new(false, "Toplu ekleme iptal edildi.");
            return ShowBulkDialog(request.Links!, request.SourcePage, request.RequestId, token);
        }
        return await ShowAddDialogAsync(request, token, imagePath);
    }

    private static string MediaName(BrowserRequest request, bool converted)
    {
        string title = string.IsNullOrWhiteSpace(request.Title)
            ? YoutubeTools.IsMusicPage(request.Url) ? "müzik" : "video" : request.Title;
        if (converted) return DownloadEngine.SafeName(title + "." + request.Container);
        var uri = new Uri(request.Url);
        string name = DownloadEngine.SafeName(Uri.UnescapeDataString(uri.AbsolutePath));
        string extension = request.Mime switch { "video/x-matroska" => ".mkv", "video/webm" => ".webm", "video/ogg" => ".ogv", _ => ".mp4" };
        if (!new[] { ".mp4", ".m4v", ".webm", ".ogv", ".ogg", ".mov", ".mkv" }.Contains(Path.GetExtension(name).ToLowerInvariant()))
            name = DownloadEngine.SafeName(title + extension);
        return name;
    }
    private void Pump()
    {
        if (closing || pumping) return;
        pumping = true;
        try
        {
            while (preferences.ReadyJobs(jobs.Where(job => !renewing.Contains(job.Id)), active.Keys, allowMedia: !mediaMaintenance)
                .FirstOrDefault() is { } job)
            {
                if (job.NeedsSession && job.Cookie.Length == 0)
                {
                    job.Status = "Hata";
                    job.Error = "Oturumu yenilemek için Biyom'ta tarayıcıdan yeni bağlantı bekleme seçeneğini kullanın.";
                    job.Refresh();
                    SaveState();
                    continue;
                }
                var cts = new CancellationTokenSource();
                active[job.Id] = cts;
                job.Status = "Bağlanıyor";
                job.Refresh();
                if (preferences.OpenProgressOnStart && IsVisible && progressWindows.Count == 0)
                    ShowProgress(job, activate: false);
                _ = RunJob(job, cts);
            }
        }
        finally { pumping = false; }
    }
    private async Task RunJob(DownloadJob j, CancellationTokenSource cts)
    {
        j.ResumeSupported = j.IsLiveRecording || j.SubtitleFormat.Length > 0 ? false : null;
        var speedTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TransferRate.SampleInterval };
        speedTimer.Tick += (_, _) => j.RefreshSpeedEstimate();
        speedTimer.Start();
        try
        {
            if (j.IsLiveRecording) await engine.RunLiveRecordingAsync(j, AppContext.BaseDirectory, cts.Token, SaveState);
            else if (j.UsesNativeStream)
            {
                try { await engine.RunStreamAsync(j, AppContext.BaseDirectory, cts.Token, SaveState); }
                catch (NotSupportedException) when (j.StreamKey.Length == 0 && j.HlsVideoPlaylist.Length > 0)
                {
                    var request = new BrowserRequest("download-stream", j.Url, Mime:j.StreamMime, Height:j.VideoHeight,
                        Container:j.Container, SourcePage:j.SourcePage, HlsVideoPlaylist:j.HlsVideoPlaylist, HlsAudioPlaylist:j.HlsAudioPlaylist);
                    var resolved = await YoutubeTools.ResolveHlsSelectionAsync(AppContext.BaseDirectory, request, cts.Token);
                    (j.VideoId, j.AudioId, j.HlsVideoPlaylist, j.HlsAudioPlaylist) = (resolved.VideoId, resolved.AudioId, "", "");
                    await YoutubeDownload.RunAsync(j, cts.Token, SaveState);
                }
            }
            else if (j.SubtitleFormat.Length > 0) await engine.RunPageSubtitleAsync(j, AppContext.BaseDirectory, cts.Token, SaveState);
            else if (j.UsesMediaTool) await YoutubeDownload.RunAsync(j, cts.Token, SaveState);
            else await engine.RunAsync(j, cts.Token, SaveState);
        }
        catch (OperationCanceledException ex)
        {
            j.Status = cts.IsCancellationRequested ? "Duraklatıldı" : "Hata";
            if (!cts.IsCancellationRequested)
            {
                j.Error = T("Sunucu 45 saniye boyunca yanıt vermedi. Devam Et ile yeniden deneyin.");
                DownloadStorage.Log(j, ex, "timeout");
            }
        }
        catch (Exception ex)
        {
            j.Status = "Hata";
            j.Error = (ex as System.Net.Http.HttpRequestException)?.StatusCode switch
            {
                System.Net.HttpStatusCode.Forbidden => T("Sunucu isteği reddetti (HTTP 403). Videoyu tarayıcıda yeniden açıp tekrar deneyin."),
                System.Net.HttpStatusCode.Unauthorized => T("Sunucu oturum doğrulaması istedi (HTTP 401)."),
                System.Net.HttpStatusCode.NotFound when j.MediaOnly => T("Medya adresi bulunamadı (HTTP 404). Videoyu tarayıcıda yeniden açıp tekrar seçin."),
                System.Net.HttpStatusCode.Gone => T("Bağlantı artık geçerli değil (HTTP 410). Görevin menüsünden Bağlantıyı yenile seçeneğini kullanın."),
                _ => ex.Message
            };
            DownloadStorage.Log(j, ex, j.UsesMediaTool ? "media" : "http");
        }
        finally
        {
            speedTimer.Stop();
            active.Remove(j.Id); cts.Dispose();
            engine.ForgetLimits(j);
            if (j.Status == "Tamamlandı") { j.Cookie = ""; j.Referer = ""; }
            if (cancelled.Remove(j.Id)) Discard(j);
            if (j.Status != "Duraklatıldı") j.ResumeOnSchedule = false;
            j.TransferStage = ""; j.IsProcessing = false; j.ProcessingPercent = null; j.StopSpeedMeasurement();
            j.Refresh();
            if (TrySaveState() && j.Status == "Tamamlandı") DownloadStorage.TryCleanupCompleted(j, listPersisted: true);
            UpdateView();
            CompleteProgress(j);
            NotifyFinished(j);
            Pump();
        }
    }
    private DownloadJob? Selected => Downloads.SelectedItem as DownloadJob;
    private DownloadJob[] SelectedJobs => Downloads.SelectedItems.OfType<DownloadJob>().ToArray();
    private void Resume_Click(object sender, RoutedEventArgs e) => ResumeJobs(SelectedJobs);

    private void ResumeJobs(IEnumerable<DownloadJob> selection)
    {
        foreach (var job in selection.Where(CanResume))
        {
            job.ResumeOnSchedule = false;
            job.Status = "Kuyrukta";
            job.Error = "";
            job.Refresh();
        }
        SaveState();
        Pump();
        UpdateView();
    }

    private void Pause_Click(object sender, RoutedEventArgs e) => PauseJobs(SelectedJobs);

    private void PauseJobs(IEnumerable<DownloadJob> selection)
    {
        foreach (var job in selection.Where(CanPause))
        {
            job.ResumeOnSchedule = false;
            PauseJob(job);
        }
        SaveState();
        UpdateView();
    }

    private void PauseJob(DownloadJob job)
    {
        if (active.TryGetValue(job.Id, out var cts))
        {
            job.Status = "Duraklatılıyor";
            cts.Cancel();
        }
        else if (job.Status == "Kuyrukta")
        {
            ReleasePreparation(job);
            job.Status = "Duraklatıldı";
        }
        job.Refresh();
    }
    private void Cancel_Click(object sender, RoutedEventArgs e) => CancelJobs(SelectedJobs);

    private void CancelJobs(IEnumerable<DownloadJob> selection)
    {
        foreach (var job in selection.Where(CanCancel))
        {
            if (active.TryGetValue(job.Id, out var cts))
            {
                cancelled.Add(job.Id);
                job.Status = "İptal ediliyor";
                cts.Cancel();
            }
            else
            {
                Discard(job);
                if (job.Status == "İptal edildi") CloseProgress(job);
            }
            job.Refresh();
        }
        SaveState();
        UpdateView();
    }
    private static void ReleasePreparation(DownloadJob job)
    {
        job.YoutubePreparation?.Dispose();
        job.YoutubePreparation = null;
        ReleaseHttpPreparation(job);
    }

    private static void ReleaseHttpPreparation(DownloadJob job)
    {
        job.HttpPreparation?.Dispose();
        job.HttpPreparation = null;
    }

    private static void Discard(DownloadJob j)
    {
        ReleasePreparation(j);
        j.ResumeOnSchedule = false;
        try
        {
            DownloadStorage.RemoveArtifacts(j);
            j.UsesLegacyArtifacts = false;
            j.ArtifactBrand = "biyom";
            j.Parts = [];
            j.MediaTracks = [];
            j.MediaPartLanes = [];
            j.Received = 0;
            j.Status = "İptal edildi";
            j.ETag = null;
            j.Cookie = "";
            j.Error = "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            j.Status = "Hata";
            j.Error = T("Geçici indirme dosyaları silinemedi.");
            DownloadStorage.Log(j, ex, "discard");
        }
    }
    private void Category_Changed(object sender, SelectionChangedEventArgs e)
    {
        string? tag = (Categories.SelectedItem as ListBoxItem)?.Tag as string;
        fileCategory = tag is not null && DownloadPreferences.Categories.Contains(tag) ? tag : null;
        filter = tag ?? "Tüm indirmeler";
        if (ready) UpdateView();
    }
    private void Search_Changed(object sender, TextChangedEventArgs e)
    {
        search = SearchBox.Text.Trim();
        if (ready) UpdateView();
    }

    private void DownloadRow_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && sender is DataGridRow { Item: DownloadJob job })
            ShowProgress(job, activate: true);
    }
    private void Downloads_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (ready && !updatingSelection) Details(); }
    private void Details()
    {
        int count = Downloads.SelectedItems.Count;
        DetailName.Text = count > 1 ? F("{0} indirme seçildi", count) : Selected?.FileName ?? T("Bir indirme seçin");
        DetailUrl.Text = count > 1 ? "" : Selected is { } j ? $"{j.ReceivedText} / {T(j.SizeText)}   •   {j.Url}" : T("Başlamak için Bağlantı Ekle düğmesini kullanın.");
        DetailMessage.Text = count > 1 ? "" : Selected is { } selected && selected.Id == renewalTarget
            ? T("Tarayıcıda yeni dosya bağlantısını gönderin veya video panelinde aynı kaynağı yeniden seçin.")
            : T(Selected?.Error ?? "");
        RefreshSelectionActions();
    }
    private void UpdateView()
    {
        if (!ready) return;
        if (!draggingSelection)
        {
            var selection = SelectedJobs;
            updatingSelection = true;
            try
            {
                CollectionViewSource.GetDefaultView(jobs).Refresh();
                foreach (var job in selection)
                    if (Downloads.Items.Contains(job) && !Downloads.SelectedItems.Contains(job)) Downloads.SelectedItems.Add(job);
            }
            finally { updatingSelection = false; }
        }
        LimitLabel.Text = F("HTTP / HTTPS  •  En fazla {0} indirme", preferences.Limit);
        ViewTitle.Text = T(filter);
        CountLabel.Text = F("{0} dosya", Downloads.Items.Count);
        Footer.Text = F("{0} etkin  •  {1} kuyrukta  •  {2} tamamlandı", active.Count,
            jobs.Count(j => j.Status is "Kuyrukta" or "Bekletiliyor"), jobs.Count(j => j.Status == "Tamamlandı"));
        Details();
    }
    private bool canClose;
    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (canClose) return;
        e.Cancel = true;
        if (closing) return;
        if (preferences.KeepInTray && !exitRequested && !Environment.GetCommandLineArgs().Contains("--preview"))
        {
            Hide();
            return;
        }
        closing = true; IsEnabled = false; timer.Stop();
        downloadDialog?.Close();
        foreach (var job in jobs) ReleasePreparation(job);
        foreach (var job in jobs.Where(j => active.ContainsKey(j.Id) && j.Status is "Bağlanıyor" or "İndiriliyor" or "Yeniden denenecek"))
            if (preferences.Queues.Any(q => q.Name == job.QueueName && q.Schedule is not null)) job.ResumeOnSchedule = true;
        foreach (var cts in active.Values.ToArray()) cts.Cancel();
        await Task.Yield();
        while (active.Count > 0) await Task.Delay(50);
        SaveState(); engine.Dispose(); canClose = true; Close();
    }
}









