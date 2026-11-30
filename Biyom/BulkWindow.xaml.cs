using Microsoft.Win32;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace Biyom;

public partial class BulkWindow : Window
{
    private BatchList preview = BatchList.Parse("");
    internal BatchEntry[] Chosen { get; private set; } = [];
    internal string? Folder => string.IsNullOrWhiteSpace(FolderBox.Text) ? null : FolderBox.Text.Trim();
    internal string QueueName => QueueBox.SelectedValue as string ?? DownloadPreferences.DefaultQueue;
    internal bool StartNow { get; private set; }

    internal BulkWindow(DownloadPreferences preferences, string queue, IReadOnlyList<string> links)
    {
        InitializeComponent();
        QueueBox.ItemsSource = preferences.Queues;
        QueueBox.SelectedValue = queue;
        if (QueueBox.SelectedIndex < 0) QueueBox.SelectedIndex = 0;
        LinkBox.Text = string.Join(Environment.NewLine, links);
        Preview();
    }

    private void Links_Changed(object sender, TextChangedEventArgs e)
    {
        if (ResultSummary is not null) ResultSummary.Text = T("Bağlantı listesi değişti. Listeyi güncelleyin.");
        if (LaterButton is not null) LaterButton.IsEnabled = StartButton.IsEnabled = false;
    }

    private void Preview_Click(object sender, RoutedEventArgs e) => Preview();
    private void Preview()
    {
        preview = BatchList.Parse(LinkBox.Text);
        Files.ItemsSource = preview.Entries;
        ResultSummary.Text = F("{0} bağlantı · {1} tekrar · {2} geçersiz · {3} sınır dışında",
            preview.Entries.Count, preview.Duplicate, preview.Invalid, preview.Overflow);
        LaterButton.IsEnabled = StartButton.IsEnabled = preview.Entries.Count > 0;
    }

    private void Import_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = T("Metin dosyaları (*.txt)|*.txt|Tüm dosyalar (*.*)|*.*") };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            if (new FileInfo(dialog.FileName).Length > BatchList.MaximumTextSize)
                throw new IOException(T("Metin dosyası 256 KiB sınırını aşıyor."));
            LinkBox.Text = File.ReadAllText(dialog.FileName);
            Preview();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { MessageBox.Show(this, ex.Message, Title); }
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = T("Toplu indirme klasörünü seçin") };
        if (dialog.ShowDialog(this) == true) FolderBox.Text = dialog.FolderName;
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e) => SetSelection(include: true);
    private void ClearAll_Click(object sender, RoutedEventArgs e) => SetSelection(include: false);

    private void SetSelection(bool include)
    {
        foreach (var entry in preview.Entries) entry.Include = include;
        Files.Items.Refresh();
    }

    private void Later_Click(object sender, RoutedEventArgs e) => Accept(start: false);
    private void Start_Click(object sender, RoutedEventArgs e) => Accept(start: true);

    private void Accept(bool start)
    {
        var chosen = preview.Entries.Where(entry => entry.Include).ToArray();
        if (chosen.Length == 0) { MessageBox.Show(this, T("En az bir bağlantı seçin."), Title); return; }
        if (Folder is { } folder && !Path.IsPathFullyQualified(folder))
        { MessageBox.Show(this, T("Tam bir kayıt klasörü seçin."), Title); return; }
        Chosen = chosen;
        StartNow = start;
        DialogResult = true;
    }
}
