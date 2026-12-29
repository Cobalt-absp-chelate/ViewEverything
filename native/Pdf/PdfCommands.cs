using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace ViewEverything.Native;

public sealed partial class PdfView
{
    private string _lastQuery = "";
    private bool _searchInProgress;
    private string _searchStatus = "";

    private ContextMenu CreatePageMenu()
    {
        var menu = new ContextMenu();
        menu.Opened += (_, _) =>
        {
            menu.Items.Clear();
            if (_document is not { } document) return;
            AddMenu(menu, "复制选中文字", CopySelection, document.CanCopy && ActiveSurface?.Selection.HasValue == true, "Ctrl+C");
            AddMenu(menu, "选择本页全部文字", () => ActiveSurface?.SelectAll(), document.CanCopy, "Ctrl+A");
            if (_preview) return;
            menu.Items.Add(new Separator());
            AddMenu(menu, "高亮选中文字", () => MarkSelection(PdfTool.Highlight), document.CanAnnotate && ActiveSurface?.Selection.HasValue == true);
            AddMenu(menu, "为选中文字加下划线", () => MarkSelection(PdfTool.Underline), document.CanAnnotate && ActiveSurface?.Selection.HasValue == true);
            AddMenu(menu, "为选中文字加删除线", () => MarkSelection(PdfTool.Strikeout), document.CanAnnotate && ActiveSurface?.Selection.HasValue == true);
        };
        return menu;
    }

    private void CopySelection()
    {
        if (_document?.CanCopy != true) return;
        string text = ActiveSurface?.SelectedText() ?? "";
        if (text.Length == 0) return;
        try
        {
            Clipboard.SetText(text, TextDataFormat.UnicodeText);
            Status("已复制所选文字");
        }
        catch (System.Runtime.InteropServices.ExternalException) { Status("剪贴板正忙，请重试。"); }
    }

    private void StartSearch()
    {
        if (_document is not { } document || _busy || _disposed) return;
        string query = _query.Text.Trim();
        Cancel(ref _searchJob);
        _lastQuery = query;
        _searchResults.Clear();
        _activeHit = null;
        _searchRevealPending = false;
        ShowActiveHit();
        _searchInProgress = false;
        _searchStatus = "";
        if (query.Length == 0) { Status(""); return; }
        if (query.Length > 300) { Status("搜索文字最多 300 字。"); return; }
        ShowSidebar(true);
        SidebarContent(_matches);
        _searchJob = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _ = SearchAsync(document, query, _searchJob.Token);
    }

    private async Task SearchAsync(PdfDocument document, string query, CancellationToken cancellation)
    {
        _searchInProgress = true;
        int count = _pageTotal;
        int firstPage = _page;
        Status("正在搜索 PDF…");
        try
        {
            for (int index = 0; index < count && _searchResults.Count < 10_000; index++)
            {
                cancellation.ThrowIfCancellationRequested();
                int page = (firstPage + index) % count;
                PdfHit[] hits = await Task.Run(() => document.Find(page, query, cancellation), cancellation);
                cancellation.ThrowIfCancellationRequested();
                foreach (var hit in hits) _searchResults.Add(hit);
                if (_matches.SelectedIndex < 0 && _searchResults.Count > 0) _matches.SelectedIndex = 0;
                if (index % 25 == 0) Status($"正在搜索 {index + 1:N0} / {count:N0}");
            }
            int total = _searchResults.Count;
            _searchStatus = total == 0 ? "未找到匹配文字" : total >= 10_000 ? $"显示前 {total:N0} 个匹配项" : $"找到 {total:N0} 个匹配项";
            Status(_searchStatus);
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception failure) { if (!cancellation.IsCancellationRequested && !_disposed) Status(failure.Message); }
        finally
        {
            if (!cancellation.IsCancellationRequested) _searchInProgress = false;
        }
    }

    private void FindNext(int direction)
    {
        if (_query.Text.Trim() != _lastQuery) { StartSearch(); return; }
        if (_searchResults.Count == 0)
        {
            if (!_searchInProgress && _lastQuery.Length > 0) Status(_searchStatus);
            return;
        }
        int current = _matches.SelectedIndex;
        int next = (current + direction + _searchResults.Count) % _searchResults.Count;
        _matches.SelectedIndex = next;
        _matches.ScrollIntoView(_matches.SelectedItem);
    }

