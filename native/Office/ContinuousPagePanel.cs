using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace ViewEverything.Native;

/// <summary>Positions nearby pages without creating visuals for the rest of the document.</summary>
internal sealed class ContinuousPagePanel : Panel, IScrollInfo
{
    internal const double Side = 14;
    private const double Gap = 13;
    private readonly Dictionary<int, FrameworkElement> realized = [];
    private readonly List<Rect> pages = [];
    private Func<int, FrameworkElement>? create;
    private double width;
    private double height;
    private double pageWidth;
    private double zoom = 1;
    private Point scrollOffset;
    private Size viewport;
    private Size extent;
    private bool scrollInfoPending;
    internal event Action? OffsetChanged;

    public ScrollViewer? ScrollOwner { get; set; }
    public bool CanHorizontallyScroll { get; set; }
    public bool CanVerticallyScroll { get; set; }
    public double HorizontalOffset => scrollOffset.X;
    public double VerticalOffset => scrollOffset.Y;
    public double ExtentWidth => extent.Width;
    public double ExtentHeight => extent.Height;
    public double ViewportWidth => viewport.Width;
    public double ViewportHeight => viewport.Height;

    internal int Count => pages.Count;
    internal FrameworkElement? ContentAt(int index) => realized.TryGetValue(index, out var frame) &&
        frame is Canvas root && root.Children.Count > 0 ? root.Children[0] as FrameworkElement : null;
    internal IEnumerable<FrameworkElement> RealizedContent
    {
        get
        {
            foreach (int index in realized.Keys)
            {
                if (ContentAt(index) is { } content)
                    yield return content;
            }
        }
    }

    internal void LayoutPages(int count, Func<int, Size> size, Func<int, FrameworkElement> createPage, double scale, double topInset)
    {
        create = createPage;
        zoom = scale;
        pages.Clear();
        height = Side + topInset;
        pageWidth = 0;
        for (int i = 0; i < count; i++)
        {
            Size natural = size(i);
            double w = natural.Width * scale;
            double h = natural.Height * scale;
            pages.Add(new Rect(0, height, w, h));
            pageWidth = Math.Max(pageWidth, w);
            height += h + Gap;
        }
        height = count == 0 ? 0 : height - Gap + Side;
        var obsolete = new List<int>();
        foreach (var (index, child) in realized)
        {
            if (index < count)
                ScalePage(child, pages[index], scale);
            else obsolete.Add(index);
        }
        foreach (int index in obsolete) RemovePage(index);
        UpdateDocumentExtent();
    }

    internal Rect Page(int index, double viewportWidth)
    {
        if (index < 0 || index >= pages.Count)
            return Rect.Empty;
        Rect page = pages[index];
        page.X = (Math.Max(viewportWidth, pageWidth + Side * 2) - page.Width) / 2;
        return page;
    }

