using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;

namespace Biyom;

public partial class NetworkWindow : Window
{
    private readonly bool forFile;
    private readonly ObservableCollection<SiteLimit> siteRules;
    internal NetworkSettings Settings { get; private set; }
    internal int FileSpeed { get; private set; }
    internal int FileConnections { get; private set; }

    internal NetworkWindow(NetworkSettings settings, DownloadJob? job = null)
    {
        Settings = settings.Normalize();
        forFile = job is not null;
        siteRules = new(Settings.Sites ?? []);
        InitializeComponent();
        SiteList.ItemsSource = siteRules;
        if (job is not null)
        {
            TargetDescription.Text = job.FileName;
            ConnectionsLabel.Text = T("Bu dosyanın eşzamanlı bağlantı sınırı (1–32, 0 varsayılan)");
            GlobalOptions.Visibility = Visibility.Collapsed;
            SpeedBox.Text = job.SpeedLimitKiB.ToString();
            ConnectionsBox.Text = job.ConnectionLimit.ToString();
        }
        else
        {
            TargetDescription.Text = T("HTTP/HTTPS dosya indirmeleri için ağ sınırlarını ayarlayın.");
            SpeedBox.Text = Settings.SpeedKiB.ToString();
            ConnectionsBox.Text = Settings.Connections.ToString();
            SiteDefault.Text = Settings.DefaultSiteConnections.ToString();
            FileDefault.Text = Settings.DefaultFileConnections.ToString();
        }
    }

    private void SiteSelected(object sender, SelectionChangedEventArgs e)
    {
        if (SiteList.SelectedItem is not SiteLimit rule) return;
        HostBox.Text = rule.Host;
        SiteConnections.Text = rule.Connections.ToString();
        SiteSpeed.Text = rule.SpeedKiB.ToString();
    }

    private void AddRule_Click(object sender, RoutedEventArgs e)
    {
        string? host = NetworkSettings.HostName(HostBox.Text);
        if (host is null || !Number(SiteConnections, 1, NetworkSettings.MaxConnections, out int connections) ||
            !Number(SiteSpeed, 0, NetworkSettings.MaxSpeed, out int speed))
        {
            MessageBox.Show(this, T("Site alan adını, 1–32 arası bağlantı ve geçerli hız değerini girin."), Title);
            return;
        }
        SiteLimit? old = siteRules.FirstOrDefault(rule => rule.Host == host);
        var replacement = new SiteLimit(host, connections, speed);
        if (old is null) siteRules.Add(replacement);
        else siteRules[siteRules.IndexOf(old)] = replacement;
        SiteList.SelectedItem = replacement;
    }

    private void RemoveRule_Click(object sender, RoutedEventArgs e)
    {
        if (SiteList.SelectedItem is SiteLimit rule) siteRules.Remove(rule);
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!Number(SpeedBox, 0, NetworkSettings.MaxSpeed, out int speed) ||
            !Number(ConnectionsBox, forFile ? 0 : 1, NetworkSettings.MaxConnections, out int connections))
        {
            MessageBox.Show(this, T("Hız ve bağlantı değerlerini kontrol edin."), Title);
            return;
        }
        if (forFile)
        {
            FileSpeed = speed;
            FileConnections = connections;
        }
        else
        {
            if (!Number(SiteDefault, 1, NetworkSettings.MaxConnections, out int site) ||
                !Number(FileDefault, 1, NetworkSettings.MaxConnections, out int file))
            {
                MessageBox.Show(this, T("Site ve dosya bağlantı sınırları 1–32 arasında olmalıdır."), Title);
                return;
            }
            Settings = new(connections, speed, site, file, siteRules.ToArray());
        }
        DialogResult = true;
    }

    private static bool Number(TextBox box, int min, int max, out int number)
        => int.TryParse(box.Text, out number) && number >= min && number <= max;
}
