using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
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
    private sealed record Page(FrameworkElement View, NativeMarkup.Page? Flow, BitmapSource? Image)
    {
        internal long ImageBytes => Image is { } image ? Bytes(image)
            : Flow?.Images.Sum(child => child.Source is BitmapSource bitmap ? Bytes(bitmap) : 0) ?? 0;

        private static long Bytes(BitmapSource bitmap) => (long)bitmap.PixelWidth * bitmap.PixelHeight * 4;
    }

    private readonly Canvas canvas = new();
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

    internal BookStrip()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        CanContentScroll = false;
        PanningMode = PanningMode.VerticalOnly;
        Focusable = true;
        SetResourceReference(BackgroundProperty, "Panel");
        Content = canvas;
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
        if (VerticalOffset > 2) ShiftView(shift);
        Schedule();
    }

    internal void SetZoom(double value)
    {
        value = Math.Clamp(value, 60, 245);
        if (Math.Abs(value - zoom) < .01) return;
        wheelMotion.Stop();
        int index = PartAt(VerticalOffset);
        double fraction = index >= 0 ? Math.Clamp((VerticalOffset - offsets[index]) / (offsets[index + 1] - offsets[index]), 0, 1) : 0;
        zoom = value;
        if (book is null) return;
        Reflow();
        if (index >= 0) ScrollToVerticalOffset(offsets[index] + fraction * (offsets[index + 1] - offsets[index]));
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
        double nextWidth = ViewportWidth > 1 ? ViewportWidth : ActualWidth;
        if (nextWidth <= 1 || heights.Length == 0) return;
        if (Math.Abs(width - nextWidth) >= 1)
        {
            int anchor = PartAt(VerticalOffset);
            double within = anchor >= 0 ? VerticalOffset - offsets[anchor] : 0;
            width = nextWidth;
            Reflow();
            if (anchor >= 0 && VerticalOffset > 2 && requested is null)
                ShiftView(offsets[anchor] + Math.Min(Math.Max(0, within), HeightOf(anchor) - 1) - VerticalOffset);
        }

        bool atBottom = ScrollableHeight > 0 && VerticalOffset >= ScrollableHeight - 1;
        int active = requested ?? (atBottom ? heights.Length - 1 : PartAt(VerticalOffset + Math.Min(76, ViewportHeight * .18)));
        int first = PartAt(VerticalOffset - ViewportHeight * .65);
        int last = PartAt(VerticalOffset + ViewportHeight * 1.65);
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
        int visibleFirst = PartAt(VerticalOffset);
        int visibleLast = PartAt(VerticalOffset + ViewportHeight);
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
        int anchor = PartAt(VerticalOffset);
        double before = anchor >= 0 ? offsets[anchor] : 0;
        pages[index] = page;
        canvas.Children.Add(page.View);
        Measure(index, page);
        ComputeOffsets();
        if (index < anchor && requested is null && VerticalOffset > 2)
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
            offsets[index + 1] = offsets[index] + HeightOf(index);
        canvas.Height = offsets[^1] + (book?.Comic == true ? 6 : 15);
        double canvasWidth = book?.Comic == true ? Math.Max(width, Math.Min(width - 14, ComicWidth) * zoom / 100 + 10) : width;
        canvas.Width = Math.Max(0, canvasWidth);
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
        ScrollToVerticalOffset(index == 0 && requestedAnchor is null ? 0 : top);
    }

    private void ScrollWheel(int delta)
    {
        if (requested is not null) { requested = null; requestedAnchor = null; }
        int lines = SystemParameters.WheelScrollLines;
        double amount = lines < 0 ? ViewportHeight * .86 : Math.Min(24, lines) * 32;
        double distance = delta / 120d * amount;
        if (!Theme.Motion)
        {
            ScrollToVerticalOffset(VerticalOffset - distance);
            return;
        }
        if (!wheelMotion.IsEnabled) wheelTarget = wheelPosition = VerticalOffset;
        wheelTarget = Math.Clamp(wheelTarget - distance, 0, ScrollableHeight);
        wheelMotion.Start();
    }

    private void AdvanceWheel()
    {
        wheelTarget = Math.Clamp(wheelTarget, 0, ScrollableHeight);
        double distance = wheelTarget - wheelPosition;
        if (Math.Abs(distance) <= .75)
        {
            wheelMotion.Stop();
            ScrollToVerticalOffset(wheelTarget);
            return;
        }
        wheelPosition += distance * .27;
        ScrollToVerticalOffset(wheelPosition);
    }

    private void ShiftView(double distance)
    {
        if (wheelMotion.IsEnabled)
        {
            wheelPosition += distance;
            wheelTarget += distance;
        }
        ScrollToVerticalOffset(VerticalOffset + distance);
    }

    protected override void OnMouseWheel(MouseWheelEventArgs args)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control) return;
        ScrollWheel(args.Delta);
        args.Handled = true;
    }
}
