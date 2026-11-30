using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Biyom;

public partial class MainWindow
{
    private readonly DispatcherTimer marqueeTimer = new() { Interval = TimeSpan.FromMilliseconds(32) };
    private ScrollViewer? marqueeScroll;
    private ScrollContentPresenter? marqueeViewport;
    private Point dragAnchor;
    private double dragDocumentY;
    private bool draggingSelection, updatingSelection;
    private HashSet<DownloadJob> dragSelection = [];

    private void Downloads_MouseDown(object sender, MouseButtonEventArgs e)
    {
        marqueeScroll = null;
        if (e.ClickCount != 1 || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) return;
        PrepareMarquee(e.GetPosition(MarqueeLayer), Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
    }

    private void PrepareMarquee(Point point, bool additive)
    {
        if (Downloads.Template.FindName("DG_ScrollViewer", Downloads) is not ScrollViewer scroll ||
            scroll.Template.FindName("PART_ScrollContentPresenter", scroll) is not ScrollContentPresenter viewport) return;
        marqueeViewport = viewport;
        var area = MarqueeBounds();
        dragAnchor = point;
        if (!area.Contains(dragAnchor)) return;
        marqueeScroll = scroll;
        dragDocumentY = scroll.VerticalOffset + dragAnchor.Y - area.Top;
        dragSelection = additive ? SelectedJobs.ToHashSet() : [];
    }

    private void Downloads_MouseMove(object sender, MouseEventArgs e)
    {
        if (marqueeScroll is null || e.LeftButton != MouseButtonState.Pressed) return;
        Point pointer = e.GetPosition(MarqueeLayer);
        if (!draggingSelection)
        {
            if (Math.Abs(pointer.X - dragAnchor.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(pointer.Y - dragAnchor.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            draggingSelection = true;
            Mouse.Capture(Downloads, CaptureMode.SubTree);
            marqueeTimer.Start();
        }
        e.Handled = true;
        UpdateMarquee(pointer);
    }

    private Rect MarqueeBounds() => marqueeViewport!.TransformToVisual(MarqueeLayer)
        .TransformBounds(new Rect(marqueeViewport.RenderSize));

    private void UpdateMarquee(Point pointer)
    {
        if (marqueeScroll is not { } scroll) return;
        var area = MarqueeBounds();
        double x = Math.Clamp(pointer.X, area.Left, area.Right);
        double y = Math.Clamp(pointer.Y, area.Top, area.Bottom);
        double documentY = scroll.VerticalOffset + y - area.Top;
        double anchorY = Math.Clamp(dragDocumentY - scroll.VerticalOffset + area.Top, area.Top, area.Bottom);
        var rectangle = new Rect(new Point(dragAnchor.X, anchorY), new Point(x, y));
        Canvas.SetLeft(Marquee, rectangle.X);
        Canvas.SetTop(Marquee, rectangle.Y);
        Marquee.Width = Math.Max(rectangle.Width, 1);
        Marquee.Height = Math.Max(rectangle.Height, 1);
        Marquee.Visibility = Visibility.Visible;

        int first = (int)Math.Floor(Math.Min(documentY, dragDocumentY) / Downloads.RowHeight);
        int last = (int)Math.Floor(Math.Max(documentY, dragDocumentY) / Downloads.RowHeight);
        var wanted = new HashSet<DownloadJob>(dragSelection);
        for (int i = Math.Max(first, 0); i <= Math.Min(last, Downloads.Items.Count - 1); i++)
            if (Downloads.Items[i] is DownloadJob job) wanted.Add(job);
        var selected = SelectedJobs;
        if (wanted.SetEquals(selected)) return;
        updatingSelection = true;
        try
        {
            foreach (var job in selected)
                if (!wanted.Remove(job)) Downloads.SelectedItems.Remove(job);
            foreach (var job in wanted)
                if (Downloads.Items.Contains(job)) Downloads.SelectedItems.Add(job);
        }
        finally { updatingSelection = false; }
        Details();
    }

    private void ScrollMarquee()
    {
        if (!draggingSelection || marqueeScroll is not { } scroll) return;
        if (Mouse.LeftButton != MouseButtonState.Pressed) { EndMarquee(); return; }
        var area = MarqueeBounds();
        Point pointer = Mouse.GetPosition(MarqueeLayer);
        if (pointer.Y < area.Top + 16) scroll.ScrollToVerticalOffset(scroll.VerticalOffset - 20);
        else if (pointer.Y > area.Bottom - 16) scroll.ScrollToVerticalOffset(scroll.VerticalOffset + 20);
        UpdateMarquee(pointer);
    }

    private void Downloads_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (draggingSelection)
        {
            UpdateMarquee(e.GetPosition(MarqueeLayer));
            e.Handled = true;
        }
        EndMarquee();
    }

    private void Downloads_LostCapture(object sender, MouseEventArgs e)
    {
        if (draggingSelection && !Downloads.IsMouseCaptureWithin) EndMarquee();
    }

    private void EndMarquee()
    {
        bool wasDragging = draggingSelection;
        draggingSelection = false;
        marqueeScroll = null;
        dragSelection.Clear();
        marqueeTimer.Stop();
        Marquee.Visibility = Visibility.Collapsed;
        if (wasDragging && Mouse.Captured == Downloads) Downloads.ReleaseMouseCapture();
    }

    private void Downloads_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (FindRow(e.OriginalSource as DependencyObject) is { Item: DownloadJob job }) SelectContextRow(job);
    }

    private void SelectContextRow(DownloadJob job)
    {
        if (!Downloads.SelectedItems.Contains(job)) Downloads.SelectedItem = job;
    }

    private void Downloads_MenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (Selected is null || (e.CursorLeft >= 0 && FindRow(Downloads.InputHitTest(Mouse.GetPosition(Downloads)) as DependencyObject) is null))
            e.Handled = true;
        else RefreshSelectionActions();
    }

    private static DataGridRow? FindRow(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is DataGridRow row) return row;
            source = source is FrameworkContentElement element ? element.Parent : VisualTreeHelper.GetParent(source);
        }
        return null;
    }

    private void Downloads_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && draggingSelection)
        {
            EndMarquee();
            e.Handled = true;
        }
        if (e.Key != Key.Delete) return;
        e.Handled = true;
        if (!e.IsRepeat) RemoveSelected();
    }

    private void MinimizeMain_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void MaximizeMain_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void CloseMain_Click(object sender, RoutedEventArgs e) => Close();
}
