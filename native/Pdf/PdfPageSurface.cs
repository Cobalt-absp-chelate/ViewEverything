using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ViewEverything.Native;

internal enum PdfTool { Select, Pan, Highlight, Underline, Strikeout, Draw, Note, Form, Place, Crop }

internal sealed class PdfPageSurface : FrameworkElement
{
    private static readonly Brush SelectionInk = FrozenBrush(Color.FromArgb(86, 50, 121, 233));
    private static readonly Brush SearchInk = FrozenBrush(Color.FromArgb(115, 255, 190, 43));
    private static readonly Brush NoteInk = FrozenBrush(Color.FromRgb(255, 227, 104));
    private static readonly Pen NoteOutline = FrozenPen(FrozenBrush(Color.FromRgb(142, 106, 32)), 1);
    private static readonly Pen DrawingInk = FrozenPen(FrozenBrush(Color.FromRgb(32, 103, 211)), 2.5);

    private PdfSnapshot? _snapshot;
    private PdfTool _tool;
    private int _anchor = -1;
    private int _focus = -1;
    private bool _gesture;
    private bool _moved;
    private Point _begin;
    private Point _panStart;
    private readonly List<Point> _ink = [];
    private (int Start, int Length)? _search;
    private Rect _crop = Rect.Empty;

    internal ScrollViewer? Scroller { get; set; }
    internal Action<int, int, PdfTool>? MarkRequested { get; set; }
    internal Action<IReadOnlyList<Point>>? DrawRequested { get; set; }
    internal Action<Point>? NoteRequested { get; set; }
    internal Action<PdfComment>? ExistingNoteRequested { get; set; }
    internal Action<PdfField>? FieldRequested { get; set; }
    internal Action<Point>? PlaceRequested { get; set; }
    internal Action<Rect>? CropRequested { get; set; }
    internal int PlaceholderPageNumber { get; set; }
    internal ImageSource? PlaceholderImage { get; set; }
    internal string? PlaceholderError { get; set; }
    internal event Action? SelectionChanged;

    internal PdfTool Tool
    {
        get => _tool;
        set
        {
            _tool = value;
            Cursor = value == PdfTool.Pan ? Cursors.Hand : value == PdfTool.Select ? Cursors.IBeam : Cursors.Cross;
        }
    }

    internal (int Start, int Length)? Selection =>
        _moved && _anchor >= 0 && _focus >= 0 ? (Math.Min(_anchor, _focus), Math.Abs(_anchor - _focus) + 1) : null;

    private static Brush FrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Pen FrozenPen(Brush brush, double width)
    {
        var pen = new Pen(brush, width);
        pen.Freeze();
        return pen;
    }

    internal void Present(PdfSnapshot snapshot, bool clearInteraction)
    {
        _snapshot = snapshot;
        if (clearInteraction) ClearSelection();
        InvalidateVisual();
    }

    internal void Find((int Start, int Length)? range)
    {
        if (_search == range) return;
        _search = range;
        InvalidateVisual();
    }

    internal void ClearSelection()
    {
        _anchor = _focus = -1;
        _moved = false;
        SelectionChanged?.Invoke();
        InvalidateVisual();
    }

    internal void SelectAll()
    {
        if (_snapshot == null || _snapshot.Glyphs.Length == 0) return;
        _anchor = 0;
        _focus = _snapshot.Glyphs.Length - 1;
        _moved = true;
        SelectionChanged?.Invoke();
        InvalidateVisual();
    }

    internal string SelectedText()
    {
        if (_snapshot == null || Selection is not { } range) return "";
        return string.Concat(_snapshot.Glyphs.Skip(range.Start).Take(range.Length).Select(glyph => glyph.Value));
    }

    internal Rect SearchBounds()
    {
        if (_snapshot == null || _search is not { } search) return Rect.Empty;
        Rect bounds = Rect.Empty;
        for (int index = search.Start; index < Math.Min(search.Start + search.Length, _snapshot.Glyphs.Length); index++)
        {
            var box = _snapshot.Glyphs[index].Bounds;
            if (!box.IsEmpty) bounds.Union(ToScreen(box));
        }
        return bounds;
    }

