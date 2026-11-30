using System.Globalization;
using System.Windows.Data;
using System.Windows.Media.Imaging;

namespace Biyom;

public sealed class FileIconConverter : IValueConverter
{
    private readonly Dictionary<string, BitmapImage> icons = [];

    internal BitmapImage Icon(string? category)
    {
        string file = category switch
        {
            "Video" => "video",
            "Müzik" => "muzik",
            "Belge" => "dokuman",
            "Arşiv" => "sikistirilmis",
            "Görüntü" => "goruntu",
            "Program" => "program",
            "APK" => "apk",
            "Disk Kalıbı" => "disk-kalibi",
            _ => "diger"
        };
        if (icons.TryGetValue(file, out var icon)) return icon;
        icon = new BitmapImage(new Uri($"pack://application:,,,/Biyom;component/Assets/Categories/{file}.png"));
        icon.Freeze();
        return icons[file] = icon;
    }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => Icon(value as string);
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
