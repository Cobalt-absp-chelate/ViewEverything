using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ViewEverything.Native;

internal enum ImageTool { Pan, Select, Rectangle, Ellipse, Arrow, Ink, Text, Signature, Redact, Alpha }

internal sealed record ImageMark(ImageTool Tool, Point Start, Point End, Point[] Path,
    string Text, Color Color, double Width, double TextSize)
{
    internal void Draw(DrawingContext context, double dpi)
    {
        var color = ImageRaster.Frozen(new SolidColorBrush(Color));
        var line = ImageRaster.Frozen(new Pen(color, Width)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        });
        var box = new Rect(Start, End);
        switch (Tool)
        {
            case ImageTool.Rectangle:
                context.DrawRectangle(null, line, box);
                break;
            case ImageTool.Ellipse:
                context.DrawEllipse(null, line, new Point(box.X + box.Width / 2, box.Y + box.Height / 2),
                    box.Width / 2, box.Height / 2);
                break;
            case ImageTool.Redact:
                var opaque = new Rect(Math.Floor(box.Left), Math.Floor(box.Top),
                    Math.Ceiling(box.Right) - Math.Floor(box.Left), Math.Ceiling(box.Bottom) - Math.Floor(box.Top));
                context.PushGuidelineSet(new GuidelineSet([opaque.Left, opaque.Right], [opaque.Top, opaque.Bottom]));
                context.DrawRectangle(Brushes.Black, null, opaque);
                context.Pop();
                break;
            case ImageTool.Arrow:
                context.DrawLine(line, Start, End);
                var direction = End - Start;
                if (direction.Length > 0.1)
                {
                    direction.Normalize();
                    var head = direction * Math.Max(Width * 4, 12);
                    var wing = new Vector(-head.Y, head.X) * 0.55;
                    context.DrawLine(line, End, End - head + wing);
                    context.DrawLine(line, End, End - head - wing);
                }
                break;
            case ImageTool.Ink:
            case ImageTool.Signature:
                if (Path.Length == 1)
                {
                    context.DrawEllipse(color, null, Path[0], Width / 2, Width / 2);
                }
                else if (Path.Length > 1)
                {
                    var shape = new StreamGeometry();
                    using (var points = shape.Open())
                    {
                        bool start = true;
                        foreach (var point in Path)
                        {
                            if (double.IsNaN(point.X))
                            {
                                start = true;
                            }
                            else if (start)
                            {
                                points.BeginFigure(point, false, false);
                                start = false;
                            }
                            else
                            {
                                points.LineTo(point, true, false);
                            }
                        }
                    }
                    context.DrawGeometry(null, line, ImageRaster.Frozen(shape));
                }
                break;
            case ImageTool.Text:
                var label = new FormattedText(Text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    new Typeface("Segoe UI, Microsoft YaHei UI"), TextSize, color, dpi);
                context.DrawText(label, Start);
                break;
        }
    }

    internal ImageMark Move(Vector delta)
    {
        var translated = new Point[Path.Length];
        for (int i = 0; i < translated.Length; i++)
            translated[i] = Path[i] + delta;
        return this with { Start = Start + delta, End = End + delta, Path = translated };
    }

    internal Rect Bounds()
    {
        if (Tool == ImageTool.Text)
        {
            var label = new FormattedText(Text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI, Microsoft YaHei UI"), TextSize, Brushes.Black, 1);
            return new Rect(Start, new Size(label.Width, label.Height));
        }
        if (Path.Length > 0)
        {
            var points = new Rect(Path[0], Path[0]);
            foreach (var point in Path)
            {
                if (!double.IsNaN(point.X))
                    points.Union(point);
            }
            points.Inflate(Width / 2, Width / 2);
            return points;
        }
        var box = new Rect(Start, End);
        if (Tool != ImageTool.Redact)
            box.Inflate(Width / 2, Width / 2);
        return box;
    }
}

internal sealed class ImageCanvas : FrameworkElement
{
    private static readonly Brush Checker = MakeChecker();
    private static readonly Pen SelectionLine = ImageRaster.Frozen(new Pen(Brushes.White, 1) { DashStyle = DashStyles.Dash });
    private static readonly Pen SelectionShadow = ImageRaster.Frozen(new Pen(new SolidColorBrush(Color.FromArgb(230, 15, 26, 42)), 3));
    private static readonly Brush SelectionShade = ImageRaster.Frozen(new SolidColorBrush(Color.FromArgb(105, 12, 24, 35)));

