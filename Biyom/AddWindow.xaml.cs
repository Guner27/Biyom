using Biyom.Bridge;
using Microsoft.Win32;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Biyom;

public partial class AddWindow : Window
{
    private readonly DownloadEngine engine;
    private readonly DownloadPreferences preferences;
    private readonly string defaultFolder;
    private readonly string cookie;
    private readonly bool replacement;
    private readonly string requiredExtension;
    private readonly string formatDescription;
    private readonly bool image;
    private readonly string? suggestedCategory;
    private readonly bool browserImage;
    private readonly bool allowLiveRecording;
    private readonly string sourcePage;
    private CancellationTokenSource? lookup;
    private bool ready, settingFields, nameEdited, categoryEdited, folderEdited, confirmed;

    public string Address => UrlBox.Text.Trim();
    public string Destination => FolderBox.Text.Trim();
    public string DownloadName
    {
        get
        {
            string safe = DownloadEngine.SafeName(NameBox.Text);
            string extension = IsLiveRecording ? ".mkv" : requiredExtension;
            return extension.Length == 0 || safe.EndsWith(extension, StringComparison.OrdinalIgnoreCase)
                ? safe : DownloadEngine.SafeName(Path.GetFileNameWithoutExtension(safe) + extension);
        }
    }
    public string? SelectedCategory => categoryEdited ? CategoryBox.SelectedItem as string : suggestedCategory;
    public bool RememberCategoryFolder => RememberFolderBox.IsChecked == true;
    public string QueueName { get; }
    public bool StartNow { get; private set; }
    public bool UseServerName => !nameEdited;
    internal int RecordingSeconds { get; private set; }
    private bool IsLiveRecording => LiveOptions.Visibility == Visibility.Visible;

    internal AddWindow(DownloadEngine engine, DownloadPreferences preferences, string defaultFolder, string queue,
        string address = "", string name = "", string cookie = "", bool replacement = false, string requiredExtension = "",
        string formatDescription = "", bool image = false, string sourcePage = "", long browserImageBytes = 0,
        bool allowLiveRecording = false, string? suggestedCategory = null)
    {
        this.engine = engine;
        this.preferences = preferences;
        this.defaultFolder = defaultFolder;
        this.cookie = cookie;
        this.replacement = replacement;
        this.requiredExtension = requiredExtension;
        this.formatDescription = formatDescription;
        this.image = image;
        this.suggestedCategory = image ? "Görüntü" : suggestedCategory;
        browserImage = browserImageBytes > 0;
        this.sourcePage = sourcePage;
        this.allowLiveRecording = allowLiveRecording;
        QueueName = preferences.Queues.Any(item => item.Name == queue) ? queue : DownloadPreferences.DefaultQueue;
        InitializeComponent();
        RecordingSecondsBox.Text = LiveRecordingSource.DefaultSeconds.ToString();

        if (replacement)
        {
            Topmost = false;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Title = Heading.Text = T("İndirme bağlantısını yenile");
            NameRow.Visibility = SaveOptions.Visibility = FormatLabel.Visibility = LaterButton.Visibility = Visibility.Collapsed;
            StartButton.Content = T("Bağlantıyı Kontrol Et");
        }
        else
        {
            CategoryBox.ItemsSource = DownloadPreferences.Categories;
        }
        UrlBox.Text = address;
        UrlBox.IsReadOnly = !replacement && address.Length > 0;
        SourceUrl.Text = browserImage ? $"{T("Tarayıcı görseli")} · {address}" : address;
        if (browserImage) CopyUrlButton.Visibility = Visibility.Collapsed;
        SourceRow.Visibility = UrlBox.IsReadOnly ? Visibility.Visible : Visibility.Collapsed;
        EditableUrlRow.Visibility = UrlBox.IsReadOnly ? Visibility.Collapsed : Visibility.Visible;
        SessionHint.Visibility = cookie.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        SetName(string.IsNullOrWhiteSpace(name) ? NameFromUrl(address) : DownloadEngine.SafeName(name));
        if (browserImage) Hint.Text = DownloadJob.Format(browserImageBytes);
        ready = true;
        Loaded += (_, _) =>
        {
            if (UrlBox.IsReadOnly) NameBox.Focus();
            else { UrlBox.Focus(); UrlBox.SelectAll(); }
            if (!replacement && name.Length == 0) ScheduleLookup();
        };
        Closed += (_, _) => lookup?.Cancel();
    }

    internal static string NameFromUrl(string address) => Protocol.TryFileUri(address, out var uri) ?
        DownloadEngine.SafeName(Uri.UnescapeDataString(uri!.AbsolutePath)) : "indirme.bin";

    private void SetName(string name)
    {
        settingFields = true;
        NameBox.Text = name;
        RefreshCategory();
        settingFields = false;
    }

    private void Url_Changed(object sender, TextChangedEventArgs e)
    {
        if (!ready || replacement) return;
        nameEdited = false;
        bool hls = allowLiveRecording && LiveRecordingSource.TryHls(Address, out _);
        HlsRecordingToggle.Visibility = hls ? Visibility.Visible : Visibility.Collapsed;
        if (!hls) HlsRecordingToggle.IsChecked = false;
        UpdateRecordingMode();
    }

    private void HlsRecording_Changed(object sender, RoutedEventArgs e)
    {
        if (ready && HlsRecordingToggle.Visibility == Visibility.Visible) UpdateRecordingMode();
    }

