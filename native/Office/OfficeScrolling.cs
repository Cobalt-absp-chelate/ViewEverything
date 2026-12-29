using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Threading;

namespace ViewEverything.Native;

public sealed partial class OfficeView
{
    private readonly ScrollViewer scrolling = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Visible,
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        PanningMode = PanningMode.VerticalFirst,
        CanContentScroll = false,
        Focusable = true
    };
    private readonly ContinuousPagePanel continuous = new();
    private readonly DispatcherTimer wheel = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(16) };
    private DynamicDocumentPaginator? paginator;
    private bool fitWidth = true;
    private bool refreshQueued;
    private bool paginationPending;
    private int knownDocumentPages;
    private double? scrollTarget;
    private double? nextAnimatedOffset;
    private double zoom = 1;
    private double topInset;
    private Window? focusWindow;

    private int PageCount => model?.IsSlides == true ? model.Slides.Count : knownDocumentPages;

    public void SetTopInset(double dips)
    {
        double value = double.IsFinite(dips) ? Math.Clamp(dips, 0, 600) : 0;
        if (Math.Abs(value - topInset) < .01)
            return;
        var position = CapturePosition(0);
        topInset = value;
        Reflow(position);
    }

    private void SetupScrolling()
    {
        scrolling.Content = continuous;
        AutomationProperties.SetName(scrolling, "连续页面");
        scrolling.SizeChanged += (_, _) =>
        {
            if (fitWidth)
                Fit();
            else
                QueueRefresh();
        };
        scrolling.ScrollChanged += (_, e) =>
        {
            if (e.VerticalChange != 0 && scrollTarget.HasValue &&
                (nextAnimatedOffset is not double requested || Math.Abs(e.VerticalOffset - requested) > 2))
                StopWheel();
            if (e.VerticalChange != 0 || e.ExtentHeightChange != 0 ||
                e.ViewportHeightChange != 0 || e.ViewportWidthChange != 0)
                QueueRefresh();
        };
        scrolling.PreviewMouseWheel += OnWheel;
        scrolling.PreviewMouseLeftButtonDown += (_, _) =>
        {
            if (!scrolling.IsKeyboardFocusWithin)
                scrolling.Focus();
        };
        wheel.Tick += (_, _) => StepWheel();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
                QueueRefresh();
            else
                StopWheel();
        };
        Loaded += (_, _) =>
        {
            focusWindow = Window.GetWindow(this);
            if (focusWindow is not null)
                focusWindow.Activated += OwnerActivated;
            FocusReader();
        };
        Unloaded += (_, _) =>
        {
            ReleaseFocusWindow();
            StopWheel();
        };
    }

    private void OwnerActivated(object? sender, EventArgs args)
    {
        if (Keyboard.FocusedElement is null || Keyboard.FocusedElement == focusWindow)
            FocusReader();
    }

    private void FocusReader()
    {
        if (model is not null && IsVisible && focusWindow?.IsActive == true &&
            Keyboard.FocusedElement is not (TextBoxBase or ComboBox))
            scrolling.Focus();
    }

    private void ReleaseFocusWindow()
    {
        if (focusWindow is not null)
            focusWindow.Activated -= OwnerActivated;
        focusWindow = null;
    }

    private void AssignDocument(FlowDocument? document)
    {
        if (paginator is not null)
        {
            paginator.PaginationProgress -= OnPaginationProgress;
            paginator.PaginationCompleted -= OnPaginationCompleted;
            paginator.IsBackgroundPaginationEnabled = false;
        }
        continuous.ClearPages();
        paginator = document is null ? null : ((IDocumentPaginatorSource)document).DocumentPaginator as DynamicDocumentPaginator;
        knownDocumentPages = paginator is null ? 0 : Math.Max(1, paginator.PageCount);
        if (paginator is null)
            return;
        paginator.PaginationProgress += OnPaginationProgress;
        paginator.PaginationCompleted += OnPaginationCompleted;
        paginator.IsBackgroundPaginationEnabled = true;
    }

    private void OnPaginationProgress(object? source, PaginationProgressEventArgs args) => QueuePagination();
    private void OnPaginationCompleted(object? source, EventArgs args) => QueuePagination();

    private void QueuePagination()
    {
        if (disposed)
            return;
        paginationPending = true;
        QueueRefresh();
    }

    private Size PageDimensions(int index) => model?.IsSlides == true ? model.Slides[index].Size : model?.Page ?? default;

    private void Reflow(ViewPosition? position = null)
    {
        if (model is null || disposed)
            return;
        StopWheel();
        continuous.LayoutPages(PageCount, PageDimensions, CreatePage, zoom, topInset);
        if (position is { } anchor && continuous.Count > 0)
        {
            int index = Math.Clamp(anchor.Index, 0, continuous.Count - 1);
            var page = continuous.Page(index, ViewportWidth);
            scrolling.ScrollToVerticalOffset(page.Top + anchor.Vertical * page.Height - anchor.ClientY);
            scrolling.ScrollToHorizontalOffset(page.Left + anchor.Horizontal * page.Width - anchor.ClientX);
        }
        QueueRefresh();
    }

    private FrameworkElement CreatePage(int index)
    {
        if (model is { IsSlides: true } office)
            return SlideCanvas(office.Slides[index]);
        Size page = PageDimensions(index);
        return new DocumentPageView
        {
            Width = page.Width,
            Height = page.Height,
            PageNumber = index,
            DocumentPaginator = paginator
        };
    }

    private void QueueRefresh()
    {
        if (refreshQueued || disposed)
            return;
        refreshQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            refreshQueued = false;
            if (disposed || model is null || !IsVisible)
                return;
            if (paginationPending)
            {
                paginationPending = false;
                if (paginator is not null)
                    knownDocumentPages = Math.Max(paginator.IsPageCountValid ? 1 : knownDocumentPages, paginator.PageCount);
                if (continuous.Count != PageCount)
                    continuous.LayoutPages(PageCount, PageDimensions, CreatePage, zoom, topInset);
            }
            continuous.Refresh(scrolling.VerticalOffset, scrolling.ViewportHeight);
            int before = slide;
            slide = ActivePage();
            UpdateCaption();
            if (before != slide)
            {
                UpdateNaturalSize(PageDimensions(slide));
                if (model.IsSlides && selection is null)
                    RefreshEditor(selectFirst: false);
            }
        });
    }

    private int ActivePage()
    {
        if (continuous.Count == 0)
            return 0;
        double y = scrolling.VerticalOffset;
        if (y <= .5)
            return 0;
        if (scrolling.ScrollableHeight > 0 && scrolling.ScrollableHeight - y <= 1)
            return continuous.Count - 1;
        int page = continuous.PageAt(y);
        double height = continuous.Page(page, ViewportWidth).Height;
        return Math.Max(0, continuous.PageAt(y + Math.Min(scrolling.ViewportHeight * .32, height * .35)));
    }

    private ViewPosition? CapturePosition(double clientY, double? clientX = null)
    {
        if (continuous.Count == 0 || (scrolling.VerticalOffset <= .01 && clientY == 0))
            return null;
        double x = clientX ?? ViewportWidth / 2;
        double offset = scrolling.VerticalOffset + clientY;
        int index = continuous.PageAt(offset);
        Rect page = continuous.Page(index, ViewportWidth);
        return new ViewPosition(index, (offset - page.Top) / page.Height,
            (scrolling.HorizontalOffset + x - page.Left) / page.Width, x, clientY);
    }

    private double ViewportWidth => scrolling.ViewportWidth > 0
        ? scrolling.ViewportWidth : Math.Max(0, scrolling.ActualWidth - SystemParameters.VerticalScrollBarWidth);

    private void Fit()
    {
        fitWidth = true;
        if (model is null || PageCount == 0)
            return;
        double available = Math.Max(20, scrolling.ActualWidth - SystemParameters.VerticalScrollBarWidth - 2 * ContinuousPagePanel.Side);
        double width = model.IsSlides ? model.Slides.Max(page => page.Size.Width) : model.Page.Width;
        double scale = Math.Clamp(available / width, .035, 2);
        if (continuous.Count > 0 && Math.Abs(scale - zoom) < .001)
            return;
        var position = CapturePosition(0);
        zoom = scale;
        Reflow(position);
    }

    private void ChangeZoom(double factor, Point? cursor = null)
    {
        if (model is null || continuous.Count == 0)
            return;
        fitWidth = false;
        double scale = Math.Clamp(zoom * factor, .035, 4);
        if (Math.Abs(scale - zoom) < .001)
            return;
        var position = CapturePosition(cursor?.Y ?? scrolling.ViewportHeight / 2, cursor?.X);
        zoom = scale;
        Reflow(position);
    }

    private void OnWheel(object sender, MouseWheelEventArgs e)
    {
        if (model is null || e.Delta == 0)
            return;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            ChangeZoom(Math.Pow(1.16, e.Delta / 120d), e.GetPosition(scrolling));
        else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) && scrolling.ScrollableWidth > 0)
            scrolling.ScrollToHorizontalOffset(scrolling.HorizontalOffset - e.Delta);
        else
        {
            int lines = SystemParameters.WheelScrollLines;
            double amount = lines < 0 ? Math.Max(32, scrolling.ViewportHeight * .88) : Math.Min(360, lines * 36);
            ScrollBy(-e.Delta / 120d * amount);
        }
        e.Handled = true;
    }

    private void ScrollBy(double delta) => AnimateScroll((scrollTarget ?? scrolling.VerticalOffset) + delta);

    private void AnimateScroll(double destination)
    {
        if(!Theme.Motion){StopWheel();scrolling.ScrollToVerticalOffset(destination);return;}
        scrollTarget = Math.Clamp(destination, 0, scrolling.ScrollableHeight);
        if (!wheel.IsEnabled)
            wheel.Start();
    }

    private void StepWheel()
    {
        if (scrollTarget is not double target || disposed)
        {
            StopWheel();
            return;
        }
        target = Math.Min(target, scrolling.ScrollableHeight);
        double offset = scrolling.VerticalOffset;
        double distance = target - offset;
        if (Math.Abs(distance) <= 2)
        {
            scrolling.ScrollToVerticalOffset(target);
            StopWheel();
            return;
        }
        nextAnimatedOffset = offset + distance * .34;
        scrolling.ScrollToVerticalOffset(nextAnimatedOffset.Value);
    }

    private void StopWheel()
    {
        wheel.Stop();
        scrollTarget = null;
        nextAnimatedOffset = null;
    }

    private void UpdateNaturalSize(Size size)
    {
        if (size.IsEmpty || size.Width <= 0 || size.Height <= 0 || NaturalPageSize == size)
            return;
        NaturalPageSize = size;
        PageSizeAvailable?.Invoke(size);
    }

    private void UpdateCaption()
    {
        if (disposed)
            return;
        int total = PageCount;
        bool more = paginator is { IsPageCountValid: false };
        caption.Text = total <= 0 ? "" : $"{Math.Min(slide + 1, total):N0} / {total:N0}{(more ? "+" : "")}   ·   {zoom:P0}";
        edit.IsEnabled = !saving && model?.Texts.Count > 0;
        undoButton.IsEnabled = !saving && undo.Count > 0;
        redoButton.IsEnabled = !saving && redo.Count > 0;
        saveButton.IsEnabled = !saving && model is not null;
        printButton.IsEnabled = !saving && model is not null && total > 0;
    }

    private readonly record struct ViewPosition(int Index, double Vertical, double Horizontal, double ClientX, double ClientY);
}
