using System.Windows;
using System.Windows.Controls;
using System.Globalization;

namespace Biyom;

public partial class QueueWindow : Window
{
    internal int Global { get; private set; }
    internal int Limit { get; private set; }
    internal string NameOfQueue { get; private set; } = "";
    internal QueueSchedule? Schedule { get; private set; }
    internal bool NotifyFinished => QueueNotice.IsChecked == true;

    internal QueueWindow(DownloadPreferences preferences, string queue)
    {
        InitializeComponent();
        string[] days = [T("Pazar"), T("Pzt"), T("Sal"), T("Çar"), T("Per"), T("Cum"), T("Cmt")];
        foreach (var day in days) DayPicker.Children.Add(new CheckBox { Content = day, IsChecked = true, Margin = new Thickness(0, 0, 10, 0) });
        GlobalLimit.Text = preferences.Limit.ToString();
        QueueName.ItemsSource = preferences.Queues;
        QueueName.SelectedItem = preferences.Queues.FirstOrDefault(item => item.Name == queue) ?? preferences.Queues[0];
    }

    private void Queue_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (QueueLimit is null || DayPicker is null) return;
        var queue = QueueName.SelectedItem as DownloadQueue;
        QueueLimit.Text = (queue?.Limit ?? 2).ToString();
        ScheduleEnabled.IsChecked = queue?.Schedule is not null;
        QueueNotice.IsChecked = queue?.NotifyFinished == true;
        StartAt.Text = FormatClock(queue?.Schedule?.StartMinute ?? 1380);
        StopAt.Text = FormatClock(queue?.Schedule?.StopMinute ?? 420);
        for (int day = 0; day < DayPicker.Children.Count; day++)
            ((CheckBox)DayPicker.Children[day]).IsChecked = ((queue?.Schedule?.Days ?? 127) & (1 << day)) != 0;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        NameOfQueue = QueueName.Text.Trim();
        if (!DownloadPreferences.ValidQueueName(NameOfQueue) ||
            !int.TryParse(GlobalLimit.Text, out int global) || global is < 1 or > 8 ||
            !int.TryParse(QueueLimit.Text, out int limit) || limit is < 1 or > 8)
        {
            MessageBox.Show(this, T("En fazla 40 karakterlik bir kuyruk adı ve 1–8 arası sınırlar girin."), T("Kuyruk ayarları"));
            return;
        }
        Global = global;
        Limit = limit;
        if (ScheduleEnabled.IsChecked == true)
        {
            int days = DayPicker.Children.Cast<CheckBox>().Select((box, day) => box.IsChecked == true ? 1 << day : 0).Sum();
            if (!TimeOnly.TryParseExact(StartAt.Text.Trim(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start) ||
                !TimeOnly.TryParseExact(StopAt.Text.Trim(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var stop) ||
                days == 0 || start == stop)
            {
                MessageBox.Show(this, T("SS:DD biçiminde iki farklı saat ve en az bir gün seçin."), T("Kuyruk ayarları"));
                return;
            }
            Schedule = new(start.Hour * 60 + start.Minute, stop.Hour * 60 + stop.Minute, days);
        }
        DialogResult = true;
    }

    private static string FormatClock(int minute) => $"{minute / 60:00}:{minute % 60:00}";
}