    private void UpdateRecordingMode()
    {
        bool live = allowLiveRecording && (LiveRecordingSource.TryParse(Address, out _) ||
            HlsRecordingToggle.Visibility == Visibility.Visible && HlsRecordingToggle.IsChecked == true);
        LiveOptions.Visibility = live ? Visibility.Visible : Visibility.Collapsed;
        StartButton.Content = T(live ? "Kaydet" : "İndir");
        if (nameEdited) RefreshCategory();
        else SetName(live ? "canlı-yayın.mkv" : NameFromUrl(Address));
        ScheduleLookup();
    }

    private void Name_Changed(object sender, TextChangedEventArgs e)
    {
        if (!ready || settingFields) return;
        nameEdited = true;
        settingFields = true;
        RefreshCategory();
        settingFields = false;
    }

    private void Category_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!ready || settingFields) return;
        categoryEdited = true;
        settingFields = true;
        RefreshCategory();
        settingFields = false;
    }

    private void RefreshCategory()
    {
        if (replacement) return;
        string category = SelectedCategory ?? DownloadPreferences.Category(DownloadName);
        CategoryBox.SelectedItem = category;
        RememberFolderBox.Content = F("“{0}” kategorisi için bu yolu hatırla", T(category));
        if (!folderEdited) FolderBox.Text = preferences.FolderForCategory(category, defaultFolder);
        FileIcon.Source = CategoryIcon.Source = ((FileIconConverter)FindResource("FileIcon")).Icon(category);
        FormatLabel.Text = IsLiveRecording ? "MKV" : formatDescription.Length > 0 ? $"{T(category)} · {formatDescription}" : T(category);
    }

    private void Folder_Changed(object sender, TextChangedEventArgs e)
    {
        if (ready && !settingFields) folderEdited = true;
    }

    private async void ScheduleLookup()
    {
        lookup?.Cancel();
        if (IsLiveRecording || !Protocol.TryFileUri(Address, out _))
        {
            lookup = null;
            Hint.Text = "";
            StartButton.IsEnabled = LaterButton.IsEnabled = true;
            return;
        }
        string address = Address;
        using var current = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        lookup = current;
        Hint.Text = T("Sunucudaki dosya adı sorgulanıyor…");
        StartButton.IsEnabled = LaterButton.IsEnabled = false;
        try
        {
            await Task.Delay(300, current.Token);
            var name = await engine.GetSuggestedNameAsync(address, cookie, current.Token, image, sourcePage);
            if (!current.IsCancellationRequested && Address == address && name is not null)
            {
                if (!nameEdited) SetName(name);
                Hint.Text = T("Sunucunun önerdiği ad: ") + name;
            }
            else if (!current.IsCancellationRequested && Address == address) Hint.Text = "";
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or OperationCanceledException)
        {
            if (Address == address && ReferenceEquals(lookup, current)) Hint.Text = T("Dosya adı indirme başlarken kontrol edilecek.");
        }
        finally
        {
            if (ReferenceEquals(lookup, current))
            {
                lookup = null;
                StartButton.IsEnabled = LaterButton.IsEnabled = true;
            }
        }
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = T("İndirmelerin kaydedileceği klasör") };
        if (dialog.ShowDialog(this) == true) FolderBox.Text = dialog.FolderName;
    }

    private void CopyUrl_Click(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(Address); CopyUrlButton.Content = T("Kopyalandı"); }
        catch (System.Runtime.InteropServices.ExternalException) { CopyUrlButton.Content = T("Tekrar dene"); }
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || CategoryBox.IsDropDownOpen) return;
        e.Handled = true;
        Close();
    }

    internal Task<bool> ShowConfirmationAsync()
    {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Closed += (_, _) => completion.TrySetResult(confirmed);
        MainWindow.ShowOnTopOnce(this);
        return completion.Task;
    }

    private void Start_Click(object sender, RoutedEventArgs e) => Accept(start: true);
    private void Later_Click(object sender, RoutedEventArgs e) => Accept(start: false);
    private void Accept(bool start)
    {
        if (IsLiveRecording)
        {
            if (!int.TryParse(RecordingSecondsBox.Text, out int seconds) ||
                seconds is < LiveRecordingSource.MinSeconds or > LiveRecordingSource.MaxSeconds)
            {
                MessageBox.Show(this, T("5 ile 3600 saniye arasında bir kayıt süresi girin."), T("Kayıt süresi"));
                RecordingSecondsBox.Focus();
                return;
            }
            RecordingSeconds = seconds;
        }
        else if (!browserImage && !Protocol.TryFileUri(Address, out _))
        {
            string message = allowLiveRecording
                ? "Geçerli bir HTTP, HTTPS, RTMP, RTMPS veya SRT bağlantısı girin."
                : "Geçerli bir HTTP veya HTTPS bağlantısı girin.";
            MessageBox.Show(this, T(message), T("Bağlantı gerekli"));
            return;
        }
        if (!replacement)
        {
            if (!Path.IsPathFullyQualified(Destination))
            {
                MessageBox.Show(this, T("Tam bir kayıt klasörü seçin."), T("Klasör gerekli"));
                return;
            }
            try { Directory.CreateDirectory(Destination); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            { MessageBox.Show(this, ex.Message, T("Klasör kullanılamıyor")); return; }
        }
        StartNow = start;
        if (replacement) DialogResult = true;
        else
        {
            confirmed = true;
            Close();
        }
    }
}
