using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Biyom;

public partial class App
{
    private const string WindowsThemeKey = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const int CaptionColorAttribute = 35;
    private const int CaptionTextColorAttribute = 36;
    private readonly DispatcherTimer systemThemeTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
    private ThemePreference themePreference;
    private bool darkTheme;

    public App() => systemThemeTimer.Tick += (_, _) => RefreshTheme();

    internal void SetTheme(ThemePreference theme)
    {
        themePreference = theme;
        RefreshTheme();
        systemThemeTimer.IsEnabled = theme == ThemePreference.System;
    }

    private void RefreshTheme()
    {
        bool useDark = themePreference == ThemePreference.Dark ||
            (themePreference == ThemePreference.System && WindowsUsesDarkTheme());
        if (useDark == darkTheme) return;

        string palette = useDark ? "Dark" : "Light";
        Resources.MergedDictionaries[0] = new ResourceDictionary
        {
            Source = new Uri($"/Biyom;component/Themes/{palette}.xaml", UriKind.Relative)
        };
        darkTheme = useDark;
        foreach (Window window in Windows)
            ApplyNativeCaption(window);
    }

    private static bool WindowsUsesDarkTheme()
    {
        try { return Registry.GetValue(WindowsThemeKey, "AppsUseLightTheme", 1) is 0; }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SecurityException)
        { return false; }
    }

    private void UtilityWindow_Loaded(object sender, RoutedEventArgs e) => ApplyNativeCaption((Window)sender);

    private void ApplyNativeCaption(Window window)
    {
        if (window.WindowStyle == WindowStyle.None || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        IntPtr handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;

        uint background = darkTheme ? ColorRef(((LinearGradientBrush)Resources["HeaderFill"]).GradientStops[0].Color) : uint.MaxValue;
        uint foreground = darkTheme ? ColorRef(((SolidColorBrush)Resources["HeaderInk"]).Color) : uint.MaxValue;
        DwmSetWindowAttribute(handle, CaptionColorAttribute, ref background, sizeof(uint));
        DwmSetWindowAttribute(handle, CaptionTextColorAttribute, ref foreground, sizeof(uint));
    }

    private static uint ColorRef(Color color) => (uint)(color.R | color.G << 8 | color.B << 16);

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref uint value, int size);
}
