using System.IO;
using System.Windows;
using System.Windows.Input;

namespace Biyom;

public partial class CompletedWindow : Window
{
    private readonly DownloadJob job;

    internal CompletedWindow(DownloadJob job)
    {
        this.job = job;
        InitializeComponent();
        DataContext = job;
    }

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        if (DownloadFileActions.Open(this, job.FinalPath, chooseApplication: false, job)) Close();
    }

    private void OpenWith_Click(object sender, RoutedEventArgs e)
    {
        if (DownloadFileActions.Open(this, job.FinalPath, chooseApplication: true, job)) Close();
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (DownloadFileActions.OpenFolder(this, Path.GetDirectoryName(job.FinalPath) ?? job.Folder, job)) Close();
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        Close();
    }

}
