using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Biyom;

public partial class ProgressWindow : Window
{
    private readonly DownloadJob job;
    private readonly Func<bool> isActive;
    private readonly Action resume, pause, cancel;
    private readonly Action<bool> showCompletionChanged;
    private DownloadPart[] snapshot = [];
    private MediaTrackProgress[] mediaSnapshot = [];
    private string lastStatus = "";

    internal ProgressWindow(DownloadJob job, Func<bool> isActive, Action resume, Action pause, Action cancel,
        bool showCompletion, Action<bool> showCompletionChanged)
    {
        this.job = job;
        this.isActive = isActive;
        this.resume = resume;
        this.pause = pause;
        this.cancel = cancel;
        this.showCompletionChanged = showCompletionChanged;
        InitializeComponent();
        SetCompletionPreference(showCompletion);
        ShowCompletionBox.Checked += ShowCompletion_Changed;
        ShowCompletionBox.Unchecked += ShowCompletion_Changed;
        AutomationProperties.SetAutomationId(PauseButton, $"PauseDownload-{job.Id:N}");
        AutomationProperties.SetAutomationId(ResumeButton, $"ResumeDownload-{job.Id:N}");
        AutomationProperties.SetAutomationId(CancelButton, $"CancelTransfer-{job.Id:N}");
        DataContext = job;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        timer.Tick += (_, _) => Update();
        Loaded += (_, _) => { Update(); timer.Start(); };
        Closed += (_, _) => timer.Stop();
    }

    internal void SetCompletionPreference(bool show) => ShowCompletionBox.IsChecked = show;

    private void Update()
    {
        Title = "Biyom · " + job.FileName;
        bool running = isActive();
        bool canResume = !running && job.Status is "Duraklatıldı" or "Bekletiliyor" or "Hata" or "İptal edildi";
        PauseButton.Visibility = canResume || (job.IsLiveRecording && running) ? Visibility.Collapsed : Visibility.Visible;
        ResumeButton.Visibility = canResume ? Visibility.Visible : Visibility.Collapsed;
        PauseButton.IsEnabled = job.Status is not ("Duraklatılıyor" or "İptal ediliyor") && (running || job.Status == "Kuyrukta");
        ResumeButton.IsEnabled = canResume;
        CancelButton.IsEnabled = job.Status is not ("Tamamlandı" or "İptal edildi" or "İptal ediliyor");
        if (job.UsesMediaTool) UpdateMediaRows();
        else UpdateHttpRows();
        if (Details.Visibility == Visibility.Visible) UpdatePartMap(running);
        if (DeveloperDetails.Visibility == Visibility.Visible) UpdateDeveloperDetails();
        lastStatus = job.Status;
    }

    private void UpdatePartMap(bool running)
    {
        TransferPartLane[] lanes = job.UsesMediaTool ? job.MediaPartLanes :
            job.Parts.Length > 0 ? [new("", job.Parts)] : [];
        PartMapPanel.Visibility = lanes.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (PartMapLanes.Children.Count != lanes.Length)
        {
            PartMapLanes.Children.Clear();
            foreach (var lane in lanes)
            {
                var row = new StackPanel { Margin = new Thickness(0, 5, 0, 0) };
                var title = new TextBlock { FontSize = 11, Margin = new Thickness(0, 0, 0, 3) };
                title.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                row.Children.Add(title);
                row.Children.Add(new PartMapBar());
                PartMapLanes.Children.Add(row);
            }
        }
        bool transferring = running && job.Status == "İndiriliyor" && !job.IsProcessing;
        for (int index = 0; index < lanes.Length; index++)
        {
            var row = (StackPanel)PartMapLanes.Children[index];
            var title = (TextBlock)row.Children[0];
            var bar = (PartMapBar)row.Children[1];
            title.Visibility = lanes[index].Label.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            title.Text = T(lanes[index].Label);
            AutomationProperties.SetName(bar, title.Text.Length > 0 ? title.Text : T("Parça haritası"));
            bar.Update(lanes[index].Parts, transferring);
        }
    }