    private BitmapSource? bitmap,fitBitmap;
    private IReadOnlyList<ImageMark> marks = Array.Empty<ImageMark>();
    private readonly List<Point> stroke = [];
    private Vector pan;
    private Vector panAtStart;
    private Point pointerStart;
    private Point anchor;
    private Point pointer;
    private Rect selectionBefore;
    private int selectedMark = -1;
    private ImageMark? movingMark;
    private Gesture gesture;
    private bool zoomToFit = true;
    private double zoom = 1;
    private double zoomAtStart = 1;
    private bool zoomWasFit;
    private ImageTool tool;
    private bool pageLayout;
    private Brush? pageAccent;

    internal event Action<double>? InsetChanged;
    internal event Action? Changed;
    internal event Action<ImageMark>? MarkAdded;
    internal event Action<int, ImageMark>? MarkMoved;
    internal event Action<int>? MarkDeleted;
    internal event Action<Point>? TextRequested;
    internal event Action<Point>? SignatureRequested;
    internal event Action<Point, bool>? AlphaRequested;
    internal bool AllowEditing { get; set; }
    internal Color MarkColor { get; set; } = Colors.Crimson;
    internal double MarkWidth { get; set; } = 3;
    internal Rect Selection { get; private set; } = Rect.Empty;
    internal double Zoom => zoom;

    internal ImageTool Tool
    {
        get => tool;
        set
        {
            CancelGesture();
            if (tool == ImageTool.Select && value != ImageTool.Select)
                ClearSelection();
            tool = value;
            RefreshCursor();
        }
    }

    internal ImageCanvas()
    {
        ClipToBounds = true;
        Focusable = true;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        SizeChanged += (_, _) =>
        {
            if (zoomToFit)
                Fit();
            else
                ClampPan();
        };
        RefreshCursor();
    }

    internal void ReleasePixels()
    {
        bitmap=fitBitmap=null;
        marks=Array.Empty<ImageMark>();
        movingMark=null;
        InvalidateVisual();
    }

    internal void UsePageLayout()
    {
        pageLayout = true;
        zoomToFit = false;
        zoom = 1;
        pan = new Vector();
    }

    internal void SetPageAccent(Brush? accent)
    {
        if (ReferenceEquals(pageAccent, accent))
            return;
        pageAccent = accent;
        InvalidateVisual();
    }

    internal void Update(BitmapSource source, IReadOnlyList<ImageMark> annotations, bool reset,BitmapSource? fit=null)
    {
        bitmap = source;
        fitBitmap=fit;
        marks = annotations;
        if (selectedMark >= marks.Count)
            selectedMark = -1;
        if (reset)
        {
            ClearSelection();
            selectedMark = -1;
            zoomToFit = !pageLayout;
        }
        if (zoomToFit)
            Fit();
        else
            ClampPan();
        InvalidateVisual();
    }

    private double topInset;
    internal void SetInset(double height)
    {
        if (Math.Abs(height - topInset) < .5)
            return;
        InsetChanged?.Invoke(height);
        if (pageLayout)
        {
            topInset = height;
            return;
        }
        topInset=height;
        if(zoomToFit) Fit(); else InvalidateVisual();
    }

    internal void Fit()
    {
        zoomToFit = true;
        pan = new Vector();
        if (bitmap is not null && ActualWidth > 0 && ActualHeight > 0)
        {
            double width = Math.Max(1, ActualWidth - 36);
            double height = Math.Max(1, ActualHeight - topInset - 28);
            zoom = Math.Min(1, Math.Min(width / bitmap.PixelWidth, height / bitmap.PixelHeight));
        }
        UpdateDisplay();
    }

    internal void ActualPixels()
    {
        zoomToFit = false;
        pan = new Vector();
        zoom = 1 / VisualTreeHelper.GetDpi(this).DpiScaleX;
        ClampPan();
        UpdateDisplay();
    }

