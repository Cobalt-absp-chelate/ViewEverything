using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace ViewEverything.Native;

internal sealed class PdfContinuousPanel : Panel, IScrollInfo
{
    internal const double MarginSize = 22;
    private const double Gap = 9;
    private readonly Dictionary<int, FrameworkElement> _pages = [];
    private readonly Dictionary<int, Size> _measuredPages = [];
    private double[] _heightChanges = [];
    private Size _estimate;
    private Size _viewport;
    private Size _extent;
    private Point _offset;
    private double _widest;
    private int _count;
    private double _topInset;

    internal event Action? ViewChanged;
    internal int Count => _count;
    internal double TopInset => _topInset;
    internal bool TowardEnd => VerticalOffset >= Math.Max(0, ExtentHeight - ViewportHeight) - 1;

    internal PdfContinuousPanel()
    {
        ClipToBounds = true;
        Background = Brushes.Transparent;
        SnapsToDevicePixels = true;
    }

    internal void SetLayout(int count, Size estimate, IEnumerable<KeyValuePair<int, Size>> known, int anchorPage, double anchorFraction)
    {
        _count = count;
        _estimate = estimate;
        _heightChanges = new double[count + 1];
        _measuredPages.Clear();
        _widest = estimate.Width;
        foreach (var (page, size) in known)
            if (page >= 0 && page < count) SetPageSizeCore(page, size);
        UpdateExtent();
        RestoreAnchor(anchorPage, anchorFraction);
        InvalidateMeasure();
    }

    internal Size PageSize(int index) => _measuredPages.TryGetValue(index, out var size) ? size : _estimate;

    private void SetPageSizeCore(int page, Size size)
    {
        var previous = PageSize(page);
        _measuredPages[page] = size;
        double difference = size.Height - previous.Height;
        for (int entry = page + 1; entry < _heightChanges.Length; entry += entry & -entry) _heightChanges[entry] += difference;
        _widest = Math.Max(_widest, size.Width);
    }

    internal double PageTop(int index)
    {
        double top = MarginSize + _topInset + index * (_estimate.Height + Gap);
        for (int entry = index; entry > 0; entry -= entry & -entry) top += _heightChanges[entry];
        return top;
    }

    internal int PageAt(double documentY)
    {
        if (_count == 0 || documentY <= MarginSize) return 0;
        int low = 0, high = _count;
        while (low + 1 < high)
        {
            int middle = low + (high - low) / 2;
            if (PageTop(middle) <= documentY) low = middle;
            else high = middle;
        }
        return low;
    }

    internal (int Page, double Fraction) CaptureAnchor()
    {
        if (_count == 0) return (0, 0);
        double y = VerticalOffset + MarginSize + _topInset;
        int page = PageAt(y);
        double fraction = (y - PageTop(page)) / Math.Max(1, PageSize(page).Height);
        return (page, Math.Clamp(fraction, 0, 1));
    }

    private void RestoreAnchor(int page, double fraction)
    {
        if (_count == 0) return;
        page = Math.Clamp(page, 0, _count - 1);
        SetVerticalOffset(PageTop(page) + fraction * PageSize(page).Height - MarginSize - _topInset);
    }

    internal double LearnPageSize(int page, Size size)
    {
        if (PageSize(page) == size) return 0;
        var (anchor, fraction) = CaptureAnchor();
        double previous = VerticalOffset;
        SetPageSizeCore(page, size);
        UpdateExtent();
        RestoreAnchor(anchor, fraction);
        InvalidateMeasure();
        return VerticalOffset - previous;
    }

    internal void JumpTo(int page) => SetVerticalOffset(page == 0 ? 0 : PageTop(page) - MarginSize - _topInset);

    internal void SetTopInset(double value)
    {
        if (_topInset == value) return;
        double previous = _topInset;
        bool atTop = VerticalOffset < 1;
        _topInset = value;
        UpdateExtent();
        if (!atTop) SetVerticalOffset(VerticalOffset + value - previous);
        InvalidateArrange();
        ViewChanged?.Invoke();
    }

    internal void Attach(int page, FrameworkElement view)
    {
        _pages.Add(page, view);
        Children.Add(view);
    }

    internal void Release(int page)
    {
        if (_pages.Remove(page, out var view)) Children.Remove(view);
    }

    internal void ResetViews()
    {
        Children.Clear();
        _pages.Clear();
    }

