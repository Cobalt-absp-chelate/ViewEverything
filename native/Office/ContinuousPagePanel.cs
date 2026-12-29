using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ViewEverything.Native;

/// <summary>Positions nearby pages without creating visuals for the rest of the document.</summary>
internal sealed class ContinuousPagePanel : Panel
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
        foreach (var (index, child) in realized)
        {
            if (index < count)
                ScalePage(child, pages[index], scale);
        }
        InvalidateMeasure();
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
        if (visual is Canvas root && root.Children.Count > 0 && root.Children[0] is System.Windows.Controls.Primitives.DocumentPageView page)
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
        width = Math.Max(pageWidth + 2 * Side, double.IsFinite(availableSize.Width) ? availableSize.Width : 0);
        return new Size(pages.Count == 0 ? 0 : width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var (index, visual) in realized)
        {
            Rect rect = Page(index, Math.Max(width, finalSize.Width));
            if (!rect.IsEmpty)
                visual.Arrange(rect);
        }
        return finalSize;
    }
}