    internal int PageAt(double offset)
    {
        if (pages.Count == 0)
            return -1;
        int low = 0, high = pages.Count - 1;
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            if (offset > pages[middle].Bottom + Gap / 2)
                low = middle + 1;
            else
                high = middle;
        }
        return low;
    }

    internal void Refresh(double offset, double viewport)
    {
        if (create is null || pages.Count == 0 || viewport <= 0)
            return;
        double buffer = Math.Min(400, viewport * .6);
        int first = PageAt(offset - buffer);
        int last = PageAt(offset + viewport + buffer);

        var remove = new List<int>();
        foreach (var (index, visual) in realized)
        {
            if (index < pages.Count && (index >= first && index <= last || visual.IsMouseCaptureWithin || visual.IsKeyboardFocusWithin))
                continue;
            remove.Add(index);
        }
        foreach (int index in remove)
            RemovePage(index);

        for (int index = first; index <= last; index++)
        {
            if (realized.ContainsKey(index))
                continue;
            var page = create(index);
            var visual = new Canvas { Background = Brushes.White, ClipToBounds = true };
            visual.Children.Add(page);
            ScalePage(visual, pages[index], zoom);
            realized.Add(index, visual);
            Children.Add(visual);
        }
    }

    internal void RemovePage(int index)
    {
        if (!realized.Remove(index, out var visual))
            return;
        DetachPaginator(visual);
        Children.Remove(visual);
    }

    internal void ClearPages()
    {
        ReleaseVisuals();
        pages.Clear();
        create = null;
        pageWidth = height = 0;
        scrollOffset = new Point();
        UpdateDocumentExtent();
    }

    private void UpdateDocumentExtent()
    {
        if (ScrollOwner is not null)
        {
            UpdateScrollInformation();
            InvalidateArrange();
        }
        InvalidateMeasure();
    }

    internal void ReleaseVisuals()
    {
        foreach (var visual in realized.Values)
            DetachPaginator(visual);
        Children.Clear();
        realized.Clear();
    }

    private static void DetachPaginator(FrameworkElement visual)
    {
        if (visual is Canvas root && root.Children.Count > 0 && root.Children[0] is DocumentPageView page)
            page.DocumentPaginator = null;
    }

    private static void ScalePage(FrameworkElement frame, Rect size, double scale)
    {
        frame.Width = size.Width;
        frame.Height = size.Height;
        if (frame is Canvas root && root.Children.Count > 0)
            root.Children[0].RenderTransform = new ScaleTransform(scale, scale);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var visual in realized.Values)
            visual.Measure(new Size(visual.Width, visual.Height));
        if (ScrollOwner is not null)
        {
            viewport = new Size(double.IsFinite(availableSize.Width) ? availableSize.Width : 0,
                double.IsFinite(availableSize.Height) ? availableSize.Height : 0);
            UpdateScrollInformation();
            return viewport;
        }
        width = Math.Max(pageWidth + 2 * Side, double.IsFinite(availableSize.Width) ? availableSize.Width : 0);
        return new Size(pages.Count == 0 ? 0 : width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var (index, visual) in realized)
        {
            Rect rect = Page(index, Math.Max(width, finalSize.Width));
            if (!rect.IsEmpty)
            {
                if (ScrollOwner is not null) rect.Offset(-HorizontalOffset, -VerticalOffset);
                visual.Arrange(rect);
            }
        }
        return finalSize;
    }

    private void UpdateScrollInformation()
    {
        extent = pages.Count == 0 ? default : new Size(pageWidth + 2 * Side, height);
        SetOffsets(HorizontalOffset, VerticalOffset);
        NotifyScrollInfo();
    }

    private void SetOffsets(double horizontal, double vertical)
    {
        var next = new Point(CanHorizontallyScroll && !double.IsNaN(horizontal)
            ? Math.Clamp(horizontal, 0, Math.Max(0, ExtentWidth - ViewportWidth)) : 0,
            CanVerticallyScroll && !double.IsNaN(vertical)
            ? Math.Clamp(vertical, 0, Math.Max(0, ExtentHeight - ViewportHeight)) : 0);
        if (next == scrollOffset) return;
        scrollOffset = next;
        InvalidateArrange();
        NotifyScrollInfo();
        OffsetChanged?.Invoke();
    }

    private void NotifyScrollInfo()
    {
        if (ScrollOwner is not { } owner) return;
        owner.InvalidateScrollInfo();
        if (scrollInfoPending) return;
        scrollInfoPending = true;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () =>
        {
            scrollInfoPending = false;
            if (!ReferenceEquals(ScrollOwner, owner)) return;
            if (Math.Abs(owner.ExtentHeight - ExtentHeight) > .01 ||
                Math.Abs(owner.VerticalOffset - VerticalOffset) > .01 ||
                Math.Abs(owner.HorizontalOffset - HorizontalOffset) > .01)
                owner.InvalidateScrollInfo();
        });
    }

    public void SetHorizontalOffset(double offset) => SetOffsets(offset, VerticalOffset);
    public void SetVerticalOffset(double offset) => SetOffsets(HorizontalOffset, offset);
    public void LineUp() => SetVerticalOffset(VerticalOffset - 30);
    public void LineDown() => SetVerticalOffset(VerticalOffset + 30);
    public void LineLeft() => SetHorizontalOffset(HorizontalOffset - 30);
    public void LineRight() => SetHorizontalOffset(HorizontalOffset + 30);
    public void PageUp() => SetVerticalOffset(VerticalOffset - ViewportHeight);
    public void PageDown() => SetVerticalOffset(VerticalOffset + ViewportHeight);
    public void PageLeft() => SetHorizontalOffset(HorizontalOffset - ViewportWidth);
    public void PageRight() => SetHorizontalOffset(HorizontalOffset + ViewportWidth);
    public void MouseWheelUp() => SetVerticalOffset(VerticalOffset - 100);
    public void MouseWheelDown() => SetVerticalOffset(VerticalOffset + 100);
    public void MouseWheelLeft() => SetHorizontalOffset(HorizontalOffset - 100);
    public void MouseWheelRight() => SetHorizontalOffset(HorizontalOffset + 100);

    public Rect MakeVisible(Visual element, Rect rectangle)
    {
        if (rectangle.IsEmpty || element == this || !IsAncestorOf(element)) return Rect.Empty;
        Rect visible = element.TransformToAncestor(this).TransformBounds(rectangle);
        Point previous = scrollOffset;
        SetOffsets(HorizontalOffset + MakeVisibleDelta(visible.Left, visible.Right, ViewportWidth),
            VerticalOffset + MakeVisibleDelta(visible.Top, visible.Bottom, ViewportHeight));
        visible.Offset(previous.X - HorizontalOffset, previous.Y - VerticalOffset);
        visible.Intersect(new Rect(viewport));
        return visible;
    }

    private static double MakeVisibleDelta(double start, double end, double length)
    {
        if (start < 0 && end <= length) return Math.Max(start, end - length);
        if (end > length && start >= 0) return Math.Min(start, end - length);
        return 0;
    }
}
