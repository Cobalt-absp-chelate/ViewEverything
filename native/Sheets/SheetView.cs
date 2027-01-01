using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace ViewEverything.Native;

public sealed class SheetView : UserControl, IDocumentView, IReadingSurface
{
    private sealed record CellChange(SheetData Sheet, CellAddress Position, SheetValue? Before, SheetValue? After);
    private sealed record EditStep(int Before, int After, IReadOnlyList<CellChange> Changes);
    private sealed record SearchPosition(int Sheet, CellAddress Cell);

    private readonly string _path;
    private readonly string _detectedExtension;
    private readonly bool _preview;
    private readonly DockPanel _layout = new();
    private readonly WrapPanel _toolbar = new() { Margin = new Thickness(8, 4, 8, 4) };
    private readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal };
    private readonly TextBlock _status = new() { Margin = new Thickness(12, 5, 12, 5), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBox _address = new() { Width = 82, Margin = new Thickness(2) };
    private readonly TextBox _formula = new() { MinWidth = 140, Margin = new Thickness(2), MaxLength = 32767 };
    private readonly TextBox _query = new() { Width = 132, Margin = new Thickness(2) };
    private readonly SheetGrid _surface = new();
    private readonly ScrollBar _vertical = new() { Orientation = Orientation.Vertical, SmallChange = 1, LargeChange = 10 };
    private readonly ScrollBar _horizontal = new() { Orientation = Orientation.Horizontal, SmallChange = 1, LargeChange = 3 };
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Stack<EditStep> _undo = new();
    private readonly Stack<EditStep> _redo = new();
    private readonly List<Button> _tabButtons = [];
    private readonly List<UIElement> _enabledWhenOpen = [];
    private readonly List<Button> _editButtons = [];
    private Button _undoButton = null!;
    private Button _redoButton = null!;
    private Button _applyButton = null!;
    private SheetBook? _book;
    private SheetData? Sheet => _book?.Sheets[_activeSheet];
    private int _activeSheet;
    private int _version;
    private int _savedVersion;
    private int _nextVersion;
    private int _extraRow;
    private int _extraColumn;
    private bool _disposed;
    private bool _started;
    private bool _busy;
    private string _lastSearch = "";
    private SearchPosition? _lastPosition;

    public bool IsDirty => _version != _savedVersion;
    public event EventHandler? DirtyChanged;

    public SheetView(string path, bool preview, string detectedExtension)
    {
        _path = path;
        _detectedExtension = detectedExtension;
        _preview = preview;
        AutomationProperties.SetName(_address, "单元格地址");
        AutomationProperties.SetName(_formula, "单元格内容");
        AutomationProperties.SetName(_query, "查找单元格");
        AutomationProperties.SetName(_surface, "电子表格");
        AutomationProperties.SetName(_vertical, "行滚动");
        AutomationProperties.SetName(_horizontal, "列滚动");
        Content = _layout;
        _layout.SetResourceReference(Panel.BackgroundProperty, "Panel");
        _status.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        BuildLayout();

        _surface.Selected = UpdateSelection;
        _surface.ScrollRequested = Scroll;
        _surface.EditRequested = _preview ? null : StartEdit;
        _surface.SizeChanged += (_, _) => UpdateScrollLimits();
        _vertical.ValueChanged += (_, _) => RedrawScroll();
        _horizontal.ValueChanged += (_, _) => RedrawScroll();
        PreviewKeyDown += HandleKeys;
        Loaded += (_, _) =>
        {
            if (_started) return;
            _started = true;
            _ = OpenAsync();
        };
        Status("正在读取工作簿…");
        UpdateControls();
    }

    private readonly Border toolbarBorder=new();
    public FrameworkElement CommandBar=>toolbarBorder;
    public Size? NaturalPageSize=>null;
    public event Action<Size>? PageSizeAvailable {add{} remove{}}
    public void SetCommandBarHosted(bool hosted)
    {
        if(hosted)_layout.Children.Remove(toolbarBorder);
        else if(toolbarBorder.Parent==null)_layout.Children.Insert(0,toolbarBorder);
        toolbarBorder.BorderThickness=new Thickness(0,0,0,hosted?0:1);
    }
    public void SetTopInset(double dips)=>_layout.Margin=new Thickness(0,dips,0,0);
    private void BuildLayout()
    {
        _toolbar.Children.Add(_address);
        _enabledWhenOpen.Add(_address);
        _address.ToolTip = "定位单元格，如 B12";
        _address.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            GoAddress();
            e.Handled = true;
        };
        _address.GotKeyboardFocus += (_, _) => _address.SelectAll();
        Toolbar("定位", GoAddress);
        _toolbar.Children.Add(Commands.Split());
        _toolbar.Children.Add(_query);
        _enabledWhenOpen.Add(_query);
        _query.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter) { FindNext(); e.Handled = true; } };
        Toolbar("查找", FindNext, "在工作簿中查找（Ctrl+F）");
        if (!_preview)
        {
            _toolbar.Children.Add(Commands.Split());
            _undoButton = Toolbar("撤销", () => Replay(true), "撤销（Ctrl+Z）");
            _redoButton = Toolbar("重做", () => Replay(false), "重做（Ctrl+Y）");
            _toolbar.Children.Add(Commands.Split());
            Toolbar("导出 XLSX", () => _ = SaveAsAsync());
            Toolbar("当前表 CSV", () => _ = SaveCsvAsync(), "导出当前工作表为 CSV");
        }
        toolbarBorder.Child=_toolbar;toolbarBorder.BorderThickness=new Thickness(0,0,0,1);
        toolbarBorder.SetResourceReference(Border.BorderBrushProperty, "Line");
        DockPanel.SetDock(toolbarBorder, Dock.Top);
        _layout.Children.Add(toolbarBorder);

        var editor = new DockPanel { Margin = new Thickness(9, 2, 9, 3) };
        var symbol = new TextBlock { Text = "fx", FontStyle = FontStyles.Italic, FontSize = 16, Margin = new Thickness(7, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center };
        symbol.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        DockPanel.SetDock(symbol, Dock.Left);
        editor.Children.Add(symbol);
        if (!_preview)
        {
            _applyButton = Ui.Action("应用", () => CommitEditor(), "写入选中的单元格");
            _editButtons.Add(_applyButton);
            DockPanel.SetDock(_applyButton, Dock.Right);
            editor.Children.Add(_applyButton);
        }
        _formula.IsReadOnly = _preview;
        _formula.ToolTip = _preview ? "单元格内容" : "输入文字、数字或以 = 开头的公式";
        _formula.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && !_preview)
            {
                if (CommitEditor()) _surface.Select(_surface.Active with { Row = _surface.Active.Row + 1 });
                _surface.Focus();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                UpdateSelection(_surface.Active);
                _surface.Focus();
                e.Handled = true;
            }
        };
        editor.Children.Add(_formula);
        DockPanel.SetDock(editor, Dock.Top);
        _layout.Children.Add(editor);
        _enabledWhenOpen.Add(_formula);

        var statusPanel = new Border { Child = _status, BorderThickness = new Thickness(0, 1, 0, 0) };
        statusPanel.SetResourceReference(Border.BorderBrushProperty, "Line");
        DockPanel.SetDock(statusPanel, Dock.Bottom);
        _layout.Children.Add(statusPanel);
        var tabs = new ScrollViewer { Content = _tabs, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false, Margin = new Thickness(6, 1, 6, 1) };
        DockPanel.SetDock(tabs, Dock.Bottom);
        _layout.Children.Add(tabs);

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition());
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(_surface);
        Grid.SetColumn(_vertical, 1);
        Grid.SetRow(_horizontal, 1);
        grid.Children.Add(_vertical);
        grid.Children.Add(_horizontal);
        _layout.Children.Add(grid);
        _enabledWhenOpen.Add(_vertical);
        _enabledWhenOpen.Add(_horizontal);
        _enabledWhenOpen.Add(_surface);
    }

    private Button Toolbar(string title, Action action, string? tip = null)
    {
        var item = Commands.Create(title, action, tip);
        _toolbar.Children.Add(item);
        _enabledWhenOpen.Add(item);
        return item;
    }

    private async Task OpenAsync()
    {
        try
        {
            var token = _lifetime.Token;
            var book = await Task.Run(() => SheetBook.Open(_path, token, _preview, _detectedExtension), token);
            if (_disposed) return;
            _book = book;
            for (int index = 0; index < book.Sheets.Count; index++)
            {
                int sheet = index;
                var button = Ui.Action(book.Sheets[index].Name, () => SelectSheet(sheet));
                _tabButtons.Add(button);
                _tabs.Children.Add(button);
            }
            SelectSheet(0);
            UpdateControls();
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (!_disposed) Status(error.Message); }
    }

    private void SelectSheet(int index)
    {
        if (_book == null || _busy) return;
        _activeSheet = index;
        _extraRow = _extraColumn = 0;
        foreach (var button in _tabButtons)
        {
            button.ClearValue(Button.BackgroundProperty);
            button.ClearValue(Button.FontWeightProperty);
        }
        _tabButtons[index].SetResourceReference(Button.BackgroundProperty, "Hover");
        _tabButtons[index].FontWeight = FontWeights.SemiBold;
        _tabButtons[index].BringIntoView();
        _surface.Show(_book.Sheets[index], default, 0, 0);
        UpdateScrollLimits();
        Scroll(0, 0);
        UpdateSelection(default);
        Status($"{Sheet!.Name} · {(Sheet.Partial ? "前 " : "")}{Sheet.RowCount:N0} 行 · {Sheet.ColumnCount:N0} 列");
    }

    private void UpdateControls()
    {
        bool ready = _book != null && !_busy;
        foreach (var item in _enabledWhenOpen) item.IsEnabled = ready;
        foreach (var item in _tabButtons) item.IsEnabled = ready;
        if (!_preview)
        {
            _undoButton.IsEnabled = ready && _undo.Count > 0;
            _redoButton.IsEnabled = ready && _redo.Count > 0;
            foreach (var item in _editButtons) item.IsEnabled = ready && Sheet?.IsCalculated(_surface.Active) != true;
        }
    }

    private void Status(string text) => _status.Text = text;

    private void UpdateScrollLimits()
    {
        if (Sheet is not { } sheet) return;
        double rows = Math.Min(CellAddress.MaxRows, Math.Max(40, Math.Max(sheet.RowCount, _extraRow + 1) + _surface.RowsVisible));
        double columns = Math.Min(CellAddress.MaxColumns, Math.Max(12, Math.Max(sheet.ColumnCount, _extraColumn + 1) + _surface.ColumnsVisible));
        _vertical.ViewportSize = _surface.RowsVisible;
        _horizontal.ViewportSize = _surface.ColumnsVisible;
        _vertical.LargeChange = _surface.RowsVisible;
        _horizontal.LargeChange = _surface.ColumnsVisible;
        _vertical.Maximum = Math.Max(0, rows - _surface.RowsVisible);
        _horizontal.Maximum = Math.Max(0, columns - _surface.ColumnsVisible);
    }

    private void Scroll(double row, double column)
    {
        if (Sheet == null) return;
        _vertical.Value = Math.Clamp(row, 0, _vertical.Maximum);
        _horizontal.Value = Math.Clamp(column, 0, _horizontal.Maximum);
        RedrawScroll();
    }

    private void RedrawScroll() => _surface.Scroll(_vertical.Value, _horizontal.Value);

    private void UpdateSelection(CellAddress address)
    {
        if (Sheet is not { } sheet) return;
        _extraRow = Math.Max(_extraRow, address.Row);
        _extraColumn = Math.Max(_extraColumn, address.Column);
        UpdateScrollLimits();
        _address.Text = address.ToString();
        _formula.Text = sheet.Get(address)?.Input ?? "";
        _formula.IsReadOnly = _preview || sheet.IsCalculated(address);
        _formula.ToolTip = sheet.IsCalculated(address) ? "此单元格属于共享公式或数组公式" : "单元格内容";
        AutomationProperties.SetHelpText(_surface, $"{address} {_formula.Text}");
        UpdateControls();
    }

    private void GoAddress()
    {
        if (!CellAddress.TryParse(_address.Text, out var address))
        {
            Status("请输入有效地址，如 B12。");
            return;
        }
        Reveal(address);
        _surface.Focus();
    }

    private void Reveal(CellAddress address)
    {
        _extraRow = Math.Max(_extraRow, address.Row);
        _extraColumn = Math.Max(_extraColumn, address.Column);
        UpdateScrollLimits();
        _surface.Select(address);
    }

    private void StartEdit(string? firstText)
    {
        if (_preview || _busy || Sheet?.IsCalculated(_surface.Active) != false) return;
        _formula.Focus();
        _formula.SelectAll();
        if (firstText != null)
        {
            _formula.Text = firstText;
            _formula.CaretIndex = _formula.Text.Length;
        }
    }

    private bool CommitEditor()
    {
        if (_preview || _busy || Sheet is not { } sheet || _book == null) return false;
        var address = _surface.Active;
        if (sheet.IsCalculated(address))
        {
            Status("此单元格属于共享公式或数组公式。");
            return false;
        }
        var original = sheet.Get(address);
        if (_formula.Text == (original?.Input ?? "")) return true;
        if (_formula.Text.StartsWith('=') && _formula.Text.Length > 8193 && !_book.Delimited)
        {
            Status("公式最多可包含 8,192 个字符。");
            return false;
        }
        var value = SheetValue.Parse(_formula.Text, original, _book.Delimited);
        Commit([new CellChange(sheet, address, original, value)]);
        return true;
    }

    private void Commit(IReadOnlyList<CellChange> requested)
    {
        var edits = requested.Where(change => !Equals(change.Before, change.After)).ToArray();
        if (edits.Length == 0) return;
        bool dirty = IsDirty;
        foreach (var edit in edits) edit.Sheet.Change(edit.Position, edit.After);
        var step = new EditStep(_version, ++_nextVersion, edits);
        _version = step.After;
        _undo.Push(step);
        _redo.Clear();
        ChangesApplied(dirty, edits.Length == 1 ? $"已更新 {edits[0].Position}" : $"已更新 {edits.Length:N0} 个单元格");
    }

    private void Replay(bool backwards)
    {
        if (_preview || _busy) return;
        var from = backwards ? _undo : _redo;
        var to = backwards ? _redo : _undo;
        if (!from.TryPop(out var step)) return;
        bool dirty = IsDirty;
        foreach (var change in step.Changes)
            change.Sheet.Change(change.Position, backwards ? change.Before : change.After);
        _version = backwards ? step.Before : step.After;
        to.Push(step);
        ChangesApplied(dirty, backwards ? "已撤销" : "已重做");
    }

    private void ChangesApplied(bool dirty, string message)
    {
        if (IsDirty != dirty) DirtyChanged?.Invoke(this, EventArgs.Empty);
        UpdateSelection(_surface.Active);
        _surface.InvalidateVisual();
        Status(message);
    }

    private void HandleKeys(object sender, KeyEventArgs e)
    {
        if (_book == null) return;
        bool typing = e.OriginalSource is TextBox;
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            switch (e.Key)
            {
                case Key.C when !typing: CopyRange(); break;
                case Key.V when !typing && !_preview: PasteRange(); break;
                case Key.F: _query.Focus(); _query.SelectAll(); break;
                case Key.S when !_preview: _ = SaveAsAsync(); break;
                case Key.Z when !typing && !_preview: Replay(true); break;
                case Key.Y when !typing && !_preview: Replay(false); break;
                default: return;
            }
        }
        else if (!typing && e.Key == Key.Delete && !_preview) ClearCells();
        else if (e.Key == Key.F3) FindNext();
        else return;
        e.Handled = true;
    }

    private void CopyRange()
    {
        if (Sheet is not { } sheet) return;
        var (first, last) = _surface.Range;
        if ((long)(last.Row - first.Row + 1) * (last.Column - first.Column + 1) > 50_000) { Status("复制范围最多 50,000 个单元格。"); return; }
        var text = new StringBuilder();
        for (int row = first.Row; row <= last.Row; row++)
        {
            if (row > first.Row) text.AppendLine();
            for (int column = first.Column; column <= last.Column; column++)
            {
                if (column > first.Column) text.Append('\t');
                string data = sheet.Get(new CellAddress(row, column))?.Input ?? "";
                if (data.IndexOfAny(['\t', '\r', '\n', '"']) >= 0)
                    text.Append('"').Append(data.Replace("\"", "\"\"", StringComparison.Ordinal)).Append('"');
                else text.Append(data);
            }
        }
        try { if (text.Length > 0) { Clipboard.SetText(text.ToString()); Status("已复制所选单元格"); } }
        catch (System.Runtime.InteropServices.ExternalException) { Status("剪贴板正忙，请重试。"); }
    }

    private void PasteRange()
    {
        if (_preview || _busy || _book == null || Sheet is not { } sheet) return;
        try
        {
            if (!Clipboard.ContainsText()) return;
            string clipboard = Clipboard.GetText();
            if (clipboard.Length > 4_000_000) { Status("剪贴板内容过大。"); return; }
            var start = _surface.Range.First;
            var changes = new List<CellChange>();
            foreach (var (row, column, value) in ParseClipboard(clipboard))
            {
                if (changes.Count >= 50_000 || start.Row + row >= CellAddress.MaxRows || start.Column + column >= CellAddress.MaxColumns)
                { Status("粘贴范围过大。"); return; }
                if (value.Length > 32767 || !_book.Delimited && value.StartsWith('=') && value.Length > 8193)
                { Status("粘贴内容超过单元格或公式长度限制。"); return; }
                var address = new CellAddress(start.Row + row, start.Column + column);
                if (sheet.IsCalculated(address)) { Status($"无法覆盖 {address} 中的共享公式或数组公式。"); return; }
                var previous = sheet.Get(address);
                changes.Add(new CellChange(sheet, address, previous, SheetValue.Parse(value, previous, _book.Delimited)));
            }
            Commit(changes);
        }
        catch (System.Runtime.InteropServices.ExternalException) { Status("无法读取剪贴板。"); }
    }

    private static IEnumerable<(int Row, int Column, string Value)> ParseClipboard(string text)
    {
        int row = 0, column = 0;
        bool quoting = false;
        bool pending = false;
        var value = new StringBuilder();
        for (int index = 0; index < text.Length; index++)
        {
            char symbol = text[index];
            pending = true;
            if (symbol == '"' && (quoting || value.Length == 0))
            {
                if (quoting && index + 1 < text.Length && text[index + 1] == '"')
                {
                    value.Append('"');
                    index++;
                }
                else quoting = !quoting;
            }
            else if (!quoting && symbol is '\t' or '\n' or '\r')
            {
                yield return (row, column, value.ToString());
                value.Clear();
                if (symbol == '\t') column++;
                else
                {
                    if (symbol == '\r' && index + 1 < text.Length && text[index + 1] == '\n') index++;
                    row++;
                    column = 0;
                    pending = false;
                }
            }
            else value.Append(symbol);
        }
        if (pending) yield return (row, column, value.ToString());
    }

    private void ClearCells()
    {
        if (_busy || Sheet is not { } sheet) return;
        var (first, last) = _surface.Range;
        if ((long)(last.Row - first.Row + 1) * (last.Column - first.Column + 1) > 50_000) { Status("清除范围最多 50,000 个单元格。"); return; }
        var edits = new List<CellChange>();
        for (int r = first.Row; r <= last.Row; r++)
        for (int c = first.Column; c <= last.Column; c++)
        {
            var cell = new CellAddress(r, c);
            if (sheet.IsCalculated(cell)) { Status($"无法清除 {cell} 中的共享公式或数组公式。"); return; }
            if (sheet.Get(cell) is { } previous) edits.Add(new CellChange(sheet, cell, previous, null));
        }
        Commit(edits);
    }

    private void FindNext()
    {
        if (_book == null || _busy || _query.Text.Trim() is not { Length: > 0 } query) return;
        _ = FindAsync(_book, query);
    }

    private async Task FindAsync(SheetBook book, string query)
    {
        _busy = true;
        UpdateControls();
        var start = query == _lastSearch && _lastPosition != null ? _lastPosition : new SearchPosition(_activeSheet, _surface.Active);
        try
        {
            var next = await Task.Run(() => Search(book, query, start), _lifetime.Token);
            if (_disposed) return;
            _busy = false;
            _lastSearch = query;
            _lastPosition = next;
            if (next == null) Status("未找到匹配单元格。");
            else
            {
                if (next.Sheet != _activeSheet) SelectSheet(next.Sheet);
                Reveal(next.Cell);
                Status($"已找到 {book.Sheets[next.Sheet].Name}!{next.Cell}");
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (!_disposed) Status(error.Message); }
        finally { _busy = false; if (!_disposed) UpdateControls(); }
    }

    private SearchPosition? Search(SheetBook book, string query, SearchPosition start)
    {
        CellAddress? firstBefore = null;
        for (int offset = 0; offset < book.Sheets.Count; offset++)
        {
            _lifetime.Token.ThrowIfCancellationRequested();
            int index = (start.Sheet + offset) % book.Sheets.Count;
            var sheet = book.Sheets[index];
            CellAddress? first = null;
            foreach (var (address, value) in sheet.Effective())
            {
                if (!value.Display.Contains(query, StringComparison.CurrentCultureIgnoreCase) &&
                    !value.Input.Contains(query, StringComparison.CurrentCultureIgnoreCase)) continue;
                if (offset == 0 && address.CompareTo(start.Cell) <= 0)
                {
                    if (firstBefore == null || address.CompareTo(firstBefore.Value) < 0) firstBefore = address;
                }
                else if (first == null || address.CompareTo(first.Value) < 0) first = address;
            }
            if (first.HasValue) return new SearchPosition(index, first.Value);
        }
        return firstBefore.HasValue ? new SearchPosition(start.Sheet, firstBefore.Value) : null;
    }

    public Task<bool> SaveAsAsync() => ExportAsync(false);
    private Task<bool> SaveCsvAsync() => ExportAsync(true);

    private async Task<bool> ExportAsync(bool csv)
    {
        if (_book is not { } book || _preview || _busy || _disposed) return false;
        var sheet = book.Sheets[_activeSheet];
        string safeName = string.Join("_", sheet.Name.Split(Path.GetInvalidFileNameChars()));
        var dialog = new SaveFileDialog
        {
            Title = csv ? "导出当前工作表" : "导出 XLSX 工作簿",
            DefaultExt = csv ? ".csv" : ".xlsx", AddExtension = true,
            Filter = csv ? "CSV 文本|*.csv" : "Excel 工作簿|*.xlsx",
            FileName = Path.GetFileNameWithoutExtension(_path) + (csv ? $" - {safeName}.csv" : " - 副本.xlsx")
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return false;
        _busy = true;
        UpdateControls();
        Status("正在导出…");
        try
        {
            string destination = dialog.FileName;
            var token = _lifetime.Token;
            await Task.Run(() => WriteExport(book, sheet, destination, csv, token), token);
            if (!csv || book.Delimited && book.Sheets.Count == 1)
            {
                bool dirty = IsDirty;
                _savedVersion = _version;
                if (dirty) DirtyChanged?.Invoke(this, EventArgs.Empty);
            }
            if (!_disposed) Status("已保存 " + Path.GetFileName(destination));
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception error) { if (!_disposed) Status(error.Message); return false; }
        finally { _busy = false; if (!_disposed) UpdateControls(); }
    }

    internal static void WriteExport(SheetBook book, SheetData sheet, string target, bool csv, CancellationToken cancellation)
    {
        string destination = Path.GetFullPath(target);
        string temporary = Path.Combine(Path.GetDirectoryName(destination)!, $".vieweverything-{Guid.NewGuid():N}.tmp");
        bool committed = false;
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                if (csv) SheetPackage.WriteCsv(sheet, output, cancellation);
                else SheetPackage.SaveWorkbook(book, output, cancellation);
                output.Flush(true);
            }
            cancellation.ThrowIfCancellationRequested();
            File.Move(temporary, destination, true);
            committed = true;
            if (!csv && book.NativeXlsx && string.Equals(destination, Path.GetFullPath(book.Path), StringComparison.OrdinalIgnoreCase))
                book.AcceptSourceUpdate();
        }
        finally
        {
            if (!committed)
            {
                try { File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