    private void JumpToMatch(PdfHit match)
    {
        _activeHit = match;
        _searchRevealPending = true;
        Go(match.Page, true);
    }

    private void ShowActiveHit()
    {
        if (_continuousMode)
        {
            foreach (var (page, visible) in _visiblePdfPages) ApplyContinuousSearchHit(page, visible.Surface);
            return;
        }
        if (_activeHit is not { } hit || hit.Page != _displayedPage)
        {
            _surface.Find(null);
            return;
        }
        _surface.Find((hit.Start, hit.Length));
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
        {
            if (_disposed || _activeHit != hit) return;
            Rect box = _surface.SearchBounds();
            if (!box.IsEmpty) _surface.BringIntoView(new Rect(Math.Max(0, box.X - 24), Math.Max(0, box.Y - 15), box.Width + 48, box.Height + 30));
        });
    }

    private void ShowMarkupMenu()
    {
        var menu = new ContextMenu();
        AddMarkupItems(menu);
        OpenMenu(_markup, menu);
    }

    private void AddMarkupItems(ItemsControl menu)
    {
        if (_document is not { } document) return;
        AddMenu(menu, "文字选择", () => SetTool(PdfTool.Select), icon: PdfGlyphs.Text);
        AddMenu(menu, "抓手平移", () => SetTool(PdfTool.Pan), icon: PdfGlyphs.Hand);
        menu.Items.Add(new Separator());
        AddMenu(menu, "填写 PDF 表单", () => SetTool(PdfTool.Form), document.CanFill && _snapshot?.Fields.Length > 0, icon: PdfGlyphs.Form);
        AddMenu(menu, "放置输入文字…", StartTypedMark, document.CanAnnotate, icon: PdfGlyphs.Text);
        AddMenu(menu, "绘制手写签名…", StartSignature, document.CanAnnotate, icon: PdfGlyphs.Ink);
        menu.Items.Add(new Separator());
        AddMenu(menu, "荧光高亮", () => SetOrMark(PdfTool.Highlight), document.CanAnnotate, icon: PdfGlyphs.Highlight);
        AddMenu(menu, "下划线", () => SetOrMark(PdfTool.Underline), document.CanAnnotate, icon: PdfGlyphs.Underline);
        AddMenu(menu, "删除线", () => SetOrMark(PdfTool.Strikeout), document.CanAnnotate, icon: PdfGlyphs.Strikeout);
        AddMenu(menu, "手绘", () => SetTool(PdfTool.Draw), document.CanAnnotate, icon: PdfGlyphs.Pen);
        AddMenu(menu, "便签批注", () => SetTool(PdfTool.Note), document.CanAnnotate, icon: PdfGlyphs.Note);
        AddMenu(menu, "裁剪页面", () => SetTool(PdfTool.Crop), document.CanEditPages, icon: PdfGlyphs.Crop);
    }

    private void SetOrMark(PdfTool tool)
    {
        if (ActiveSurface?.Selection.HasValue == true) MarkSelection(tool);
        else SetTool(tool);
    }

    private void SetTool(PdfTool tool)
    {
        _readerTool = _surface.Tool = tool;
        _surface.ClearSelection();
        foreach (var page in _visiblePdfPages.Values)
        {
            page.Surface.Tool = tool;
            page.Surface.ClearSelection();
        }
        if (!_preview) _markup.Content = CommandIcon(tool switch
        {
            PdfTool.Highlight => PdfGlyphs.Highlight, PdfTool.Underline => PdfGlyphs.Underline,
            PdfTool.Strikeout => PdfGlyphs.Strikeout, PdfTool.Note => PdfGlyphs.Note, PdfTool.Pan => PdfGlyphs.Hand,
            PdfTool.Crop => PdfGlyphs.Crop, PdfTool.Form => PdfGlyphs.Form, PdfTool.Place => PdfGlyphs.Text,
            _ => PdfGlyphs.Pen
        });
        Status(tool switch
        {
            PdfTool.Highlight or PdfTool.Underline or PdfTool.Strikeout => "拖动选择要标注的文字",
            PdfTool.Draw => "在页面上拖动以绘制",
            PdfTool.Note => "单击页面添加批注",
            PdfTool.Pan => "按住并拖动以平移页面",
            PdfTool.Crop => "拖动矩形以保留选区",
            PdfTool.Form => "点击高亮的表单字段",
            PdfTool.Place => "在页面中点击放置位置",
            _ => ""
        });
    }

    private void MarkSelection(PdfTool type)
    {
        if (ActiveSurface?.Selection is { } range) Mark(range.Start, range.Length, type);
    }

    private void Mark(int start, int length, PdfTool type)
    {
        if (_document?.CanAnnotate != true || _busy || _displayedPage != _page) return;
        int style = type == PdfTool.Underline ? PdfNative.Underline : type == PdfTool.Strikeout ? PdfNative.Strikeout : PdfNative.Highlight;
        _ = MutateAsync(document => document.Mark(_page, start, length, style), _page, "已添加文字标注", false);
    }

    private void AddNote(Point point)
    {
        if (_document?.CanAnnotate != true || _busy || _displayedPage != _page) return;
        var note = Prompt("添加批注", "", "保存批注", true, false);
        if (note is { Text.Length: > 0 })
            _ = MutateAsync(document => document.AddNote(_page, point, note.Value.Text), _page, "已添加批注", false);
    }

    private void EditNote(PdfComment note)
    {
        if (_document == null || _busy || _displayedPage != _page) return;
        bool editable = !_preview && _document.CanAnnotate;
        var edit = Prompt("PDF 批注", note.Text, editable ? "保存批注" : "关闭", true, editable, !editable);
        if (editable && edit is { } change && (change.Delete || change.Text != note.Text))
            _ = MutateAsync(document => document.ChangeNote(_page, note.Index, change.Delete ? null : change.Text),
                _page, change.Delete ? "已删除批注" : "已更新批注", false);
    }

    private (string Text, bool Delete)? Prompt(string title, string initial, string accept, bool multiline, bool deletable, bool readOnly = false)
    {
        var input = new TextBox
        {
            Text = initial, AcceptsReturn = multiline, TextWrapping = TextWrapping.Wrap, IsReadOnly = readOnly,
            MinHeight = multiline ? 98 : 32, MaxLength = multiline ? 12000 : 1000,
            VerticalScrollBarVisibility = multiline ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled
        };
        AutomationProperties.SetName(input, title);
        var content = new DockPanel { Margin = new Thickness(17) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(buttons, Dock.Bottom);
        content.Children.Add(buttons);
        content.Children.Add(input);
        var window = new Window
        {
            Title = title, Content = content, Width = 410, SizeToContent = SizeToContent.Height,
            ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        window.SetResourceReference(Window.BackgroundProperty, "Panel");
        window.SetResourceReference(Window.ForegroundProperty, "Ink");
        if (Window.GetWindow(this) is { } owner) window.Owner = owner;
        bool deleted = false;
        if (deletable) buttons.Children.Add(Action("删除批注", () => { deleted = true; window.DialogResult = true; }));
        var confirm = Action(accept, () => window.DialogResult = true);
        confirm.IsDefault = true;
        if (!readOnly) buttons.Children.Add(new Button { Content = "取消", IsCancel = true, Margin = new Thickness(2), MinHeight = 31 });
        buttons.Children.Add(confirm);
        window.Loaded += (_, _) => { input.Focus(); if (!multiline) input.SelectAll(); };
        return window.ShowDialog() == true ? (input.Text.Trim(), deleted) : null;
    }

    private void ShowPageMenu()
    {
        var menu = new ContextMenu();
        AddPageItems(menu);
        OpenMenu(_pages, menu);
    }

    private void AddPageItems(ItemsControl menu)
    {
        if (_document is not { CanEditPages: true } document) return;
        AddMenu(menu, "顺时针旋转", () => _ = MutateAsync(doc => doc.Rotate(_page, 1), _page, "已旋转页面", true), icon: PdfGlyphs.Rotate);
        AddMenu(menu, "逆时针旋转", () => _ = MutateAsync(doc => doc.Rotate(_page, -1), _page, "已旋转页面", true), icon: PdfGlyphs.Rotate);
        menu.Items.Add(new Separator());
        AddMenu(menu, "向前移动一页", () => _ = MutateAsync(doc => doc.Move(_page, _page - 1), _page - 1, "已移动页面", true), _page > 0, icon: PdfGlyphs.Up);
        AddMenu(menu, "向后移动一页", () => _ = MutateAsync(doc => doc.Move(_page, _page + 1), _page + 1, "已移动页面", true), _page + 1 < _pageTotal, icon: PdfGlyphs.Down);
        AddMenu(menu, "在当前页后插入 PDF…", () => _ = InsertAsync(), icon: PdfGlyphs.Add);
        AddMenu(menu, "删除当前页", ConfirmRemove, _pageTotal > 1, icon: PdfGlyphs.Delete);
        AddMenu(menu, "裁剪当前页", () => SetTool(PdfTool.Crop), icon: PdfGlyphs.Crop);
        menu.Items.Add(new Separator());
        AddMenu(menu, "将当前页另存为…", () => _ = ExtractAsync([_page]), document.CanCopy, icon: PdfGlyphs.Save);
        AddMenu(menu, "提取页码范围…", SplitRange, document.CanCopy, icon: PdfGlyphs.Pages);
        AddMenu(menu, "导出当前页为 PNG…", () => _ = ExportImageAsync(), document.CanCopy, icon: PdfGlyphs.Image);
    }

    private void ConfirmRemove()
    {
        if (_busy || _pageTotal <= 1) return;
        if (MessageBox.Show(Window.GetWindow(this), $"从工作副本删除第 {_page + 1} 页？", "删除 PDF 页面",
            MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        _ = MutateAsync(document => document.Remove(_page), _page, "已删除页面", true);
    }

    private async Task InsertAsync()
    {
        if (_document?.CanEditPages != true || _busy) return;
        var dialog = new OpenFileDialog { Title = "插入 PDF", Filter = "PDF 文档|*.pdf", CheckFileExists = true };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        string? password = null;
        PdfDocument? source = null;
        while (!_disposed && source == null)
        {
            try { source = await Task.Run(() => new PdfDocument(dialog.FileName, password), _lifetime.Token); }
            catch (PdfPasswordException)
            {
                password = PromptPassword(Path.GetFileName(dialog.FileName), password != null);
                if (password == null) return;
            }
            catch (OperationCanceledException) { return; }
            catch (Exception error) { Status(error.Message); return; }
        }
        if (source == null) return;
        try
        {
            int insert = _page + 1;
            await MutateAsync(document => document.Import(source, insert), insert, "已插入 PDF 页面", true);
        }
        finally { await Task.Run(source.Dispose); }
    }

    private string? PromptPassword(string name, bool retry)
    {
        var panel = new StackPanel { Margin = new Thickness(16) };
        var label = new TextBlock { Text = retry ? "密码不正确，请重试" : $"输入 {name} 的密码", TextWrapping = TextWrapping.Wrap };
        var entry = new PasswordBox { MinHeight = 32, Margin = new Thickness(0, 8, 0, 8) };
        var window = new Window
        {
            Title = "PDF 密码", Content = panel, Width = 370, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        if (Window.GetWindow(this) is { } owner) window.Owner = owner;
        window.SetResourceReference(Window.BackgroundProperty, "Panel");
        window.SetResourceReference(Window.ForegroundProperty, "Ink");
        panel.Children.Add(label);
        panel.Children.Add(entry);
        var open = Action("解锁", () => window.DialogResult = true);
        open.IsDefault = true;
        panel.Children.Add(open);
        window.Loaded += (_, _) => entry.Focus();
        return window.ShowDialog() == true ? entry.Password : null;
    }

    private async Task MutateAsync(Action<PdfDocument> edit, int page, string message, bool structural, bool bookmarks = false)
    {
        if (_document is not { } document || _busy || _preview || _disposed) return;
        bool wasDirty = IsDirty;
        _busy = true;
        Cancel(ref _renderJob);
        Cancel(ref _thumbnailJob);
        Cancel(ref _bookmarkJob);
        if (structural) Cancel(ref _searchJob);
        UpdateControls();
        PdfHistory? checkpoint = null;
        var token = _lifetime.Token;
        try
        {
            checkpoint = await Task.Run(() => Checkpoint(document, token), token);
            await Task.Run(() => edit(document), token);
            if (_disposed) return;
            if (checkpoint != null)
            {
                PushHistory(_undo, checkpoint);
                checkpoint = null;
            }
            else ClearHistory(_undo);
            ClearHistory(_redo);
            _revision = ++_nextRevision;
            if (!wasDirty) DirtyChanged?.Invoke(this, EventArgs.Empty);
            _pageTotal = document.Count;
            _page = Math.Clamp(page, 0, _pageTotal - 1);
            ActiveSurface?.ClearSelection();
            RebuildThumbnails();
            if (structural)
            {
                _searchInProgress = false;
                _lastQuery = "";
                _searchResults.Clear();
                _activeHit = null;
            }
            if (structural || bookmarks) RefreshBookmarks();
            Status(message);
        }
        catch (OperationCanceledException) { }
        catch (Exception failure) { if (!_disposed) Status(failure.Message); }
        finally
        {
            if (checkpoint != null) DeleteCheckpoint(checkpoint);
            _busy = false;
            if (!_disposed)
            {
                UpdateControls();
                RequestRender(structural);
            }
        }
    }

    private void SplitRange()
    {
        string suggested = _pageTotal == 1 ? "1" : $"1-{_pageTotal}";
        var input = Prompt("提取页码，如 1-3, 7", suggested, "提取", false, false);
        if (input is not { } chosen) return;
        if (!ParsePages(chosen.Text, _pageTotal, out int[] pages)) { Status("页码范围无效。示例：1-3, 7。"); return; }
        _ = ExtractAsync(pages);
    }

    internal static bool ParsePages(string value, int total, out int[] selected)
    {
        var pages = new List<int>();
        var seen = new HashSet<int>();
        selected = [];
        foreach (string item in value.Replace('，', ',').Split(',', StringSplitOptions.TrimEntries))
        {
            string[] span = item.Split('-', StringSplitOptions.TrimEntries);
            if (span.Length > 2 || !int.TryParse(span[0], NumberStyles.None, CultureInfo.InvariantCulture, out int first)) return false;
            int last = first;
            if (span.Length == 2 && !int.TryParse(span[1], NumberStyles.None, CultureInfo.InvariantCulture, out last)) return false;
            if (first < 1 || last < first || last > total) return false;
            for (int page = first; page <= last; page++)
                if (seen.Add(page)) pages.Add(page - 1);
        }
        selected = pages.ToArray();
        return selected.Length > 0;
    }

    private async Task ExtractAsync(int[] pages)
    {
        string suffix = pages.Length == 1 ? $" - 第 {pages[0] + 1} 页.pdf" : " - 提取页面.pdf";
        await SavePdfAsync(suffix, pages);
    }

    private string? Destination(string title, string name, string extension, string filter)
    {
        var dialog = new SaveFileDialog { Title = title, FileName = Path.GetFileNameWithoutExtension(_path) + name, DefaultExt = extension, Filter = filter, AddExtension = true };
        return dialog.ShowDialog(Window.GetWindow(this)) == true ? dialog.FileName : null;
    }

    private async Task<bool> SavePdfAsync(string suggested, int[]? pages)
    {
        if (_document is not { } document || _disposed || _busy || _preview) return false;
        string? path = Destination(pages == null ? "另存为 PDF" : "导出所选 PDF 页面", suggested, ".pdf", "PDF 文档|*.pdf");
        if (path == null) return false;
        _busy = true;
        UpdateControls();
        Status("正在写入 PDF…");
        try
        {
            await Task.Run(() => document.Save(path, _revision > 0, pages), _lifetime.Token);
            if (_disposed) return false;
            if (pages == null)
            {
                bool dirty = IsDirty;
                _savedRevision = _revision;
                if (dirty) DirtyChanged?.Invoke(this, EventArgs.Empty);
            }
            Status("已保存 " + Path.GetFileName(path));
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception error) { if (!_disposed) Status(error.Message); return false; }
        finally { _busy = false; if (!_disposed) UpdateControls(); }
    }

    public Task<bool> SaveAsAsync() => SavePdfAsync(" - 副本.pdf", null);

    private async Task ExportImageAsync()
    {
        if (_document is not { CanCopy: true } document || _busy) return;
        string? path = Destination("导出页面为 PNG", $" - 第 {_page + 1} 页.png", ".png", "PNG 图像|*.png");
        if (path == null) return;
        _busy = true;
        UpdateControls();
        string temporary = Path.Combine(Path.GetDirectoryName(path)!, $".vieweverything-{Guid.NewGuid():N}.png");
        try
        {
            int page = _page;
            await Task.Run(() =>
            {
                var image = document.Render(page, 4200, 4200, false, _lifetime.Token).Bitmap;
                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
                using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) encoder.Save(file);
                File.Move(temporary, path, true);
            }, _lifetime.Token);
            Status("已保存 " + Path.GetFileName(path));
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (!_disposed) Status(error.Message); }
        finally
        {
            try { File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            _busy = false;
            if (!_disposed) UpdateControls();
        }
    }

    private async Task PrintAsync()
    {
        if (_document is not { CanPrint: true } document || _busy || _preview) return;
        var dialog = new PrintDialog
        {
            UserPageRangeEnabled = true, CurrentPageEnabled = true,
            MinPage = 1, MaxPage = (uint)_pageTotal, PageRange = new PageRange(1, _pageTotal)
        };
        try
        {
            if (dialog.ShowDialog() != true) return;
            _busy = true;
            UpdateControls();
            Status("正在准备打印…");
            await System.Windows.Threading.Dispatcher.Yield();
            int start = dialog.PageRangeSelection switch
            {
                PageRangeSelection.UserPages => Math.Clamp(dialog.PageRange.PageFrom - 1, 0, _pageTotal - 1),
                PageRangeSelection.CurrentPage => _page,
                _ => 0
            };
            int end = dialog.PageRangeSelection switch
            {
                PageRangeSelection.UserPages => Math.Clamp(dialog.PageRange.PageTo - 1, start, _pageTotal - 1),
                PageRangeSelection.CurrentPage => _page,
                _ => _pageTotal - 1
            };
            dialog.PrintDocument(new PdfPrintPaginator(document, start, end,
                new Size(dialog.PrintableAreaWidth, dialog.PrintableAreaHeight)), Path.GetFileName(_path));
            Status("已发送到打印机");
        }
        catch (Exception error) { if (!_disposed) Status(error.Message); }
        finally { _busy = false; if (!_disposed) UpdateControls(); }
    }

    private sealed class PdfPrintPaginator(PdfDocument document, int start, int end, Size format) : DocumentPaginator
    {
        public override bool IsPageCountValid => true;
        public override int PageCount => end - start + 1;
        public override IDocumentPaginatorSource Source => null!;
        public override Size PageSize { get; set; } = format;

        public override DocumentPage GetPage(int pageNumber)
        {
            if (pageNumber < 0 || pageNumber >= PageCount) return DocumentPage.Missing;
            Size points = document.PageSize(start + pageNumber);
            double width = Math.Max(1, PageSize.Width - 34);
            double height = Math.Max(1, PageSize.Height - 34);
            double scale = Math.Min(width / points.Width, height / points.Height);
            Size display = new(points.Width * scale, points.Height * scale);
            double dpi = document.CanPrintHighQuality ? 240 : 130;
            var bitmap = document.Render(start + pageNumber, display.Width * dpi / 96, display.Height * dpi / 96, false, printing: true).Bitmap;
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                var position = new Point((PageSize.Width - display.Width) / 2, (PageSize.Height - display.Height) / 2);
                dc.DrawImage(bitmap, new Rect(position, display));
            }
            return new DocumentPage(visual, PageSize, new Rect(PageSize), new Rect(PageSize));
        }
    }
}
