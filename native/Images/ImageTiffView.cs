using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ViewEverything.Native;

public sealed partial class ImageView
{
    private readonly ImageCanvas singleCanvas = new();
    private ImageCanvas canvas => tiffPages.ContentAt(frame) as ImageCanvas ?? singleCanvas;
    private readonly ContinuousPagePanel tiffPages = new();
    private readonly ScrollViewer tiffScroll = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Visible,
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        PanningMode = PanningMode.VerticalFirst,
        Focusable = true
    };
    private readonly DispatcherTimer tiffWheel = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(16) };
    private bool tiffMode;
    private bool tiffFit = true;
    private bool tiffRefreshQueued;
    private double tiffScale = 1;
    private double tiffInset;
    private double? tiffDestination;
    private double? tiffExpectedOffset;
    private int? tiffExplicitPage;
    private Point? tiffDragStart;
    private Point tiffOffsetsAtDrag;
    private Window? tiffWindow;

    private void SetupTiff()
    {
        tiffScroll.Content = tiffPages;
        AutomationProperties.SetName(tiffScroll, "连续 TIFF 页面");
        tiffScroll.SizeChanged += (_, _) => { if (tiffFit) FitImage(); else QueueTiffRefresh(); };
        tiffScroll.ScrollChanged += (_, e) =>
        {
            if (e.VerticalChange != 0 && tiffDestination.HasValue &&
                (tiffExpectedOffset is not double expected || Math.Abs(e.VerticalOffset - expected) > 2))
                StopTiffWheel();
            if (e.VerticalChange != 0 || e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0 || e.ViewportWidthChange != 0)
                QueueTiffRefresh();
        };
        tiffScroll.PreviewMouseWheel += (_, e) =>
        {
            if (e.Delta == 0)
                return;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
                SetTiffZoom(tiffScale * Math.Pow(1.17, e.Delta / 120.0), e.GetPosition(tiffScroll));
            else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) && tiffScroll.ScrollableWidth > 0)
                tiffScroll.ScrollToHorizontalOffset(tiffScroll.HorizontalOffset - e.Delta);
            else
            {
                int lines = SystemParameters.WheelScrollLines;
                double distance = lines < 0 ? tiffScroll.ViewportHeight * .88 : Math.Min(360, lines * 36);
                TiffScrollBy(-distance * e.Delta / 120.0);
            }
            e.Handled = true;
        };
        tiffScroll.PreviewMouseDown += StartTiffPan;
        tiffScroll.PreviewMouseMove += MoveTiffPan;
        tiffScroll.PreviewMouseUp += (_, e) =>
        {
            if (tiffDragStart.HasValue && e.ChangedButton is MouseButton.Left or MouseButton.Middle)
            {
                FinishTiffPan();
                e.Handled = true;
            }
        };
        tiffScroll.LostMouseCapture += (_, _) => tiffDragStart = null;
        tiffWheel.Tick += (_, _) => StepTiffWheel();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) QueueTiffRefresh(); else StopTiffWheel();
        };
        Loaded += (_, _) =>
        {
            tiffWindow = Window.GetWindow(this);
            if (tiffWindow is not null)
                tiffWindow.Activated += FocusTiffOnActivation;
        };
        Unloaded += (_, _) =>
        {
            ReleaseTiffWindow();
            StopTiffWheel();
        };
    }

    private void FocusTiffOnActivation(object? sender, EventArgs args)
    {
        if (Keyboard.FocusedElement is null || Keyboard.FocusedElement == tiffWindow)
            FocusTiff();
    }

    private void FocusTiff()
    {
        if (tiffMode && tiffWindow?.IsActive == true && IsVisible &&
            Keyboard.FocusedElement is not (TextBox or ComboBox))
            tiffScroll.Focus();
    }

    private void ReleaseTiffWindow()
    {
        if (tiffWindow is not null)
            tiffWindow.Activated -= FocusTiffOnActivation;
        tiffWindow = null;
    }

    private void SetImageInset(double dips)
    {
        if (Math.Abs(dips - tiffInset) < .5)
            return;
        var position = TiffPosition(0);
        tiffInset = Math.Max(0, dips);
        LayoutTiff(position);
    }

    private EditState StateAt(int index) => history.TryGetValue(index, out var edits)
        ? edits.Current : new EditState(document!.Pictures[index].Bitmap, []);

    private FrameEdits EnsureFrame(int index)
    {
        if (!history.TryGetValue(index, out var edits))
        {
            edits = new FrameEdits(StateAt(index));
            history.Add(index, edits);
        }
        return edits;
    }

    private Size TiffSize(int index)
    {
        var bitmap = StateAt(index).Bitmap;
        return new Size(bitmap.PixelWidth, bitmap.PixelHeight);
    }

    private FrameworkElement TiffCanvas(int index)
    {
        var page = new ImageCanvas
        {
            Tool = singleCanvas.Tool,
            MarkColor = singleCanvas.MarkColor,
            MarkWidth = singleCanvas.MarkWidth / Math.Min(1, tiffScale),
            AllowEditing = !preview && !busy
        };
        page.UsePageLayout();
        page.InsetChanged += SetImageInset;
        BindCanvas(page, index);
        page.PreviewMouseDown += (_, _) => ActivateTiffPage(index, true);
        var state = StateAt(index);
        page.Width = state.Bitmap.PixelWidth;
        page.Height = state.Bitmap.PixelHeight;
        page.Update(state.Bitmap, state.Marks, false);
        AutomationProperties.SetName(page, $"TIFF 第 {index + 1} 页");
        return page;
    }

    private void BindCanvas(ImageCanvas view, int? index = null)
    {
        view.Changed += () =>
        {
            if (index is null || frame == index)
                UpdateCommands();
        };
        view.MarkAdded += mark => EditPage(() => AddMark(mark));
        view.MarkMoved += (selected, mark) => EditPage(() => ChangeMark(selected, mark));
        view.MarkDeleted += selected => EditPage(() => ChangeMark(selected, null));
        view.TextRequested += point => EditPage(() => AddText(point));
        view.SignatureRequested += point => EditPage(() => AddSignature(point));
        view.AlphaRequested += (point, all) => EditPage(() => InstantAlpha(point, all));

        void EditPage(Action edit)
        {
            if (index is int page)
                ActivateTiffPage(page, true);
            edit();
        }
    }

    private void ActivateTiffPage(int index, bool explicitPosition = false)
    {
        if (!tiffMode || document is null || busy || index < 0 || index >= document.Pictures.Count)
            return;
        if (explicitPosition)
            tiffExplicitPage = index;
        if (frame != index)
        {
            canvas.ClearSelection();
            frame = index;
            EnsureFrame(frame);
            materialized = null;
            materializedState = null;
        }
        HighlightTiffPage();
        UpdateCommands();
    }

    private void HighlightTiffPage()
    {
        Brush? accent = !preview && markup.Visibility == Visibility.Visible ? TryFindResource("Accent") as Brush : null;
        foreach (var page in tiffPages.RealizedContent.OfType<ImageCanvas>())
            page.SetPageAccent(ReferenceEquals(page, canvas) ? accent : null);
    }

    private void DisplayTiff(bool reset)
    {
        if (Current is not { } state)
            return;
        bool changedSize = canvas.Width != state.Bitmap.PixelWidth || canvas.Height != state.Bitmap.PixelHeight;
        if (tiffPages.ContentAt(frame) is ImageCanvas page)
        {
            page.Width = state.Bitmap.PixelWidth;
            page.Height = state.Bitmap.PixelHeight;
            page.Update(state.Bitmap, state.Marks, reset);
        }
        if (changedSize)
        {
            if (tiffFit)
                FitTiff(force: true);
            else
                LayoutTiff(TiffPosition(0));
        }
        else
            QueueTiffRefresh();
    }

    private void LayoutTiff(TiffAnchor? position = null)
    {
        if (document is null || !tiffMode)
            return;
        StopTiffWheel();
        tiffPages.LayoutPages(document.Pictures.Count, TiffSize, TiffCanvas, tiffScale, tiffInset);
        foreach (var page in tiffPages.RealizedContent.OfType<ImageCanvas>())
            page.MarkWidth = singleCanvas.MarkWidth / Math.Min(1, tiffScale);
        if (position is { } anchor)
        {
            var page = tiffPages.Page(anchor.Index, TiffViewportWidth);
            tiffScroll.ScrollToVerticalOffset(page.Top + anchor.Y * page.Height - anchor.Pointer.Y);
            tiffScroll.ScrollToHorizontalOffset(page.Left + anchor.X * page.Width - anchor.Pointer.X);
        }
        QueueTiffRefresh();
    }

    private void QueueTiffRefresh()
    {
        if (disposed || !tiffMode || tiffRefreshQueued)
            return;
        tiffRefreshQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            tiffRefreshQueued = false;
            if (disposed || document is null || !IsVisible || tiffPages.Count == 0)
                return;
            double top = tiffScroll.VerticalOffset, height = tiffScroll.ViewportHeight;
            tiffPages.Refresh(top, height);
            if (!busy)
            {
                int first = tiffPages.PageAt(top);
                int last = tiffPages.PageAt(top + height);
                int active = tiffPages.PageAt(top + Math.Min(height * .34, tiffPages.Page(first, TiffViewportWidth).Height * .35));
                if (top < 1) active = 0;
                else if (tiffScroll.ScrollableHeight > 0 && tiffScroll.ScrollableHeight - top < 1) active = tiffPages.Count - 1;
                if (tiffExplicitPage is int choice && choice >= first && choice <= last)
                    active = choice;
                else
                    tiffExplicitPage = null;
                if (!canvas.IsMouseCaptured)
                    ActivateTiffPage(active);
            }
            UpdateCommands();
        });
    }

    private TiffAnchor? TiffPosition(double y, double? x = null)
    {
        if (tiffPages.Count == 0 || y == 0 && tiffScroll.VerticalOffset < .01)
            return null;
        var pointer = new Point(x ?? TiffViewportWidth / 2, y);
        double screenY = tiffScroll.VerticalOffset + y;
        int index = tiffPages.PageAt(screenY);
        var page = tiffPages.Page(index, TiffViewportWidth);
        return new TiffAnchor(index, (pointer.X + tiffScroll.HorizontalOffset - page.Left) / page.Width,
            (screenY - page.Top) / page.Height, pointer);
    }

    private double TiffViewportWidth => tiffScroll.ViewportWidth > 0 ? tiffScroll.ViewportWidth :
        Math.Max(0, tiffScroll.ActualWidth - SystemParameters.VerticalScrollBarWidth);

    private void FitImage()
    {
        if (!tiffMode)
        {
            canvas.Fit();
            return;
        }
        tiffFit = true;
        FitTiff();
    }

    private void FitTiff(bool force = false)
    {
        if (document is null)
            return;
        double width = Enumerable.Range(0, document.Pictures.Count).Max(index => TiffSize(index).Width);
        double space = Math.Max(20, tiffScroll.ActualWidth - SystemParameters.VerticalScrollBarWidth - 2 * ContinuousPagePanel.Side);
        double target = Math.Clamp(space / width, .002, 2);
        if (force || tiffPages.Count == 0 || Math.Abs(tiffScale - target) > .0001)
        {
            var position = TiffPosition(0);
            tiffScale = target;
            LayoutTiff(position);
        }
    }

    private void ActualImagePixels()
    {
        if (tiffMode)
            SetTiffZoom(1 / VisualTreeHelper.GetDpi(tiffScroll).DpiScaleX);
        else
            canvas.ActualPixels();
    }

    private void StepImageZoom(int direction)
    {
        if (tiffMode)
            SetTiffZoom(tiffScale * Math.Pow(1.25, direction));
        else
            canvas.StepZoom(direction);
    }

    private void SetTiffZoom(double scale, Point? cursor = null)
    {
        var position = TiffPosition(cursor?.Y ?? tiffScroll.ViewportHeight / 2, cursor?.X);
        tiffFit = false;
        tiffScale = Math.Clamp(scale, .002, 18);
        LayoutTiff(position);
    }

    private void StartTiffPan(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle && (e.ChangedButton != MouseButton.Left ||
            singleCanvas.Tool != ImageTool.Pan && !Keyboard.Modifiers.HasFlag(ModifierKeys.Control)))
            return;
        var pointer = e.GetPosition(tiffScroll);
        if (pointer.X >= TiffViewportWidth || pointer.Y >= tiffScroll.ViewportHeight)
            return;
        StopTiffWheel();
        tiffExplicitPage = null;
        ActivateTiffPage(tiffPages.PageAt(tiffScroll.VerticalOffset + pointer.Y));
        tiffDragStart = pointer;
        tiffOffsetsAtDrag = new Point(tiffScroll.HorizontalOffset, tiffScroll.VerticalOffset);
        tiffScroll.Focus();
        tiffScroll.CaptureMouse();
        e.Handled = true;
    }

    private void MoveTiffPan(object sender, MouseEventArgs e)
    {
        if (tiffDragStart is not { } start)
            return;
        var distance = e.GetPosition(tiffScroll) - start;
        tiffScroll.ScrollToVerticalOffset(tiffOffsetsAtDrag.Y - distance.Y);
        tiffScroll.ScrollToHorizontalOffset(tiffOffsetsAtDrag.X - distance.X);
        e.Handled = true;
    }

    private void FinishTiffPan()
    {
        tiffDragStart = null;
        if (tiffScroll.IsMouseCaptured)
            tiffScroll.ReleaseMouseCapture();
    }

    private void TiffScrollBy(double distance) => SetTiffDestination((tiffDestination ?? tiffScroll.VerticalOffset) + distance);

    private void SetTiffDestination(double distance)
    {
        if(!Theme.Motion){StopTiffWheel();tiffScroll.ScrollToVerticalOffset(distance);return;}
        tiffDestination = Math.Clamp(distance, 0, tiffScroll.ScrollableHeight);
        if (!tiffWheel.IsEnabled)
            tiffWheel.Start();
    }

    private void StepTiffWheel()
    {
        if (tiffDestination is not double target || disposed)
        {
            StopTiffWheel();
            return;
        }
        double offset = tiffScroll.VerticalOffset;
        double distance = Math.Min(target, tiffScroll.ScrollableHeight) - offset;
        if (Math.Abs(distance) <= 2)
        {
            tiffScroll.ScrollToVerticalOffset(offset + distance);
            StopTiffWheel();
            return;
        }
        tiffExpectedOffset = offset + distance * .34;
        tiffScroll.ScrollToVerticalOffset(tiffExpectedOffset.Value);
    }

    private void StopTiffWheel()
    {
        tiffWheel.Stop();
        tiffDestination = null;
        tiffExpectedOffset = null;
    }

    private bool TiffKey(Key key)
    {
        switch (key)
        {
            case Key.Up: TiffScrollBy(-40); return true;
            case Key.Down: TiffScrollBy(40); return true;
            case Key.PageUp: TiffScrollBy(-tiffScroll.ViewportHeight * .9); return true;
            case Key.PageDown: TiffScrollBy(tiffScroll.ViewportHeight * .9); return true;
            case Key.Home: SetTiffDestination(0); return true;
            case Key.End: SetTiffDestination(tiffScroll.ScrollableHeight); return true;
            default: return false;
        }
    }

    private readonly record struct TiffAnchor(int Index, double X, double Y, Point Pointer);
}
