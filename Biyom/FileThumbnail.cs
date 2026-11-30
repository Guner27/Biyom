using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml;
using SharpVectors.Converters;
using SharpVectors.Dom;
using SharpVectors.Renderers.Wpf;

namespace Biyom;

public sealed class FileThumbnail : Image
{
    public static readonly DependencyProperty FilePathProperty = DependencyProperty.Register(
        nameof(FilePath), typeof(string), typeof(FileThumbnail),
        new PropertyMetadata(null, (target, _) => ((FileThumbnail)target).LoadThumbnail()));

    public static readonly DependencyProperty FallbackProperty = DependencyProperty.Register(
        nameof(Fallback), typeof(ImageSource), typeof(FileThumbnail),
        new PropertyMetadata(null, (target, _) => ((FileThumbnail)target).UpdateSource()));

    public string? FilePath
    {
        get => (string?)GetValue(FilePathProperty);
        set => SetValue(FilePathProperty, value);
    }

    public ImageSource? Fallback
    {
        get => (ImageSource?)GetValue(FallbackProperty);
        set => SetValue(FallbackProperty, value);
    }

    private static readonly SemaphoreSlim ThumbnailSlots = new(2);
    private static readonly Dictionary<string, CachedThumbnail> Cache = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? loading;
    private ImageSource? thumbnail;

    public FileThumbnail()
    {
        Loaded += (_, _) => LoadThumbnail();
        Unloaded += (_, _) => loading?.Cancel();
    }

    private void UpdateSource() => Source = thumbnail ?? Fallback;

    private async void LoadThumbnail()
    {
        loading?.Cancel();
        thumbnail = null;
        UpdateSource();
        if (!IsLoaded || FilePath is not { Length: > 0 } path || !Path.IsPathFullyQualified(path)) return;

        using var request = new CancellationTokenSource();
        loading = request;
        try
        {
            await ThumbnailSlots.WaitAsync(request.Token);
            try
            {
                var result = await Task.Run(() => ReadThumbnail(path), request.Token);
                if (!request.IsCancellationRequested)
                {
                    thumbnail = result;
                    UpdateSource();
                }
            }
            finally { ThumbnailSlots.Release(); }
        }
        catch (OperationCanceledException) { }
        finally { if (ReferenceEquals(loading, request)) loading = null; }
    }

    private sealed record CachedThumbnail(long Length, DateTime LastWrite, ImageSource? Image);

    private static ImageSource? ReadThumbnail(string path)
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists || (file.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0) return null;
            long length = file.Length;
            DateTime lastWrite = file.LastWriteTimeUtc;
            lock (Cache)
            {
                if (Cache.TryGetValue(path, out var cached) && cached.Length == length && cached.LastWrite == lastWrite)
                    return cached.Image;
            }

            ImageSource? image = file.Extension.ToLowerInvariant() switch
            {
                ".ico" or ".exe" or ".dll" => ReadIcon(path),
                ".svg" => ReadSvgThumbnail(file, length),
                _ => ReadShellThumbnail(path)
            };
            lock (Cache)
            {
                if (Cache.Count >= 192) Cache.Remove(Cache.Keys.First());
                Cache[path] = new CachedThumbnail(length, lastWrite, image);
            }
            return image;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or XmlException or
            FormatException or OverflowException or COMException or NotSupportedException or InvalidOperationException)
        { return null; }
    }

    private static DrawingImage? ReadSvgThumbnail(FileInfo file, long length)
    {
        const int maxSvgSize = 2 * 1024 * 1024;
        if (length > maxSvgSize) return null;
        using var stream = file.OpenRead();
        using var xml = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Ignore,
            XmlResolver = null,
            MaxCharactersInDocument = maxSvgSize
        });
        if (xml.MoveToContent() != XmlNodeType.Element || xml.LocalName != "svg" ||
            xml.NamespaceURI != "http://www.w3.org/2000/svg") return null;
        var converter = new FileSvgReader(new WpfDrawingSettings
        {
            ExternalResourcesAccessMode = ExternalResourcesAccessModes.Ignore
        }) { SaveXaml = false, SaveZaml = false };
        if (converter.Read(xml) is not { } drawing || drawing.Bounds.IsEmpty) return null;
        var image = new DrawingImage(drawing);
        if (!image.CanFreeze) return null;
        image.Freeze();
        return image;
    }

    private static BitmapSource? ReadIcon(string path)
    {
        ExtractIconEx(path, 0, out IntPtr icon, IntPtr.Zero, 1);
        if (icon == IntPtr.Zero) return null;
        try
        {
            var image = Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        finally { DestroyIcon(icon); }
    }

    private static BitmapSource? ReadShellThumbnail(string path)
    {
        Guid iid = typeof(IShellItemImageFactory).GUID;
        if (SHCreateItemFromParsingName(path, IntPtr.Zero, in iid, out var factory) < 0 || factory is null) return null;
        try
        {
            const int thumbnailOnly = 0x08;
            if (factory.GetImage(new System.Drawing.Size(64, 64), thumbnailOnly, out IntPtr bitmap) < 0 || bitmap == IntPtr.Zero) return null;
            try
            {
                var image = Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                image.Freeze();
                return image;
            }
            finally { DeleteObject(bitmap); }
        }
        finally { Marshal.ReleaseComObject(factory); }
    }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(System.Drawing.Size size, int flags, out IntPtr bitmap);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext, in Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory? item);

    [DllImport("shell32.dll", EntryPoint = "ExtractIconExW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint ExtractIconEx(string path, int index, out IntPtr largeIcon, IntPtr smallIcon, uint count);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr bitmap);
}