    internal void StepZoom(int direction) => ZoomAt(Math.Pow(1.25, direction), new Point(ActualWidth / 2, ActualHeight / 2));

    internal void ClearSelection()
    {
        Selection = Rect.Empty;
        selectedMark = -1;
        UpdateDisplay();
    }

    internal void SelectAll()
    {
        if (bitmap is null || !AllowEditing)
            return;
        Tool = ImageTool.Select;
        Selection = ImageBounds;
        selectedMark = -1;
        UpdateDisplay();
    }

    internal bool DeleteSelection()
    {
        if (selectedMark < 0 || !AllowEditing)
            return false;
        var index = selectedMark;
        selectedMark = -1;
        MarkDeleted?.Invoke(index);
        UpdateDisplay();
        return true;
    }

    private Rect ImageBounds => bitmap is null ? Rect.Empty : new Rect(0, 0, bitmap.PixelWidth, bitmap.PixelHeight);
    private Point Origin => bitmap is null ? new Point() :
        new Point((ActualWidth - bitmap.PixelWidth * zoom) / 2 + pan.X,
            (ActualHeight + (pageLayout ? 0 : topInset) - bitmap.PixelHeight * zoom) / 2 + pan.Y);

    private Point ImagePoint(Point local)
    {
        var origin = Origin;
        var bounds = ImageBounds;
        return new Point(Math.Clamp((local.X - origin.X) / zoom, 0, bounds.Width),
            Math.Clamp((local.Y - origin.Y) / zoom, 0, bounds.Height));
    }

    private Rect ScreenRect(Rect image)
    {
        var origin = Origin;
        return new Rect(origin.X + image.X * zoom, origin.Y + image.Y * zoom, image.Width * zoom, image.Height * zoom);
    }

    private void ClampPan()
    {
        if (bitmap is null)
            return;
        double x = Math.Max(0, (ActualWidth + bitmap.PixelWidth * zoom) / 2 - 45);
        double y = Math.Max(0, (ActualHeight + bitmap.PixelHeight * zoom) / 2 - 45);
        pan = new Vector(Math.Clamp(pan.X, -x, x), Math.Clamp(pan.Y, -y, y));
    }

    private void ZoomAt(double multiplier, Point local)
    {
        if (bitmap is null)
            return;
        var origin = Origin;
        var image = local - origin;
        double previous = zoom;
        double fit = Math.Min(ActualWidth / Math.Max(1, bitmap.PixelWidth), ActualHeight / Math.Max(1, bitmap.PixelHeight));
        zoom = Math.Clamp(zoom * multiplier, Math.Min(0.05, Math.Max(0.001, fit / 2)), 32);
        if (previous == zoom)
            return;
        zoomToFit = false;
        // Keep the pixel under the pointer stationary through the scale change.
        pan += local - Origin - image * (zoom / previous);
        ClampPan();
        UpdateDisplay();
    }

    protected override void OnRender(DrawingContext context)
    {
        base.OnRender(context);
        context.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (bitmap is null)
            return;
        var screen = ScreenRect(ImageBounds);
        context.DrawRectangle(Checker, null, screen);
        var origin = Origin;
        context.PushTransform(new MatrixTransform(zoom, 0, 0, zoom, origin.X, origin.Y));
        context.PushClip(new RectangleGeometry(ImageBounds));
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var visual=fitBitmap is {} fit && screen.Width*dpi<=fit.PixelWidth+1 && screen.Height*dpi<=fit.PixelHeight+1 ? fit : bitmap;
        context.DrawImage(visual, ImageBounds);
        for (int i = 0; i < marks.Count; i++)
            (i == selectedMark && movingMark is not null ? movingMark : marks[i]).Draw(context, dpi);
        if (gesture == Gesture.Mark)
            CurrentMark().Draw(context, dpi);
        context.Pop();
        context.Pop();

        if (!Selection.IsEmpty && Selection.Width > 0 && Selection.Height > 0)
        {
            var box = ScreenRect(Selection);
            context.DrawGeometry(SelectionShade, null, new CombinedGeometry(GeometryCombineMode.Exclude,
                new RectangleGeometry(screen), new RectangleGeometry(box)));
            DrawOutline(context, box, true);
        }
        else if (selectedMark >= 0)
        {
            var box = ScreenRect((movingMark ?? marks[selectedMark]).Bounds());
            DrawOutline(context, box, false);
        }
        if (pageAccent is not null && pageLayout)
        {
            double scale = RenderTransform is ScaleTransform transform ? transform.ScaleX : 1;
            double weight = Math.Min(3 / Math.Max(.001, scale), Math.Min(ActualWidth, ActualHeight) / 2);
            if (weight > 0)
            {
                context.DrawRectangle(null, new Pen(pageAccent, weight),
                    new Rect(weight / 2, weight / 2, ActualWidth - weight, ActualHeight - weight));
            }
        }
    }

