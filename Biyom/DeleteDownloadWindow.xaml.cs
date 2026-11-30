using System.Windows;

namespace Biyom;

public partial class DeleteDownloadWindow : Window
{
    internal DeleteDownloadWindow(IReadOnlyList<DownloadJob> jobs, bool canDeleteFiles)
    {
        InitializeComponent();
        if (jobs.Count == 1) Title = Heading.Text = "İndirmeyi sil";
        Prompt.Text = jobs.Count == 1 ? $"“{jobs[0].FileName}” listeden silinsin mi?" : $"{jobs.Count} kayıt listeden silinsin mi?";
        DeleteFiles.IsEnabled = canDeleteFiles;
        Loaded += (_, _) => CancelDeletion.Focus();
    }

    internal bool IncludeFiles => DeleteFiles.IsChecked == true;

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
    private void Confirm_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
