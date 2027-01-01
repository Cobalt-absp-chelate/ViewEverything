using System;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace ViewEverything.Native;

internal sealed class SheetGrid : FrameworkElement
{
    private const double Header = 27;
    private const double RowHeader = 58;
    private const double CellWidth = 128;
    private const double CellHeight = 26;
    private static readonly Brush SelectionFill = MakeBrush(Color.FromArgb(28, 52, 122, 223));
    private SheetData? _sheet;
    private CellAddress _anchor;
    private CellAddress _focus;
    private bool _selecting;
    private int _row;
    private int _column;

    internal Action<CellAddress>? Selected { get; set; }
    internal Action<int, int>? ScrollRequested { get; set; }
    internal Action<string?>? EditRequested { get; set; }
    internal CellAddress Active => _focus;
    internal (CellAddress First, CellAddress Last) Range =>
        (new CellAddress(Math.Min(_anchor.Row, _focus.Row), Math.Min(_anchor.Column, _focus.Column)),
         new CellAddress(Math.Max(_anchor.Row, _focus.Row), Math.Max(_anchor.Column, _focus.Column)));
    internal int RowsVisible => Math.Max(1, (int)Math.Floor((ActualHeight - Header) / CellHeight));
    internal int ColumnsVisible => Math.Max(1, (int)Math.Floor((ActualWidth - RowHeader) / CellWidth));

    internal SheetGrid() { Focusable = true; SnapsToDevicePixels = true; }

    private static Brush MakeBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    internal void Show(SheetData sheet, CellAddress active, int row, int column)
    {
        _sheet = sheet;
        _anchor = _focus = active;
        Scroll(row, column);
    }

    internal void Scroll(int row, int column)
    {
        _row = row;
        _column = column;
        InvalidateVisual();
    }

    private static CellAddress Clamp(CellAddress address) =>
        new(Math.Clamp(address.Row, 0, CellAddress.MaxRows - 1), Math.Clamp(address.Column, 0, CellAddress.MaxColumns - 1));

    internal void Select(CellAddress address, bool extend = false, bool reveal = true)
    {
        _focus = Clamp(address);
        if (!extend) _anchor = _focus;
        if (reveal)
        {
            int row = _focus.Row < _row ? _focus.Row : Math.Max(_row, _focus.Row - RowsVisible + 1);
            int column = _focus.Column < _column ? _focus.Column : Math.Max(_column, _focus.Column - ColumnsVisible + 1);
            if (row != _row || column != _column) ScrollRequested?.Invoke(row, column);
        }
        Selected?.Invoke(_focus);
        InvalidateVisual();
    }

