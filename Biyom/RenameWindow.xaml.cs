using System.IO;
using System.Windows;

namespace Biyom;

public partial class RenameWindow : Window
{
    private readonly string extension;
    internal string FileName { get; private set; }

    internal RenameWindow(string fileName)
    {
        FileName = fileName;
        extension = Path.GetExtension(fileName);
        InitializeComponent();
        FileStem.Text = Path.GetFileNameWithoutExtension(fileName);
        ExtensionLabel.Text = extension;
        if (extension.Length == 0) ExtensionLabel.Visibility = Visibility.Collapsed;
        Loaded += (_, _) => { FileStem.Focus(); FileStem.SelectAll(); };
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        string stem = FileStem.Text.Trim();
        string name = stem + extension;
        if (stem.Length == 0 || stem.EndsWith('.') || name != DownloadEngine.SafeName(name))
        {
            ErrorLabel.Text = T("Geçerli bir dosya adı girin.");
            ErrorLabel.Visibility = Visibility.Visible;
            FileStem.Focus();
            return;
        }
        FileName = name;
        DialogResult = true;
    }
}