    private static void DrawOutline(DrawingContext context, Rect box, bool handles)
    {
        context.DrawRectangle(null, SelectionShadow, box);
        context.DrawRectangle(null, SelectionLine, box);
        if (!handles)
            return;
        foreach (var point in new[] { box.TopLeft, box.TopRight, box.BottomLeft, box.BottomRight })
            context.DrawRectangle(Brushes.White, SelectionShadow, new Rect(point.X - 3, point.Y - 3, 6, 6));
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (bitmap is null || pageLayout)
            return;
        ZoomAt(Math.Pow(1.2, e.Delta / 120.0), e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        if (bitmap is null || gesture != Gesture.None || e.ChangedButton is not (MouseButton.Left or MouseButton.Middle))
            return;
        Focus();
        pointerStart = e.GetPosition(this);
        if (e.ChangedButton == MouseButton.Middle || Tool == ImageTool.Pan || !AllowEditing ||
            (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            if (e.ClickCount == 2 && e.ChangedButton == MouseButton.Left)
            {
                if (zoomToFit)
                    ActualPixels();
                else
                    Fit();
                e.Handled = true;
                return;
            }
            panAtStart = pan;
            zoomAtStart = zoom;
            zoomWasFit = zoomToFit;
            gesture = Gesture.Pan;
        }
        else
        {
            if (!ScreenRect(ImageBounds).Contains(pointerStart))
                return;
            anchor = pointer = ImagePoint(pointerStart);
            if (Tool == ImageTool.Alpha)
            {
                AlphaRequested?.Invoke(anchor, (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
                e.Handled = true;
                return;
            }
            if (Tool == ImageTool.Text || Tool == ImageTool.Signature)
            {
                (Tool == ImageTool.Text ? TextRequested : SignatureRequested)?.Invoke(anchor);
                e.Handled = true;
                return;
            }
            if (Tool == ImageTool.Select)
            {
                BeginSelection(pointerStart);
            }
            else
            {
                selectedMark = -1;
                stroke.Clear();
                stroke.Add(anchor);
                gesture = Gesture.Mark;
            }
        }

        CaptureMouse();
        RefreshCursor();
        UpdateDisplay();
        e.Handled = true;
    }

    private void BeginSelection(Point local)
    {
        selectionBefore = Selection;
        if (!Selection.IsEmpty)
        {
            var box = ScreenRect(Selection);
            Point[] corners = [box.TopLeft, box.TopRight, box.BottomLeft, box.BottomRight];
            for (int index = 0; index < corners.Length; index++)
            {
                if ((corners[index] - local).Length <= 11)
                {
                    anchor = ImagePoint(corners[3 - index]);
                    gesture = Gesture.ResizeSelection;
                    return;
                }
            }

            if (Selection.Contains(pointer))
            {
                gesture = Gesture.MoveSelection;
                return;
            }
        }
        for (int i = marks.Count - 1; i >= 0; i--)
        {
            Rect mark = marks[i].Bounds();
            mark.Inflate(5 / zoom, 5 / zoom);
            if (mark.Contains(pointer))
            {
                selectedMark = i;
                Selection = Rect.Empty;
                movingMark = marks[i];
                gesture = Gesture.MoveMark;
                return;
            }
        }

        selectedMark = -1;
        Selection = new Rect(anchor, pointer);
        gesture = Gesture.NewSelection;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (gesture == Gesture.None || bitmap is null)
            return;
        var local = e.GetPosition(this);
        if (gesture == Gesture.Pan)
        {
            if ((local - pointerStart).Length >= 2 || !zoomToFit)
            {
                zoomToFit = false;
                pan = panAtStart + (local - pointerStart);
                ClampPan();
            }
        }
        else
        {
            pointer = ImagePoint(local);
            switch (gesture)
            {
                case Gesture.NewSelection:
                case Gesture.ResizeSelection:
                    Selection = new Rect(anchor, pointer);
                    break;
                case Gesture.MoveSelection:
                    var delta = pointer - anchor;
                    Selection = new Rect(
                        Math.Clamp(selectionBefore.X + delta.X, 0, ImageBounds.Width - selectionBefore.Width),
                        Math.Clamp(selectionBefore.Y + delta.Y, 0, ImageBounds.Height - selectionBefore.Height),
                        selectionBefore.Width, selectionBefore.Height);
                    break;
                case Gesture.MoveMark:
                    movingMark = marks[selectedMark].Move(pointer - anchor);
                    break;
                case Gesture.Mark when Tool == ImageTool.Ink && stroke.Count < 20_000:
                    if ((pointer - stroke[^1]).Length > 0.2)
                        stroke.Add(pointer);
                    break;
            }
        }
        UpdateDisplay();
        e.Handled = true;
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (gesture == Gesture.None || e.ChangedButton is not (MouseButton.Left or MouseButton.Middle))
            return;
        var ended = gesture;
        var moved = movingMark;
        gesture = Gesture.None;
        movingMark = null;
        ReleaseMouseCapture();
        if (ended == Gesture.Mark && (Tool == ImageTool.Ink || (pointer - anchor).Length > 1))
            MarkAdded?.Invoke(CurrentMark());
        else if (ended == Gesture.MoveMark && moved is not null && (pointer - anchor).Length > 0.1)
            MarkMoved?.Invoke(selectedMark, moved);
        else if (ended is Gesture.NewSelection or Gesture.ResizeSelection && (Selection.Width < 1 || Selection.Height < 1))
            Selection = Rect.Empty;
        RefreshCursor();
        UpdateDisplay();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        CancelGesture();
    }

    private ImageMark CurrentMark() => new(Tool, anchor, pointer, Tool == ImageTool.Ink ? stroke.ToArray() : [],
        "", MarkColor, MarkWidth / Math.Min(1, zoom), 0);

    private void CancelGesture()
    {
        var canceled = gesture;
        if (canceled == Gesture.None)
            return;
        gesture = Gesture.None;
        movingMark = null;
        if (canceled is Gesture.NewSelection or Gesture.ResizeSelection or Gesture.MoveSelection)
            Selection = selectionBefore;
        if (canceled == Gesture.Pan)
        {
            pan = panAtStart;
            zoom = zoomAtStart;
            zoomToFit = zoomWasFit;
        }
        if (IsMouseCaptured)
            ReleaseMouseCapture();
        RefreshCursor();
        UpdateDisplay();
    }

    private void RefreshCursor() => Cursor = gesture == Gesture.Pan ? Cursors.SizeAll :
        Tool == ImageTool.Pan || !AllowEditing ? Cursors.Hand : Tool == ImageTool.Text ? Cursors.IBeam : Cursors.Cross;

    private void UpdateDisplay()
    {
        InvalidateVisual();
        Changed?.Invoke();
    }

    private static Brush MakeChecker()
    {
        var drawing = new DrawingGroup();
        using (var context = drawing.Open())
        {
            context.DrawRectangle(Brushes.White, null, new Rect(0, 0, 20, 20));
            Brush shade = new SolidColorBrush(Color.FromRgb(228, 233, 239));
            context.DrawRectangle(shade, null, new Rect(0, 0, 10, 10));
            context.DrawRectangle(shade, null, new Rect(10, 10, 10, 10));
        }
        return ImageRaster.Frozen(new DrawingBrush(drawing)
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, 20, 20),
            ViewportUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(0, 0, 20, 20),
            ViewboxUnits = BrushMappingMode.Absolute,
            Stretch = Stretch.None
        });
    }

    private enum Gesture { None, Pan, NewSelection, MoveSelection, ResizeSelection, MoveMark, Mark }
}