    private Brush BrushOf(string key, Brush fallback) => TryFindResource(key) as Brush ?? fallback;

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        if (ActualWidth <= 0 || ActualHeight <= 0) return;
        var bounds = new Rect(RenderSize);
        var panel = BrushOf("Panel", Brushes.White);
        var line = BrushOf("Line", Brushes.LightGray);
        var canvas = BrushOf("Canvas", Brushes.WhiteSmoke);
        var muted = BrushOf("Muted", Brushes.DimGray);
        var ink = BrushOf("Ink", Brushes.Black);
        var accent = BrushOf("Accent", Brushes.DodgerBlue);
        var divider = new Pen(line, 1);
        var activePen = new Pen(accent, 1.6);
        var font = new Typeface(new FontFamily("Segoe UI, Microsoft YaHei UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        double scale = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        drawing.DrawRectangle(panel, null, bounds);
        if (_sheet == null) return;
        drawing.PushClip(new RectangleGeometry(bounds));
        drawing.DrawRectangle(canvas, null, new Rect(0, 0, bounds.Width, Header));
        drawing.DrawRectangle(canvas, null, new Rect(0, 0, RowHeader, bounds.Height));
        var selected = Range;
        int rowCount = Math.Min(RowsVisible + 1, CellAddress.MaxRows - _row);
        int columnCount = Math.Min(ColumnsVisible + 1, CellAddress.MaxColumns - _column);
        for (int dx = 0; dx < columnCount; dx++)
        {
            double x = RowHeader + dx * CellWidth;
            int column = _column + dx;
            if (column >= selected.First.Column && column <= selected.Last.Column)
                drawing.DrawRectangle(SelectionFill, null, new Rect(x, 0, CellWidth, Header));
            Label(CellAddress.ColumnName(column), x, 0, CellWidth, Header, muted, TextAlignment.Center);
            drawing.DrawLine(divider, new Point(x + CellWidth, 0), new Point(x + CellWidth, bounds.Height));
        }
        for (int dy = 0; dy < rowCount; dy++)
        {
            double y = Header + dy * CellHeight;
            int row = _row + dy;
            if (row >= selected.First.Row && row <= selected.Last.Row)
                drawing.DrawRectangle(SelectionFill, null, new Rect(0, y, RowHeader, CellHeight));
            Label((row + 1).ToString(CultureInfo.InvariantCulture), 0, y, RowHeader, CellHeight, muted, TextAlignment.Center);
            drawing.DrawLine(divider, new Point(0, y + CellHeight), new Point(bounds.Width, y + CellHeight));
            for (int dx = 0; dx < columnCount; dx++)
            {
                int column = _column + dx;
                double x = RowHeader + dx * CellWidth;
                var address = new CellAddress(row, column);
                var cell = _sheet.Get(address);
                bool active = address == _focus;
                if (row >= selected.First.Row && row <= selected.Last.Row &&
                    column >= selected.First.Column && column <= selected.Last.Column)
                    drawing.DrawRectangle(SelectionFill, active ? activePen : null, new Rect(x + 1, y + 1, CellWidth - 1, CellHeight - 1));
                if (cell != null)
                {
                    string value = cell.Display;
                    if (value.Length > 256) value = value[..256] + "…";
                    Label(value.Replace('\r', ' ').Replace('\n', ' '), x + 7, y, CellWidth - 14, CellHeight,
                        cell.Formula != null ? accent : ink, cell.Data is double or decimal or int or bool ? TextAlignment.Right : TextAlignment.Left);
                }
            }
        }
        drawing.DrawLine(divider, new Point(RowHeader, 0), new Point(RowHeader, bounds.Height));
        drawing.DrawLine(divider, new Point(0, Header), new Point(bounds.Width, Header));
        drawing.Pop();

        void Label(string text, double x, double y, double width, double height, Brush color, TextAlignment alignment)
        {
            if (text.Length == 0) return;
            var format = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                font, 13, color, scale) { MaxTextWidth = width, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis, TextAlignment = alignment };
            drawing.DrawText(format, new Point(x, y + Math.Max(0, (height - format.Height) / 2)));
        }
    }

    private CellAddress FromPoint(Point location) => Clamp(new CellAddress(
        _row + Math.Max(0, (int)Math.Floor((location.Y - Header) / CellHeight)),
        _column + Math.Max(0, (int)Math.Floor((location.X - RowHeader) / CellWidth))));

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (_sheet == null) return;
        Focus();
        Point location = e.GetPosition(this);
        if (location.X < RowHeader || location.Y < Header) return;
        Select(FromPoint(location), (Keyboard.Modifiers & ModifierKeys.Shift) != 0, false);
        if (e.ClickCount > 1) EditRequested?.Invoke(null);
        else _selecting = CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_selecting || e.LeftButton != MouseButtonState.Pressed) return;
        var address = FromPoint(e.GetPosition(this));
        if (address != _focus) Select(address, true, false);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!_selecting) return;
        _selecting = false;
        ReleaseMouseCapture();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _selecting = false;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_sheet == null) return;
        int steps = Math.Sign(e.Delta) * Math.Max(1, Math.Abs(e.Delta) / 120) * 3;
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) ScrollRequested?.Invoke(_row, _column - steps);
        else ScrollRequested?.Invoke(_row - steps, _column);
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_sheet == null || (Keyboard.Modifiers & ModifierKeys.Control) != 0) return;
        var next = e.Key switch
        {
            Key.Left => _focus with { Column = _focus.Column - 1 },
            Key.Right => _focus with { Column = _focus.Column + 1 },
            Key.Up => _focus with { Row = _focus.Row - 1 },
            Key.Down => _focus with { Row = _focus.Row + 1 },
            Key.Home => _focus with { Column = 0 },
            Key.End => _focus with { Column = _sheet.ColumnCount - 1 },
            Key.PageUp => _focus with { Row = _focus.Row - RowsVisible },
            Key.PageDown => _focus with { Row = _focus.Row + RowsVisible },
            Key.Tab => _focus with { Column = _focus.Column + ((Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? -1 : 1) },
            _ => _focus
        };
        if (e.Key is Key.F2 or Key.Enter)
        {
            if (EditRequested == null) return;
            EditRequested(null);
        }
        else if (next != _focus) Select(next, e.Key != Key.Tab && (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
        else return;
        e.Handled = true;
    }

    protected override void OnTextInput(TextCompositionEventArgs e)
    {
        base.OnTextInput(e);
        if (EditRequested == null || string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0])) return;
        EditRequested(e.Text);
        e.Handled = true;
    }
}
