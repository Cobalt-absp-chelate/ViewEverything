using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ViewEverything.Native;

internal sealed class BookStrip : ScrollViewer
{
    private const int MaximumViews = 20;
    private const long MaximumImageBytes = 60L * 1024 * 1024;
    private const double TextWidth = 790;
    private const double ComicWidth = 1160;
    private const double ComicGap = 9;
    private sealed record Page(FrameworkElement View, NativeMarkup.Page? Flow, BitmapSource? Image)
    {
        internal long ImageBytes => Image is { } image ? Bytes(image)
            : Flow?.Images.Sum(child => child.Source is BitmapSource bitmap ? Bytes(bitmap) : 0) ?? 0;

        private static long Bytes(BitmapSource bitmap) => (long)bitmap.PixelWidth * bitmap.PixelHeight * 4;
    }

    private readonly BookCanvas canvas = new();
    private readonly Dictionary<int, Page> pages = [];
    private readonly HashSet<int> failed = [];
    private readonly DispatcherTimer wheelMotion = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(15) };
    private BookPackage? book;
    private CancellationToken token;
    private double[] heights = [];
    private double[] offsets = [];
    private bool queued;
    private bool loading;
    private int? requested;
    private string? requestedAnchor;
    private double width;
    private double inset;
    private double zoom = 100;
    private double wheelPosition;
    private double wheelTarget;
    private int current = -1;

    internal event Action<int>? CurrentChanged;
    internal event Action<int>? PageRealized;
    internal event Action<int, string>? LinkClicked;
    internal event Action<Size>? SizeAvailable;

    internal FlowDocument? CurrentDocument => pages.GetValueOrDefault(current)?.Flow?.Document;
    internal double Zoom => zoom;
    internal int Current => current;
    private double ReadingOffset => canvas.VerticalOffset;
    private double ReadingViewportHeight => canvas.ViewportHeight > 0 ? canvas.ViewportHeight : ActualHeight;
    private double ReadingScrollableHeight => Math.Max(0, canvas.ExtentHeight - ReadingViewportHeight);

    internal BookStrip()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        CanContentScroll = true;
        PanningMode = PanningMode.VerticalOnly;
        Focusable = true;
        SetResourceReference(BackgroundProperty, "Panel");
        Content = canvas;
        canvas.OffsetChanged = Schedule;
        Loaded += (_, _) => Schedule();
        Unloaded += (_, _) => wheelMotion.Stop();
        ScrollChanged += (_, _) => Schedule();
        SizeChanged += (_, _) => Schedule();
        PreviewMouseDown += (_, _) => wheelMotion.Stop();
        wheelMotion.Tick += (_, _) => AdvanceWheel();
    }

    internal void Open(BookPackage package, CancellationToken lifetime)
    {
        book = package;
        token = lifetime;
        HorizontalScrollBarVisibility = package.Comic ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        heights = new double[package.Chapters.Count];
        offsets = new double[heights.Length + 1];
        ComputeOffsets();
        Schedule();
    }

    internal void SetInset(double value)
    {
        if (!double.IsFinite(value)) return;
        double next = Math.Max(0, value);
        if (Math.Abs(next - inset) < .5) return;
        double shift = next - inset;
        inset = next;
        if (book is null) return;
        ComputeOffsets();
        if (ReadingOffset > 2) ShiftView(shift);
        Schedule();
    }

    internal void SetZoom(double value)
    {
        value = Math.Clamp(value, 60, 245);
        if (Math.Abs(value - zoom) < .01) return;
        wheelMotion.Stop();
        int index = PartAt(ReadingOffset);
        double fraction = index >= 0 ? Math.Clamp((ReadingOffset - offsets[index]) / (offsets[index + 1] - offsets[index]), 0, 1) : 0;
        zoom = value;
        if (book is null) return;
        Reflow();
        if (index >= 0) canvas.SetVerticalOffset(offsets[index] + fraction * (offsets[index + 1] - offsets[index]));
        Schedule();
    }

    internal void GoTo(int index, string? anchor)
    {
        if (book is null || index < 0 || index >= heights.Length) return;
        wheelMotion.Stop();
        requested = index;
        requestedAnchor = anchor;
        MoveTo(index);
        Schedule();
    }

    internal void Release()
    {
        canvas.Children.Clear();
        wheelMotion.Stop();
        pages.Clear();
        failed.Clear();
        book = null;
        canvas.LayoutSize = new Size();
    }

    private void Schedule()
    {
        if (queued || !IsLoaded || book is null || token.IsCancellationRequested) return;
        queued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            queued = false;
            if (IsLoaded && book is not null && !token.IsCancellationRequested) Refresh();
        }));
    }

    private void Refresh()
    {
        double nextWidth = canvas.ViewportWidth > 1 ? canvas.ViewportWidth : ActualWidth;
        if (nextWidth <= 1 || heights.Length == 0) return;
        if (Math.Abs(width - nextWidth) >= 1)
        {
            int anchor = PartAt(ReadingOffset);
            double within = anchor >= 0 ? ReadingOffset - offsets[anchor] : 0;
            width = nextWidth;
            Reflow();
            if (anchor >= 0 && ReadingOffset > 2 && requested is null)
                ShiftView(offsets[anchor] + Math.Min(Math.Max(0, within), HeightOf(anchor) - 1) - ReadingOffset);
        }

        bool atBottom = ReadingScrollableHeight > 0 && ReadingOffset >= ReadingScrollableHeight - 1;
        int active = requested ?? (atBottom ? heights.Length - 1 : PartAt(ReadingOffset + Math.Min(76, ReadingViewportHeight * .18)));
        int first = PartAt(ReadingOffset - ReadingViewportHeight * .65);
        int last = PartAt(ReadingOffset + ReadingViewportHeight * 1.65);
        active = Math.Max(0, active);
        first = Math.Min(Math.Max(0, first), active);
        last = Math.Max(last, active);

        int[] wanted = Enumerable.Range(first, last - first + 1)
            .OrderBy(index => Math.Abs(index - active)).Take(MaximumViews).ToArray();
        var keep = wanted.ToHashSet();
        foreach (int index in pages.Keys.Where(index => !keep.Contains(index)).ToArray())
        {
            canvas.Children.Remove(pages[index].View);
            pages.Remove(index);
        }

        if (requested is int target && pages.ContainsKey(target))
        {
            MoveTo(target);
            requested = null;
            requestedAnchor = null;
        }

        if (current != active)
        {
            current = active;
            CurrentChanged?.Invoke(active);
        }
        if (loading) return;
        long imageBytes = pages.Values.Sum(page => page.ImageBytes);
        int visibleFirst = PartAt(ReadingOffset);
        int visibleLast = PartAt(ReadingOffset + ReadingViewportHeight);
        foreach (int index in wanted)
        {
            if (pages.ContainsKey(index) || failed.Contains(index)) continue;
            if (imageBytes >= MaximumImageBytes && index != requested && (index < visibleFirst || index > visibleLast)) continue;
            _ = Load(index);
            break;
        }
    }

    private async Task Load(int index)
    {
        BookPackage? package = book;
        if (package is null) return;
        loading = true;
        try
        {
            BookPackage.Content content = await Task.Run(() => package.Read(index, token), token);
            token.ThrowIfCancellationRequested();
            if (book != package) return;
            if (package.Comic)
            {
                BitmapSource image = content.Images.Values.FirstOrDefault()
                    ?? throw new InvalidOperationException("无法显示此页图像。");
                var view = new Image { Source = image, Stretch = Stretch.Uniform, SnapsToDevicePixels = true };
                System.Windows.Automation.AutomationProperties.SetName(view, package.Chapters[index].Title);
                Add(index, new Page(view, null, image));
            }
            else
            {
                var flow = NativeMarkup.Render(content.Markup, content.Images, href => LinkClicked?.Invoke(index, href));
                var padding = new Thickness(30, 13, 30, 11);
                flow.Document.PagePadding = padding;
                var view = new RichTextBox(flow.Document)
                {
                    IsReadOnly = true, IsReadOnlyCaretVisible = false, BorderThickness = new Thickness(0),
                    IsDocumentEnabled = true, Background = Brushes.Transparent, Padding = padding,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    AcceptsTab = false
                };
                view.SetResourceReference(ForegroundProperty, "Ink");
                view.PreviewMouseWheel += (_, args) =>
                {
                    if (args.Handled) return;
                    if (Keyboard.Modifiers == ModifierKeys.Control) return;
                    ScrollWheel(args.Delta);
                    args.Handled = true;
                };
                Add(index, new Page(view, flow, null));
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (!token.IsCancellationRequested && book == package)
            {
                failed.Add(index);
                var label = new TextBlock
                {
                    Text = package.Chapters[index].Title + Environment.NewLine + error.Message,
                    Margin = new Thickness(30, 14, 30, 14), TextWrapping = TextWrapping.Wrap
                };
                label.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                Add(index, new Page(label, null, null));
            }
        }
        finally
        {
            loading = false;
            Schedule();
        }
    }

    private void Add(int index, Page page)
    {
        int anchor = PartAt(ReadingOffset);
        double before = anchor >= 0 ? offsets[anchor] : 0;
        pages[index] = page;
        canvas.Children.Add(page.View);
        Measure(index, page);
        ComputeOffsets();
        if (index < anchor && requested is null && ReadingOffset > 2)
            ShiftView(offsets[anchor] - before);

        if (index == 0)
        {
            Size size = page.Image is { } image
                ? new Size(image.Width, image.Height)
                : new Size(760, Math.Clamp(HeightOf(index), 445, 760));
            SizeAvailable?.Invoke(size);
        }
        PageRealized?.Invoke(index);
    }

    private void Reflow()
    {
        if (width <= 1) return;
        Array.Clear(heights);
        foreach (var page in pages) Measure(page.Key, page.Value);
        ComputeOffsets();
    }

    private void Measure(int index, Page page)
    {
        double scale = zoom / 100;
        if (page.Image is { } image)
        {
            double idealWidth = Math.Max(1, Math.Min(width - 14, ComicWidth) * scale);
            page.View.Width = idealWidth;
            page.View.Height = page.View.Width * image.Height / image.Width;
        }
        else
        {
            double outerWidth = Math.Max(1, Math.Min(width - 8, TextWidth));
            page.View.Width = outerWidth / scale;
            page.View.LayoutTransform = scale == 1 ? Transform.Identity : new ScaleTransform(scale, scale);
            if (page.Flow is { } flow)
                NativeMarkup.FitImages(flow, outerWidth + 20, zoom);
        }
        double available = page.Image is null ? width : Math.Max(width, page.View.Width);
        page.View.Measure(new Size(Math.Max(1, available), double.PositiveInfinity));
        heights[index] = Math.Max(page.Image is null ? 56 : 1, page.View.DesiredSize.Height);
    }

    private void ComputeOffsets()
    {
        offsets[0] = inset;
        for (int index = 0; index < heights.Length; index++)
            offsets[index + 1] = offsets[index] + HeightOf(index) + (book?.Comic == true ? ComicGap : 0);
        double canvasWidth = book?.Comic == true ? Math.Max(width, Math.Min(width - 14, ComicWidth) * zoom / 100 + 10) : width;
        canvas.LayoutSize = new Size(Math.Max(0, canvasWidth), offsets[^1] + (book?.Comic == true ? 6 : 15));
        foreach (var entry in pages)
        {
            Page page = entry.Value;
            Canvas.SetTop(page.View, offsets[entry.Key]);
            Canvas.SetLeft(page.View, Math.Max(0, (canvasWidth - page.View.DesiredSize.Width) * .5));
        }
    }

    private double HeightOf(int index)
        => heights[index] > 0 ? heights[index] : book?.Comic == true ? Math.Clamp(width * 1.38, 360, 1460) : 460 * zoom / 100;

    private int PartAt(double offset)
    {
        if (heights.Length == 0) return -1;
        int match = Array.BinarySearch(offsets, Math.Max(0, offset));
        return Math.Clamp(match >= 0 ? match : ~match - 1, 0, heights.Length - 1);
    }

    private void MoveTo(int index)
    {
        double top = offsets[index];
        if (requestedAnchor is { } anchor && pages.GetValueOrDefault(index) is { Flow: { } flow } page
            && flow.Anchors.TryGetValue(anchor, out var target) && target is TextElement element)
        {
            page.View.UpdateLayout();
            var start = element.ContentStart.GetNextInsertionPosition(LogicalDirection.Forward) ?? element.ContentStart;
            var rect = start.GetCharacterRect(LogicalDirection.Forward);
            if (!rect.IsEmpty) top += Math.Max(0, rect.Top * zoom / 100 - 12);
        }
        canvas.SetVerticalOffset(index == 0 && requestedAnchor is null ? 0 : top);
    }

    private void ScrollWheel(int delta)
    {
        if (requested is not null) { requested = null; requestedAnchor = null; }
        int lines = SystemParameters.WheelScrollLines;
        double amount = lines < 0 ? ReadingViewportHeight * .86 : Math.Min(24, lines) * 32;
        double distance = delta / 120d * amount;
        if (!Theme.Motion)
        {
            canvas.SetVerticalOffset(ReadingOffset - distance);
            return;
        }
        if (!wheelMotion.IsEnabled) wheelTarget = wheelPosition = ReadingOffset;
        wheelTarget = Math.Clamp(wheelTarget - distance, 0, ReadingScrollableHeight);
        wheelMotion.Start();
    }

    private void AdvanceWheel()
    {
        wheelTarget = Math.Clamp(wheelTarget, 0, ReadingScrollableHeight);
        double distance = wheelTarget - wheelPosition;
        if (Math.Abs(distance) <= .75)
        {
            wheelMotion.Stop();
            canvas.SetVerticalOffset(wheelTarget);
            return;
        }
        wheelPosition += distance * .27;
        canvas.SetVerticalOffset(wheelPosition);
    }

    private void ShiftView(double distance)
    {
        if (wheelMotion.IsEnabled)
        {
            wheelPosition += distance;
            wheelTarget += distance;
        }
        canvas.SetVerticalOffset(ReadingOffset + distance);
    }

    protected override void OnMouseWheel(MouseWheelEventArgs args)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control) return;
        ScrollWheel(args.Delta);
        args.Handled = true;
    }

    private sealed class BookCanvas : Canvas, IScrollInfo
    {
        private Size extent;
        private Size viewport;
        private Point offset;

        internal Action? OffsetChanged { get; set; }
        internal Size LayoutSize
        {
            set
            {
                if (value == extent) return;
                extent = value;
                Move(HorizontalOffset, VerticalOffset);
                ScrollOwner?.InvalidateScrollInfo();
            }
        }
        public ScrollViewer? ScrollOwner { get; set; }
        public bool CanHorizontallyScroll { get; set; }
        public bool CanVerticallyScroll { get; set; }
        public double ExtentWidth => extent.Width;
        public double ExtentHeight => extent.Height;
        public double ViewportWidth => viewport.Width;
        public double ViewportHeight => viewport.Height;
        public double HorizontalOffset => offset.X;
        public double VerticalOffset => offset.Y;

        protected override Size MeasureOverride(Size constraint)
        {
            base.MeasureOverride(constraint);
            var available = new Size(double.IsFinite(constraint.Width) ? constraint.Width : 0,
                double.IsFinite(constraint.Height) ? constraint.Height : 0);
            if (available != viewport)
            {
                viewport = available;
                Move(HorizontalOffset, VerticalOffset);
                ScrollOwner?.InvalidateScrollInfo();
                OffsetChanged?.Invoke();
            }
            return available;
        }

        protected override Size ArrangeOverride(Size area)
        {
            foreach (UIElement child in InternalChildren)
                child.Arrange(new Rect(Math.Max(0, GetLeft(child)) - HorizontalOffset,
                    Math.Max(0, GetTop(child)) - VerticalOffset, child.DesiredSize.Width, child.DesiredSize.Height));
            return area;
        }

        private void Move(double x, double y)
        {
            var point = new Point(CanHorizontallyScroll && !double.IsNaN(x) ? Math.Clamp(x, 0, Math.Max(0, ExtentWidth - ViewportWidth)) : 0,
                CanVerticallyScroll && !double.IsNaN(y) ? Math.Clamp(y, 0, Math.Max(0, ExtentHeight - ViewportHeight)) : 0);
            if (point == offset) return;
            offset = point;
            InvalidateArrange();
            ScrollOwner?.InvalidateScrollInfo();
            OffsetChanged?.Invoke();
        }

        public void SetHorizontalOffset(double value) => Move(value, VerticalOffset);
        public void SetVerticalOffset(double value) => Move(HorizontalOffset, value);
        public void LineUp() => SetVerticalOffset(VerticalOffset - 32);
        public void LineDown() => SetVerticalOffset(VerticalOffset + 32);
        public void LineLeft() => SetHorizontalOffset(HorizontalOffset - 32);
        public void LineRight() => SetHorizontalOffset(HorizontalOffset + 32);
        public void PageUp() => SetVerticalOffset(VerticalOffset - ViewportHeight);
        public void PageDown() => SetVerticalOffset(VerticalOffset + ViewportHeight);
        public void PageLeft() => SetHorizontalOffset(HorizontalOffset - ViewportWidth);
        public void PageRight() => SetHorizontalOffset(HorizontalOffset + ViewportWidth);
        public void MouseWheelUp() => SetVerticalOffset(VerticalOffset - 96);
        public void MouseWheelDown() => SetVerticalOffset(VerticalOffset + 96);
        public void MouseWheelLeft() => SetHorizontalOffset(HorizontalOffset - 96);
        public void MouseWheelRight() => SetHorizontalOffset(HorizontalOffset + 96);

        public Rect MakeVisible(Visual visual, Rect bounds)
        {
            if (bounds.IsEmpty || visual == this || !IsAncestorOf(visual)) return Rect.Empty;
            var target = visual.TransformToAncestor(this).TransformBounds(bounds);
            Point before = offset;
            if (target.Left < 0) SetHorizontalOffset(HorizontalOffset + target.Left);
            else if (target.Right > ViewportWidth) SetHorizontalOffset(HorizontalOffset + Math.Min(target.Left, target.Right - ViewportWidth));
            if (target.Top < 0) SetVerticalOffset(VerticalOffset + target.Top);
            else if (target.Bottom > ViewportHeight) SetVerticalOffset(VerticalOffset + Math.Min(target.Top, target.Bottom - ViewportHeight));
            target.Offset(before.X - HorizontalOffset, before.Y - VerticalOffset);
            target.Intersect(new Rect(viewport));
            return target;
        }
    }
}
