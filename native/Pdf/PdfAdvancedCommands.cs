using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ViewEverything.Native;

public sealed partial class PdfView
{
    private sealed record PdfHistory(string Path, int Page, int Revision, long Bytes);
    private readonly List<PdfHistory> _undo = [];
    private readonly List<PdfHistory> _redo = [];
    private int _nextRevision;
    private BitmapSource? _pendingMark;
    private double _pendingMarkWidth;
    private string _pendingDescription = "";

    private PdfHistory? Checkpoint(PdfDocument document, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!File.Exists(_path) || new FileInfo(_path).Length > 64L * 1024 * 1024) return null;
        string path = Path.Combine(Path.GetTempPath(), $".ViewEverything-PDF-{Guid.NewGuid():N}.tmp");
        try
        {
            document.Save(path, _revision > 0);
            return new PdfHistory(path, _page, _revision, new FileInfo(path).Length);
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private static void DeleteCheckpoint(PdfHistory history)
    {
        try { File.Delete(history.Path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void ClearHistory(List<PdfHistory> stack)
    {
        foreach (var file in stack) DeleteCheckpoint(file);
        stack.Clear();
    }

    private static void PushHistory(List<PdfHistory> stack, PdfHistory entry)
    {
        stack.Add(entry);
        while (stack.Count > 12 || stack.Count > 1 && stack.Sum(item => item.Bytes) > 150L * 1024 * 1024)
        {
            DeleteCheckpoint(stack[0]);
            stack.RemoveAt(0);
        }
    }

    private async Task ReplayPdfAsync(bool undo)
    {
        if (_document is not { } document || _disposed || _busy || _preview) return;
        var from = undo ? _undo : _redo;
        var to = undo ? _redo : _undo;
        if (from.Count == 0) return;
        PdfHistory restore = from[^1];
        var token = _lifetime.Token;
        _busy = true;
        Cancel(ref _renderJob);
        Cancel(ref _thumbnailJob);
        Cancel(ref _searchJob);
        UpdateControls();
        PdfHistory? alternate = null;
        PdfDocument? restored = null;
        try
        {
            alternate = await Task.Run(() => Checkpoint(document, token), token);
            restored = await Task.Run(() => new PdfDocument(restore.Path, _workingPassword), token);
            if (_disposed) return;
            if (alternate != null)
            {
                PushHistory(to, alternate);
                alternate = null;
            }
            from.RemoveAt(from.Count - 1);
            DeleteCheckpoint(restore);
            bool dirty = IsDirty;
            _document = restored;
            restored = null;
            _pageTotal = _document.Count;
            _page = Math.Clamp(restore.Page, 0, _pageTotal - 1);
            _revision = restore.Revision;
            _activeHit = null;
            _lastQuery = "";
            _searchResults.Clear();
            _searchInProgress = false;
            ActiveSurface?.ClearSelection();
            RebuildThumbnails();
            RefreshBookmarks();
            _ = Task.Run(document.Dispose);
            if (dirty != IsDirty) DirtyChanged?.Invoke(this, EventArgs.Empty);
            Status(undo ? "已撤销 PDF 编辑" : "已重做 PDF 编辑");
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (!_disposed) Status(error.Message); }
        finally
        {
            if (alternate != null) DeleteCheckpoint(alternate);
            if (restored != null) await Task.Run(restored.Dispose);
            _busy = false;
            if (!_disposed) { UpdateControls(); RequestRender(true); }
        }
    }

    private void OpenFileMenu()
    {
        if (_document is not { } document) return;
        var menu = new ContextMenu();
        AddMenu(menu, "上一页", () => Go(_page - 1), _page > 0, icon: PdfGlyphs.Left);
        AddMenu(menu, "下一页", () => Go(_page + 1), _page + 1 < _pageTotal, icon: PdfGlyphs.Right);
        AddMenu(menu, _continuousMode ? "单页显示" : "连续显示", SwitchPageLayout, icon: PdfGlyphs.Pages);
        AddMenu(menu, "全屏演示", () => _ = PresentAsync(), icon: PdfGlyphs.Fullscreen);
        if (_preview)
        {
            OpenMenu(_fileMenu, menu);
            return;
        }

        if (_compactToolbar && (_saveCommands.Visibility!=Visibility.Visible || _secondaryCommands.Visibility!=Visibility.Visible))
        {
            menu.Items.Add(new Separator());
            if (_saveCommands.Visibility != Visibility.Visible)
            {
                AddMenu(menu, "打印", () => _ = PrintAsync(), document.CanPrint, "Ctrl+P", PdfGlyphs.Print);
                AddMenu(menu, "另存为 PDF", () => _ = SaveAsAsync(), keys: "Ctrl+S", icon: PdfGlyphs.Save);
            }
            if (_secondaryCommands.Visibility != Visibility.Visible)
            {
                AddMenu(menu, "复制选中文字", CopySelection, document.CanCopy && ActiveSurface?.Selection.HasValue == true, "Ctrl+C", PdfGlyphs.Copy);
                var drawing = new MenuItem { Header = "标注工具", Icon = CommandIcon(PdfGlyphs.Pen) };
                AddMarkupItems(drawing);
                menu.Items.Add(drawing);
                var pages = new MenuItem { Header = "页面编辑", Icon = CommandIcon(PdfGlyphs.Pages), IsEnabled = document.CanEditPages };
                AddPageItems(pages);
                menu.Items.Add(pages);
            }
        }
        menu.Items.Add(new Separator());
        AddMenu(menu, "撤销", () => _ = ReplayPdfAsync(true), _undo.Count > 0, "Ctrl+Z", PdfGlyphs.Undo);
        AddMenu(menu, "重做", () => _ = ReplayPdfAsync(false), _redo.Count > 0, "Ctrl+Y", PdfGlyphs.Redo);
        menu.Items.Add(new Separator());
        AddMenu(menu, "添加书签…", () => _ = AddUserBookmarkAsync(), document.CanAnnotate, icon: PdfGlyphs.Bookmark);
        AddMenu(menu, "移除书签", () => _ = RemoveUserBookmarkAsync(), document.CanAnnotate, icon: PdfGlyphs.Delete);
        menu.Items.Add(new Separator());
        AddMenu(menu, "将本页导出为 PNG…", () => _ = ExportImageAsync(), document.CanCopy, icon: PdfGlyphs.Image);
        AddMenu(menu, "导出本页文字…", () => _ = ExportPageTextAsync(), document.CanCopy, icon: PdfGlyphs.Text);
        AddMenu(menu, "导出加密 PDF 副本…", () => _ = RewriteAsync(true), document.CanRewrite, icon: PdfGlyphs.Lock);
        AddMenu(menu, "无损压缩…", () => _ = RewriteAsync(false), document.CanRewrite, icon: PdfGlyphs.Compress);
        OpenMenu(_fileMenu, menu);
    }

    private async Task AddUserBookmarkAsync()
    {
        if (_document is not { CanAnnotate: true } document || _busy) return;
        int at = _page;
        try
        {
            string current = await Task.Run(() => document.PageBookmark(at), _lifetime.Token);
            if (_disposed || _page != at || _busy) return;
            var result = Prompt("添加此页书签", current.Length == 0 ? $"第 {at + 1} 页" : current, "保存书签", false, false);
            if (result is { Text.Length: > 0 } bookmark && bookmark.Text != current)
                await MutateAsync(value => value.UpdateBookmark(at, bookmark.Text), at, "已保存书签", false, true);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (!_disposed) Status(error.Message); }
    }

    private async Task RemoveUserBookmarkAsync()
    {
        if (_document is not { CanAnnotate: true } document || _busy) return;
        int at = _page;
        try
        {
            string title = await Task.Run(() => document.PageBookmark(at), _lifetime.Token);
            if (_disposed || _page != at || _busy) return;
            if (title.Length == 0) { Status("当前页没有书签。"); return; }
            await MutateAsync(value => value.UpdateBookmark(at, null), at, "已移除书签", false, true);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (!_disposed) Status(error.Message); }
    }

    private async Task ExportPageTextAsync()
    {
        if (_document is not { CanCopy: true } document || _busy) return;
        int page = _page;
        string? target = Destination("导出本页文字", $" - 第 {page + 1} 页.txt", ".txt", "文本文件|*.txt");
        if (target == null) return;
        _busy = true;
        UpdateControls();
        try
        {
            string output = await Task.Run(() => document.PageText(page), _lifetime.Token);
            await Ui.Write(target, async stream =>
            {
                await using var writer = new StreamWriter(stream, new UTF8Encoding(true), 4096, true);
                await writer.WriteAsync(output);
            });
            if (!_disposed) Status("已导出 " + Path.GetFileName(target));
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (!_disposed) Status(error.Message); }
        finally { _busy = false; if (!_disposed) UpdateControls(); }
    }

    private string? NewExportPassword()
    {
        var first = new PasswordBox { MinHeight = 30, Margin = new Thickness(0, 6, 0, 8), MaxLength = 127 };
        var repeat = new PasswordBox { MinHeight = 30, Margin = new Thickness(0, 6, 0, 8), MaxLength = 127 };
        AutomationProperties.SetName(first, "打开密码");
        AutomationProperties.SetName(repeat, "确认打开密码");
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock { Text = "打开密码（至少 8 个字符）" });
        panel.Children.Add(first);
        panel.Children.Add(new TextBlock { Text = "确认打开密码" });
        panel.Children.Add(repeat);
        var feedback = new TextBlock { TextWrapping = TextWrapping.Wrap };
        feedback.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        panel.Children.Add(feedback);
        var window = Dialog("加密 PDF 副本（AES-256）", panel);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        panel.Children.Add(actions);
        actions.Children.Add(new Button { Content = "取消", IsCancel = true, Margin = new Thickness(2), MinHeight = 31 });
        var accept = Action("继续", () =>
        {
            if (first.Password.Length < 8) feedback.Text = "请输入至少 8 个字符的密码。";
            else if (Encoding.UTF8.GetByteCount(first.Password) > 127) feedback.Text = "密码的 UTF-8 编码不能超过 127 字节。";
            else if (first.Password != repeat.Password) feedback.Text = "两次输入的密码不一致。";
            else window.DialogResult = true;
        });
        accept.IsDefault = true;
        actions.Children.Add(accept);
        window.Loaded += (_, _) => first.Focus();
        return window.ShowDialog() == true ? first.Password : null;
    }

    private async Task RewriteAsync(bool protect)
    {
        if (_document is not { CanRewrite: true } document || _busy || _disposed || _preview) return;
        string? password = protect ? NewExportPassword() : null;
        if (protect && password == null) return;
        string? file = Destination(protect ? "导出加密 PDF 副本" : "导出无损压缩 PDF", protect ? " - 加密副本.pdf" : " - 压缩副本.pdf", ".pdf", "PDF 文档|*.pdf");
        if (file == null) return;
        if (string.Equals(Path.GetFullPath(file), Path.GetFullPath(_path), StringComparison.OrdinalIgnoreCase))
        {
            Status("请为导出的副本选择不同的文件名。");
            return;
        }
        _busy = true;
        UpdateControls();
        Status(protect ? "正在加密并验证 PDF…" : "正在无损压缩 PDF…");
        try
        {
            bool edited = _revision > 0;
            var token = _lifetime.Token;
            var sizes = await Task.Run(() => document.RewriteCopy(file, edited, password, token), token);
            if (_disposed) return;
            bool wasDirty = IsDirty;
            _savedRevision = _revision;
            if (wasDirty) DirtyChanged?.Invoke(this, EventArgs.Empty);
            Status(protect ? "已导出加密 PDF" : sizes.Output < sizes.Original
                ? $"已减少 {(sizes.Original - sizes.Output) / (double)sizes.Original:P1} 的文件大小"
                : "当前副本已经过压缩，已保存原大小。");
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (!_disposed) Status(error.Message); }
        finally { _busy = false; if (!_disposed) UpdateControls(); }
    }

    private void FillField(PdfField field)
    {
        if (_preview || _busy || _page != _displayedPage || _document?.CanFill != true || field.ReadOnly) return;
        int page = _page;
        if (field.Type is 2 or 3)
        {
            _ = MutateAsync(document => document.Fill(page, field, null, null), page, "已填写表单", false);
            return;
        }
        if (field.Type is 4 or 5 && field.Options.Length > 0)
        {
            int? choice = PromptChoice(field);
            if (choice is { } index)
                _ = MutateAsync(document => document.Fill(page, field, null, index), page, "已填写表单", false);
            return;
        }
        var result = Prompt(field.Name.Length == 0 ? "填写 PDF 字段" : field.Name, field.Value, "确认填写", true, false);
        if (result is { } fieldValue && fieldValue.Text != field.Value)
            _ = MutateAsync(document => document.Fill(page, field, fieldValue.Text, null), page, "已填写表单", false);
    }

    private int? PromptChoice(PdfField field)
    {
        var choice = new ComboBox
        {
            ItemsSource = field.Options, SelectedIndex = field.Selected.FirstOrDefault(-1), MinHeight = 31, Margin = new Thickness(0, 0, 0, 9),
            MaxDropDownHeight = 290
        };
        AutomationProperties.SetName(choice, "表单选项");
        var content = new StackPanel { Margin = new Thickness(16) };
        var window = Dialog(field.Name.Length == 0 ? "选择表单选项" : field.Name, content);
        content.Children.Add(choice);
        var button = Action("确认填写", () => { if (choice.SelectedIndex >= 0) window.DialogResult = true; });
        button.IsDefault = true;
        content.Children.Add(button);
        return window.ShowDialog() == true ? choice.SelectedIndex : null;
    }

    private Window Dialog(string title, UIElement content)
    {
        var window = new Window
        {
            Title = title, Width = 430, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            Content = content, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        if (Window.GetWindow(this) is { } owner) window.Owner = owner;
        window.SetResourceReference(Window.BackgroundProperty, "Panel");
        window.SetResourceReference(Window.ForegroundProperty, "Ink");
        return window;
    }

    private void StartTypedMark()
    {
        var result = Prompt("放置输入文字", "", "选择放置位置", true, false);
        if (result is not { Text.Length: > 0 } entered) return;
        string text = entered.Text.Length > 320 ? entered.Text[..320] : entered.Text;
        var font = new Typeface(new FontFamily("Segoe UI, Microsoft YaHei UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var formatted = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, font, 35,
            Brushes.Black, 1) { MaxTextWidth = 1040, MaxTextHeight = 700, Trimming = TextTrimming.CharacterEllipsis };
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen()) drawing.DrawText(formatted, new Point(5, 3));
        _pendingMark = Capture(visual, formatted.Width + 10, formatted.Height + 7);
        _pendingMarkWidth = Math.Clamp(_pendingMark.PixelWidth * .36, 16, 390);
        _pendingDescription = text;
        SetTool(PdfTool.Place);
    }

    private static BitmapSource Capture(Visual visual, double width, double height)
    {
        var bitmap = new RenderTargetBitmap(Math.Max(1, (int)Math.Ceiling(width)), Math.Max(1, (int)Math.Ceiling(height)), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    private void StartSignature()
    {
        var canvas = new SignaturePad { Width = 380, Height = 138 };
        AutomationProperties.SetName(canvas, "手写签名绘制区");
        var content = new StackPanel { Margin = new Thickness(16) };
        var window = Dialog("手写签名", content);
        content.Children.Add(new TextBlock { Text = "用鼠标或手写笔签名", Margin = new Thickness(0, 0, 0, 8) });
        content.Children.Add(canvas);
        var tools = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        content.Children.Add(tools);
        tools.Children.Add(Action("清空", canvas.Clear));
        tools.Children.Add(new Button { Content = "取消", IsCancel = true, Margin = new Thickness(2), MinHeight = 31 });
        tools.Children.Add(Action("选取放置位置", () => { if (canvas.HasInk) window.DialogResult = true; }));
        if (window.ShowDialog() != true) return;
        _pendingMark = canvas.CaptureMark();
        _pendingMarkWidth = Math.Clamp(_pendingMark.PixelWidth * .24, 45, 165);
        _pendingDescription = "手写签名图形";
        SetTool(PdfTool.Place);
    }

    private void PlaceMark(Point point)
    {
        if (_pendingMark is not { } bitmap || _page != _displayedPage || _busy || _preview) return;
        double width = _pendingMarkWidth;
        string description = _pendingDescription;
        _pendingMark = null;
        SetTool(PdfTool.Select);
        _ = MutateAsync(document => document.StampBitmap(_page, point, bitmap, width, description), _page, "已放置标记", false);
    }

    private sealed class SignaturePad : FrameworkElement
    {
        private readonly List<List<Point>> _strokes = [];
        private static readonly Pen Stroke = new(Brushes.Black, 2.4) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        private bool _dragging;
        internal bool HasInk => _strokes.Any(stroke => stroke.Count > 1);
        internal void Clear() { _strokes.Clear(); InvalidateVisual(); }
        protected override void OnRender(DrawingContext dc)
        {
            dc.DrawRectangle(Brushes.White, new Pen(Brushes.Silver, 1), new Rect(RenderSize));
            dc.DrawLine(new Pen(Brushes.LightGray, .8), new Point(14, ActualHeight * .75), new Point(ActualWidth - 14, ActualHeight * .75));
            Draw(dc, default, 1);
        }
        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            _dragging = CaptureMouse();
            if (!_dragging) return;
            _strokes.Add([e.GetPosition(this)]);
            e.Handled = true;
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (!_dragging || e.LeftButton != MouseButtonState.Pressed) return;
            var point = e.GetPosition(this);
            var stroke = _strokes[^1];
            if (stroke.Count < 8192 && (stroke[^1] - point).Length > 1) stroke.Add(point);
            InvalidateVisual();
        }
        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (!_dragging) return;
            _dragging = false;
            ReleaseMouseCapture();
            e.Handled = true;
        }
        private void Draw(DrawingContext dc, Vector shift, double scale)
        {
            foreach (var path in _strokes)
                for (int i = 1; i < path.Count; i++)
                {
                    var a = path[i - 1] + shift;
                    var b = path[i] + shift;
                    dc.DrawLine(Stroke, new Point(a.X * scale, a.Y * scale), new Point(b.X * scale, b.Y * scale));
                }
        }
        internal BitmapSource CaptureMark()
        {
            var points = _strokes.SelectMany(path => path).ToArray();
            double x = points.Min(point => point.X), y = points.Min(point => point.Y);
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen()) Draw(dc, new Vector(-x + 4, -y + 4), 2);
            return Capture(visual, (points.Max(point => point.X) - x + 8) * 2,
                (points.Max(point => point.Y) - y + 8) * 2);
        }
    }

    private async Task PresentAsync()
    {
        if (_document is not { } document || _presenting || _busy) return;
        _presenting = true;
        var bitmap = new Image { Stretch = Stretch.Uniform, Margin = new Thickness(28, 17, 28, 12) };
        RenderOptions.SetBitmapScalingMode(bitmap, BitmapScalingMode.HighQuality);
        var screen = new DockPanel { Background = Brushes.Black };
        var controls = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 14) };
        var label = new TextBlock { Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 14, 0) };
        DockPanel.SetDock(controls, Dock.Bottom);
        screen.Children.Add(controls);
        screen.Children.Add(bitmap);
        var window = new Window
        {
            Title = "PDF 全屏演示", WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Content = screen,
            WindowState = WindowState.Maximized, ShowInTaskbar = false, Background = Brushes.Black
        };
        if (Window.GetWindow(this) is { } owner) window.Owner = owner;
        int page = _page;
        var job = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        CancellationTokenSource? render = null;
        async Task ShowPage(int requested)
        {
            page = Math.Clamp(requested, 0, _pageTotal - 1);
            int index = page;
            label.Text = $"{index + 1} / {_pageTotal}";
            Cancel(ref render);
            render = CancellationTokenSource.CreateLinkedTokenSource(job.Token);
            var token = render.Token;
            Size display = new(Math.Max(300, bitmap.ActualWidth), Math.Max(300, bitmap.ActualHeight));
            try
            {
                var snapshot = await Task.Run(() => document.Render(index, display.Width * 1.5, display.Height * 1.5, false, token), token);
                if (!token.IsCancellationRequested) bitmap.Source = snapshot.Bitmap;
            }
            catch (OperationCanceledException) { }
            catch (Exception error) { if (!token.IsCancellationRequested) label.Text = error.Message; }
        }
        var previous = Action("‹", () => _ = ShowPage(page - 1), "上一页");
        var next = Action("›", () => _ = ShowPage(page + 1), "下一页");
        var close = Action("退出（Esc）", window.Close);
        previous.Foreground = next.Foreground = close.Foreground = Brushes.White;
        controls.Children.Add(previous);
        controls.Children.Add(label);
        controls.Children.Add(next);
        controls.Children.Add(close);
        window.PreviewKeyDown += (_, key) =>
        {
            switch (key.Key)
            {
                case Key.Escape: window.Close(); break;
                case Key.Right or Key.Space or Key.PageDown: _ = ShowPage(page + 1); break;
                case Key.Left or Key.PageUp: _ = ShowPage(page - 1); break;
                case Key.Home: _ = ShowPage(0); break;
                case Key.End: _ = ShowPage(_pageTotal - 1); break;
                default: return;
            }
            key.Handled = true;
        };
        window.Loaded += (_, _) => _ = ShowPage(page);
        try
        {
            window.ShowDialog();
            if (!_disposed) Go(page);
            await Task.CompletedTask;
        }
        finally { Cancel(ref render); job.Dispose(); _presenting = false; }
    }
}
