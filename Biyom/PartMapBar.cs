
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Biyom;

internal sealed class PartMapBar : FrameworkElement
{
    private static readonly DependencyProperty TrackBrushProperty = RegisterBrush("TrackBrush");
    private static readonly DependencyProperty ReadyBrushProperty = RegisterBrush("ReadyBrush");
    private static readonly DependencyProperty ActiveBrushProperty = RegisterBrush("ActiveBrush");
    private DownloadPart[] parts = [];
    private bool transferring;

    public PartMapBar()
    {
        Height = 14;
        SnapsToDevicePixels = true;
        SetResourceReference(TrackBrushProperty, "PartMapPending");
        SetResourceReference(ReadyBrushProperty, "PartMapReady");
        SetResourceReference(ActiveBrushProperty, "PartMapActive");
    }

    public void Update(DownloadPart[] snapshot, bool active)
    {
        if (active == transferring && parts.SequenceEqual(snapshot)) return;
        parts = snapshot.ToArray();
        transferring = active;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawing)
    {
        if (parts.Length == 0 || ActualWidth <= 0 || ActualHeight <= 0) return;
        var bounds = new Rect(0, 0, ActualWidth, ActualHeight);
        var track = (Brush)GetValue(TrackBrushProperty);
        var ready = (Brush)GetValue(ReadyBrushProperty);
        var active = (Brush)GetValue(ActiveBrushProperty);
        var clip = new RectangleGeometry(bounds, 4, 4);
        drawing.DrawGeometry(track, null, clip);
        drawing.PushClip(clip);

        double total = parts[^1].End + 1d;
        double Pixels(double position) => position / total * ActualWidth;
        for (int index = 0; index < parts.Length; index++)
        {
            var part = parts[index];
            if (Complete(part))
            {
                long end = part.End;
                if (Pixels(end + 1d) - Pixels(part.Start) < 4 || parts.Length > ActualWidth / 4)
                    while (index + 1 < parts.Length && parts[index + 1].Start == end + 1 && Complete(parts[index + 1]))
                        end = parts[++index].End;
                Paint(ready, Pixels(part.Start), Pixels(end + 1d));
            }
            else if (Active(part))
            {
                double left = Pixels(part.Start);
                double right = Pixels(part.End + 1d);
                drawing.PushOpacity(0.6);
                Paint(active, left, Math.Max(left + 1, right));
                drawing.Pop();
                if (part.Received > 0)
                    Paint(active, left, Pixels(Math.Min(part.End + 1d, part.Start + (double)part.Received)));
            }
        }

        // Very small parts still retain their true positions. Dividers are drawn only when they fit.
        for (int index = 1; index < parts.Length; index++)
        {
            double split = Pixels(parts[index].Start);
            if (split - Pixels(parts[index - 1].Start) >= 4 && Pixels(parts[index].End + 1d) - split >= 4)
                drawing.DrawRectangle(track, null, new Rect(split - 0.5, 0, 1, ActualHeight));
        }
        drawing.Pop();

        void Paint(Brush brush, double left, double right)
        {
            if (right > left) drawing.DrawRectangle(brush, null, new Rect(left, 0, right - left, ActualHeight));
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (parts.Length == 0 || ActualWidth <= 0) return;
        double position = e.GetPosition(this).X / ActualWidth * (parts[^1].End + 1d);
        int low = 0, high = parts.Length - 1;
        while (low < high)
        {
            int mid = (low + high) / 2;
            if (position < parts[mid].End + 1d) high = mid;
            else low = mid + 1;
        }
        var part = parts[low];
        string status = Complete(part) ? T("Tamamlandı") : Active(part) ? T("İndiriliyor") : T("Bekliyor");
        ToolTip = F("Parça {0:N0} · {1}", low + 1, status);
    }

    private static bool Complete(DownloadPart part) => part.Status is "Hazır" or "Kayıtlı";
    private bool Active(DownloadPart part) => transferring && part.Status is "Bağlanıyor" or "İndiriliyor";

    private static DependencyProperty RegisterBrush(string name) => DependencyProperty.Register(name, typeof(Brush),
        typeof(PartMapBar), new FrameworkPropertyMetadata(Brushes.Transparent, FrameworkPropertyMetadataOptions.AffectsRender));
}