    protected override Size MeasureOverride(Size available)
    {
        var size = new Size(double.IsFinite(available.Width) ? available.Width : 0, double.IsFinite(available.Height) ? available.Height : 0);
        if (_viewport != size)
        {
            _viewport = size;
            UpdateExtent();
            ScrollOwner?.InvalidateScrollInfo();
            ViewChanged?.Invoke();
        }
        foreach (var (page, child) in _pages) child.Measure(PageSize(page));
        return size;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var (page, child) in _pages)
        {
            Size size = PageSize(page);
            double x = Math.Max(MarginSize, (Math.Max(ExtentWidth, finalSize.Width) - size.Width) / 2);
            child.Arrange(new Rect(new Point(x - HorizontalOffset, PageTop(page) - VerticalOffset), size));
        }
        return finalSize;
    }

    private void UpdateExtent()
    {
        // Enough trailing space to let the last page align with the other page starts.
        double tail = _count == 0 ? 0 : Math.Max(0, ViewportHeight - PageSize(_count - 1).Height - Gap);
        var next = new Size(_widest + MarginSize * 2, PageTop(_count) + tail + MarginSize);
        if (next == _extent) return;
        _extent = next;
        ScrollOwner?.InvalidateScrollInfo();
        SetOffsets(HorizontalOffset, VerticalOffset);
    }

    private void SetOffsets(double horizontal, double vertical)
    {
        var next = new Point(
            CanHorizontallyScroll && !double.IsNaN(horizontal) ? Math.Clamp(horizontal, 0, Math.Max(0, ExtentWidth - ViewportWidth)) : 0,
            CanVerticallyScroll && !double.IsNaN(vertical) ? Math.Clamp(vertical, 0, Math.Max(0, ExtentHeight - ViewportHeight)) : 0);
        if (next == _offset) return;
        _offset = next;
        InvalidateArrange();
        ScrollOwner?.InvalidateScrollInfo();
        ViewChanged?.Invoke();
    }

    public ScrollViewer? ScrollOwner { get; set; }
    public bool CanHorizontallyScroll { get; set; }
    public bool CanVerticallyScroll { get; set; }
    public double ExtentWidth => _extent.Width;
    public double ExtentHeight => _extent.Height;
    public double ViewportWidth => _viewport.Width;
    public double ViewportHeight => _viewport.Height;
    public double HorizontalOffset => _offset.X;
    public double VerticalOffset => _offset.Y;
    public void SetHorizontalOffset(double offset) => SetOffsets(offset, VerticalOffset);
    public void SetVerticalOffset(double offset) => SetOffsets(HorizontalOffset, offset);
    public void LineUp() => SetVerticalOffset(VerticalOffset - 29);
    public void LineDown() => SetVerticalOffset(VerticalOffset + 29);
    public void LineLeft() => SetHorizontalOffset(HorizontalOffset - 29);
    public void LineRight() => SetHorizontalOffset(HorizontalOffset + 29);
    public void MouseWheelUp() => SetVerticalOffset(VerticalOffset - 96);
    public void MouseWheelDown() => SetVerticalOffset(VerticalOffset + 96);
    public void MouseWheelLeft() => SetHorizontalOffset(HorizontalOffset - 96);
    public void MouseWheelRight() => SetHorizontalOffset(HorizontalOffset + 96);
    public void PageUp() => SetVerticalOffset(VerticalOffset - Math.Max(80, ViewportHeight * .87));
    public void PageDown() => SetVerticalOffset(VerticalOffset + Math.Max(80, ViewportHeight * .87));
    public void PageLeft() => SetHorizontalOffset(HorizontalOffset - ViewportWidth);
    public void PageRight() => SetHorizontalOffset(HorizontalOffset + ViewportWidth);

    public Rect MakeVisible(Visual element, Rect rectangle)
    {
        if (rectangle.IsEmpty || element == this || !IsAncestorOf(element)) return Rect.Empty;
        Rect target = element.TransformToAncestor(this).TransformBounds(rectangle);
        double x = MinimalMovement(target.Left, target.Right, ViewportWidth);
        double y = MinimalMovement(target.Top, target.Bottom, ViewportHeight);
        double oldX = HorizontalOffset, oldY = VerticalOffset;
        SetOffsets(oldX + x, oldY + y);
        target.Offset(oldX - HorizontalOffset, oldY - VerticalOffset);
        target.Intersect(new Rect(_viewport));
        return target;
    }

    private static double MinimalMovement(double start, double end, double viewport)
    {
        if (start < 0) return start;
        if (end > viewport) return Math.Min(start, end - viewport);
        return 0;
    }
}