    private void UpdateHttpRows()
    {
        var parts = job.Parts.ToArray();
        if (lastStatus == job.Status && snapshot.SequenceEqual(parts)) return;
        snapshot = parts;
        bool stopped = job.Status is "Duraklatıldı" or "Hata";
        PartSummary.Text = parts.Length == 0 && !job.IsBrowserImage ? T("Parçalı indirmelerde disk blokları burada görünür.") : "";
        PartSummary.Visibility = PartSummary.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        var rows = parts.Select((part, index) =>
        {
            bool interrupted = stopped && part.Status is "İndiriliyor" or "Bağlanıyor";
            return new PartRow(F("Parça {0:N0}", index + 1), part.RangeText, interrupted ? part with { Received = 0 } : part,
                interrupted ? "Durduruldu" : part.Status);
        });
        PartRows.ItemsSource = rows.OrderBy(row => row.Status is "İndiriliyor" or "Bağlanıyor" ? 0 :
            row.Status == "Hazır" ? 2 : 1).ToArray();
        PartTable.Visibility = parts.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateMediaRows()
    {
        var tracks = job.MediaTracks;
        if (lastStatus == job.Status && mediaSnapshot.SequenceEqual(tracks)) return;
        mediaSnapshot = tracks;
        bool stopped = job.Status is "Duraklatıldı" or "Hata";
        PartSummary.Text = tracks.Length == 0 ? T("Ses ve görüntü ilerlemesi veri geldikçe burada görünür.") : T("Medya akışları");
        PartRows.ItemsSource = tracks.Select(track => new PartRow(T(track.Label),
            track.FragmentCount > 0 ? F("Bölüm {0:N0} / {1:N0}", track.FragmentIndex, track.FragmentCount) : T(track.Label),
            FormatBytes(track.Received, track.Total),
            track.Finished ? "Hazır" : stopped ? "Durduruldu" : track.FragmentCount > 0
                ? F("{0:N0} / {1:N0} bölüm", track.FragmentIndex, track.FragmentCount) : "İndiriliyor",
            track.Percent, !stopped && track.Total is not > 0 && track.FragmentCount <= 0 && !track.Finished)).ToArray();
        PartTable.Visibility = tracks.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private static string FormatBytes(long received, long? total) => total is > 0
        ? $"{DownloadJob.Format(received)} / {DownloadJob.Format(total.Value)}" : DownloadJob.Format(received);

    private sealed record PartRow(string Label, string Detail, string Bytes, string Status, double Percent, bool IsIndeterminate = false)
    {
        public PartRow(string label, string detail, DownloadPart part, string status)
            : this(label, detail, part.BytesText, status, part.Percent) { }
    }

    private void Details_Click(object sender, RoutedEventArgs e)
    {
        bool show = Details.Visibility != Visibility.Visible;
        Details.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        DetailsButton.Content = show ? T("Ayrıntıları Gizle") : T("Ayrıntıları Göster");
        if (show) UpdatePartMap(isActive());
    }

    private void UpdateDeveloperDetails()
    {
        bool tracksHttp = !job.UsesMediaTool && !job.IsBrowserImage;
        ActiveHttpConnections.Text = tracksHttp ? F("{0:N0}", job.ActiveHttpRequests) : "—";
        HttpRequestCount.Text = tracksHttp ? F("{0:N0}", job.HttpRequestsSent) : "—";
        DiskBlockCount.Text = tracksHttp && snapshot.Length > 0
            ? F("{0:N0} / {1:N0} hazır", snapshot.Count(part => part.Status == "Hazır"), snapshot.Length)
            : "—";
        TransferProvider.Text = job.TransferEngine.Length > 0 ? job.TransferEngine : "—";
    }

    private void DeveloperDetails_Click(object sender, RoutedEventArgs e)
    {
        bool show = DeveloperDetails.Visibility != Visibility.Visible;
        DeveloperDetails.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show) UpdateDeveloperDetails();
    }

    private void ShowCompletion_Changed(object sender, RoutedEventArgs e) => showCompletionChanged(ShowCompletionBox.IsChecked == true);
    private void Pause_Click(object sender, RoutedEventArgs e) { pause(); Update(); }
    private void Resume_Click(object sender, RoutedEventArgs e) { resume(); Update(); }
    private void Cancel_Click(object sender, RoutedEventArgs e) { cancel(); if (IsVisible) Update(); }
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }
    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        Close();
    }
}