    private Rect ToScreen(Rect box) => new(box.X * ActualWidth, box.Y * ActualHeight, box.Width * ActualWidth, box.Height * ActualHeight);
    private Point ToScreen(Point point) => new(point.X * ActualWidth, point.Y * ActualHeight);
    private Point ToPage(Point point) => new(Math.Clamp(point.X / Math.Max(1, ActualWidth), 0, 1),
        Math.Clamp(point.Y / Math.Max(1, ActualHeight), 0, 1));

    private void PaintRange(DrawingContext dc, (int Start, int Length)? range, Brush brush)
    {
        if (_snapshot == null || range is not { } selected) return;
        Rect line = Rect.Empty;
        for (int index = selected.Start; index < Math.Min(selected.Start + selected.Length, _snapshot.Glyphs.Length); index++)
        {
            Rect glyph = _snapshot.Glyphs[index].Bounds;
            if (glyph.IsEmpty) continue;
            Rect next = ToScreen(glyph);
            if (!line.IsEmpty && !(Math.Abs(next.Y - line.Y) < Math.Max(2, Math.Min(next.Height, line.Height) * .55) &&
                next.Left - line.Right < 10 && line.Left - next.Right < 10))
            {
                dc.DrawRoundedRectangle(brush, null, line, 2, 2);
                line = Rect.Empty;
            }
            line.Union(next);
        }
        if (!line.IsEmpty) dc.DrawRoundedRectangle(brush, null, line, 2, 2);
    }

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        var rect = new Rect(RenderSize);
        drawing.DrawRectangle(Brushes.White, null, rect);
        if (_snapshot == null)
        {
            if (PlaceholderImage != null && PlaceholderError == null)
            {
                drawing.DrawImage(PlaceholderImage, rect);
                return;
            }
            if (PlaceholderPageNumber > 0 && rect.Width > 60 && rect.Height > 38)
            {
                string label = PlaceholderError ?? $"第 {PlaceholderPageNumber} 页";
                var formatted = new FormattedText(label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    new Typeface("Segoe UI"), 12, Brushes.SlateGray, VisualTreeHelper.GetDpi(this).PixelsPerDip);
                drawing.DrawText(formatted, new Point((rect.Width - formatted.Width) / 2, (rect.Height - formatted.Height) / 2));
            }
            return;
        }
        drawing.PushClip(new RectangleGeometry(rect));
        drawing.DrawImage(_snapshot.Bitmap, rect);
        PaintRange(drawing, _search, SearchInk);
        PaintRange(drawing, Selection, SelectionInk);
        foreach (var note in _snapshot.Comments)
        {
            Rect box = ToScreen(note.Bounds);
            if (box.Width < 9 || box.Height < 9) continue;
            Rect icon = new(box.X + 1, box.Y + 1, Math.Min(box.Width - 2, 26), Math.Min(box.Height - 2, 26));
            drawing.DrawRoundedRectangle(NoteInk, NoteOutline, icon, 3, 3);
            for (int row = 1; row < 4; row++)
            {
                double lineY = icon.Y + icon.Height * (.17 + row * .16);
                drawing.DrawLine(NoteOutline, new Point(icon.X + icon.Width * .23, lineY), new Point(icon.Right - icon.Width * .23, lineY));
            }
        }
        if (_tool == PdfTool.Form)
            foreach (var field in _snapshot.Fields)
                if (!field.ReadOnly) drawing.DrawRectangle(SelectionInk, DrawingInk, ToScreen(field.Bounds));
        if (!_crop.IsEmpty) drawing.DrawRectangle(SelectionInk, DrawingInk, ToScreen(_crop));
        for (int i = 1; i < _ink.Count; i++) drawing.DrawLine(DrawingInk, ToScreen(_ink[i - 1]), ToScreen(_ink[i]));
        drawing.Pop();
    }

    private int Hit(Point point, bool nearest)
    {
        if (_snapshot == null) return -1;
        Point target = ToPage(point);
        int result = -1;
        double best = nearest ? .08 : .005;
        for (int index = 0; index < _snapshot.Glyphs.Length; index++)
        {
            Rect box = _snapshot.Glyphs[index].Bounds;
            if (box.IsEmpty) continue;
            if (box.Contains(target)) return index;
            double dx = Math.Max(Math.Max(box.Left - target.X, target.X - box.Right), 0);
            double dy = Math.Max(Math.Max(box.Top - target.Y, target.Y - box.Bottom), 0);
            double score = Math.Sqrt(dx * dx + dy * dy * 5);
            if (score >= best) continue;
            best = score;
            result = index;
        }
        return result;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (_snapshot == null) return;
        Focus();
        Point point = e.GetPosition(this);
        if (_tool == PdfTool.Place)
        {
            PlaceRequested?.Invoke(ToPage(point));
            e.Handled = true;
            return;
        }
        if (_tool is PdfTool.Form or PdfTool.Select)
        {
            var field = _snapshot.Fields.FirstOrDefault(item => item.Bounds.Contains(ToPage(point)));
            if (field.Type > 0 && _tool == PdfTool.Form)
            {
                FieldRequested?.Invoke(field);
                e.Handled = true;
                return;
            }
        }
        if (_tool is PdfTool.Select or PdfTool.Note)
        {
            var hit = _snapshot.Comments.FirstOrDefault(note => note.Bounds.Contains(ToPage(point)));
            if (!string.IsNullOrEmpty(hit.Text) || !hit.Bounds.IsEmpty && hit.Bounds.Width > 0)
            {
                ExistingNoteRequested?.Invoke(hit);
                e.Handled = true;
                return;
            }
        }
        if (_tool == PdfTool.Note)
        {
            NoteRequested?.Invoke(ToPage(point));
            e.Handled = true;
            return;
        }
        _begin = point;
        _gesture = CaptureMouse();
        if (_tool == PdfTool.Pan && Scroller != null)
        {
            _begin = e.GetPosition(Scroller);
            _panStart = new Point(Scroller.HorizontalOffset, Scroller.VerticalOffset);
        }
        else if (_tool == PdfTool.Draw)
        {
            _ink.Clear();
            _ink.Add(ToPage(point));
        }
        else if (_tool == PdfTool.Crop) _crop = new Rect(ToPage(point), ToPage(point));
        else
        {
            _anchor = _focus = Hit(point, false);
            _moved = false;
            if (e.ClickCount == 2 && _anchor >= 0)
            {
                while (_anchor > 0 && IsWord(_snapshot.Glyphs[_anchor - 1].Value)) _anchor--;
                while (_focus < _snapshot.Glyphs.Length - 1 && IsWord(_snapshot.Glyphs[_focus + 1].Value)) _focus++;
                _moved = true;
            }
            SelectionChanged?.Invoke();
            InvalidateVisual();
        }
        e.Handled = true;
    }

    private static bool IsWord(string value) => value.Length > 0 && (char.IsLetterOrDigit(value[0]) || value[0] == '_');

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_gesture || e.LeftButton != MouseButtonState.Pressed) return;
        Point point = e.GetPosition(this);
        if (_tool == PdfTool.Pan && Scroller != null)
        {
            Vector delta = e.GetPosition(Scroller) - _begin;
            Scroller.ScrollToHorizontalOffset(_panStart.X - delta.X);
            Scroller.ScrollToVerticalOffset(_panStart.Y - delta.Y);
        }
        else if (_tool == PdfTool.Draw)
        {
            if (_ink.Count < 8192 && (ToScreen(_ink[^1]) - point).Length >= 1.8) _ink.Add(ToPage(point));
        }
        else if (_tool == PdfTool.Crop) _crop = new Rect(ToPage(_begin), ToPage(point));
        else if (_anchor >= 0 && (_begin - point).Length >= 2.5)
        {
            int hit = Hit(point, true);
            if (hit >= 0) _focus = hit;
            _moved = true;
            SelectionChanged?.Invoke();
        }
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!_gesture) return;
        _gesture = false;
        ReleaseMouseCapture();
        if (_tool == PdfTool.Crop)
        {
            Rect region = _crop;
            _crop = Rect.Empty;
            if (region.Width > .015 && region.Height > .015) CropRequested?.Invoke(region);
        }
        else if (_tool == PdfTool.Draw && _ink.Count > 1)
        {
            DrawRequested?.Invoke(_ink.ToArray());
            _ink.Clear();
        }
        else if (_tool is PdfTool.Highlight or PdfTool.Underline or PdfTool.Strikeout && Selection is { } mark)
            MarkRequested?.Invoke(mark.Start, mark.Length, _tool);
        e.Handled = true;
        InvalidateVisual();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (!_gesture) return;
        _gesture = false;
        _ink.Clear();
        _crop = Rect.Empty;
        InvalidateVisual();
    }
}
