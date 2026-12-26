using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace ViewEverything.Native;

public sealed partial class PdfView : UserControl, IDocumentView
{
    private readonly string _path;
    private readonly bool _preview;
    private readonly DockPanel _root = new();
    private readonly WrapPanel _toolbar = new() { Margin = new Thickness(9, 4, 9, 4) };
    private readonly TextBlock _status = new() { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly Grid _workspace = new();
    private readonly ColumnDefinition _sidebarColumn = new() { Width = new GridLength(180) };
    private readonly DockPanel _sidebar = new();
    private readonly GridSplitter _splitter = new() { Width = 4, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Stretch };
    private readonly Grid _sideBody = new();
    private readonly ListBox _previews = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent };
    private readonly TreeView _bookmarks = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent };
    private readonly ListBox _matches = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent };
    private readonly ObservableCollection<PdfHit> _searchResults = [];
    private readonly ScrollViewer _scroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
    private readonly Border _paper = new() { Background = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(22, 20, 22, 26) };
    private readonly PdfPageSurface _surface = new() { Focusable = true };
    private readonly TextBox _pageEntry = Field(45, "页码");
    private readonly TextBlock _pageCount = new() { Text = "/ …", Margin = new Thickness(1, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox _query = Field(142, "搜索文本");
    private readonly Border _screenMessage = new() { Padding = new Thickness(24), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _screenControls = new() { MaxWidth = 390 };
    private readonly List<UIElement> _documentControls = [];
    private readonly Dictionary<int, BitmapSource> _thumbnailCache = [];
    private readonly Dictionary<int, Size> _pageSizes = [];
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _renderJob;
    private CancellationTokenSource? _searchJob;
    private CancellationTokenSource? _thumbnailJob;
    private CancellationTokenSource? _bookmarkJob;
    private readonly DispatcherTimer _resizeTimer;
    private PdfDocument? _document;
    private PdfSnapshot? _snapshot;
    private PdfHit? _activeHit;
    private Button _scaleButton = null!;
    private Button _previous = null!;
    private Button _next = null!;
    private Button _copy = null!;
    private Button _print = null!;
    private Button _save = null!;
    private Button _fileMenu = null!;
    private Button _pages = null!;
    private Button _markup = null!;
    private int _page;
    private int _displayedPage = -1;
    private int _pageTotal;
    private int _revision;
    private int _savedRevision;
    private int _thumbnailGeneration;
    private double _zoom = 1;
    private FitMode _fit = FitMode.Page;
    private bool _disposed;
    private bool _busy;
    private bool _showSidebar;
    private bool _previewsChanging;
    private bool _started;
    private bool _presenting;
    private string? _workingPassword;
    private Point _dragOrigin;
    private int _dragIndex = -1;

    private enum FitMode { Page, Width, Actual }

    public bool IsDirty => _revision != _savedRevision;
    public event EventHandler? DirtyChanged;

    public PdfView(string path, bool preview)
    {
        _path = path;
        _preview = preview;
        _showSidebar = !preview;
        Content = _root;
        _root.SetResourceReference(Panel.BackgroundProperty, "Panel");
        _status.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        _pageCount.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        Focusable = true;

        var toolBorder = new Border { Child = _toolbar, BorderThickness = new Thickness(0, 0, 0, 1) };
        toolBorder.SetResourceReference(Border.BorderBrushProperty, "Line");
        DockPanel.SetDock(toolBorder, Dock.Top);
        _root.Children.Add(toolBorder);
        var statusBorder = new Border { Child = _status, Padding = new Thickness(13, 4, 13, 4), BorderThickness = new Thickness(0, 1, 0, 0) };
        statusBorder.SetResourceReference(Border.BorderBrushProperty, "Line");
        DockPanel.SetDock(statusBorder, Dock.Bottom);
        _root.Children.Add(statusBorder);
        _root.Children.Add(_workspace);

        _workspace.ColumnDefinitions.Add(_sidebarColumn);
        _workspace.ColumnDefinitions.Add(new ColumnDefinition());
        _workspace.Children.Add(_sidebar);
        _workspace.Children.Add(_splitter);
        _splitter.SetResourceReference(BackgroundProperty, "Line");
        var reader = new Grid();
        reader.SetResourceReference(Panel.BackgroundProperty, "Canvas");
        Grid.SetColumn(reader, 1);
        _workspace.Children.Add(reader);
        reader.Children.Add(_scroll);
        _scroll.Content = _paper;
        _paper.Child = _surface;
        _paper.Visibility = Visibility.Hidden;
        _paper.Effect = new System.Windows.Media.Effects.DropShadowEffect
        {
            BlurRadius = 19, ShadowDepth = 3, Opacity = .20, Direction = 270,
            Color = Color.FromRgb(20, 27, 37), RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance
        };
        _screenMessage.Child = _screenControls;
        reader.Children.Add(_screenMessage);
        _matches.ItemsSource = _searchResults;
        _surface.Scroller = _scroll;
        _surface.Tool = PdfTool.Select;
        _surface.MarkRequested = Mark;
        _surface.DrawRequested = points => _ = MutateAsync(doc => doc.Draw(_page, points), _page, "已添加手绘标注", false);
        _surface.NoteRequested = AddNote;
        _surface.ExistingNoteRequested = EditNote;
        _surface.FieldRequested = FillField;
        _surface.PlaceRequested = PlaceMark;
        _surface.CropRequested = rectangle => _ = MutateAsync(document => document.Crop(_page, rectangle), _page, "已裁剪页面", true);
        _surface.SelectionChanged += UpdateControls;
        _surface.ContextMenu = CreatePageMenu();

        BuildToolbar();
        BuildSidebar();
        ShowSidebar(_showSidebar);
        UpdateControls();
        ShowMessage("正在打开 PDF…");
        _resizeTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(125) };
        _resizeTimer.Tick += (_, _) => { _resizeTimer.Stop(); RequestRender(); };
        _scroll.SizeChanged += (_, _) =>
        {
            if (_document == null || _disposed) return;
            _resizeTimer.Stop();
            _resizeTimer.Start();
        };
        _scroll.PreviewMouseWheel += (_, e) =>
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
            Zoom(e.Delta > 0 ? 1.15 : 1 / 1.15);
            e.Handled = true;
        };
        PreviewKeyDown += HandleKeys;
        Loaded += (_, _) =>
        {
            if (_started) return;
            _started = true;
            _ = OpenAsync(null);
        };
    }

    private static TextBox Field(double width, string label)
    {
        var field = new TextBox { Width = width, MinHeight = 30, Margin = new Thickness(3), VerticalContentAlignment = VerticalAlignment.Center, ToolTip = label };
        AutomationProperties.SetName(field, label);
        return field;
    }

    private static Button Action(string label, Action click, string? tip = null)
    {
        var button = new Button { Content = label, ToolTip = tip, Margin = new Thickness(2), MinHeight = 31, VerticalAlignment = VerticalAlignment.Center };
        button.Click += (_, _) => click();
        AutomationProperties.SetName(button, tip ?? label);
        return button;
    }

    private Button Tool(string label, Action click, string? tip = null, bool requiresDocument = true)
    {
        var item = Action(label, click, tip);
        _toolbar.Children.Add(item);
        if (requiresDocument) _documentControls.Add(item);
        return item;
    }

    private void Separate()
    {
        var line = new Border { Width = 1, Height = 19, Margin = new Thickness(5, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center };
        line.SetResourceReference(Border.BackgroundProperty, "Line");
        _toolbar.Children.Add(line);
    }

    private static void AddMenu(ContextMenu menu, string title, Action action, bool enabled = true, string? keys = null)
    {
        var item = new MenuItem { Header = title, IsEnabled = enabled, InputGestureText = keys ?? "" };
        item.Click += (_, _) => action();
        menu.Items.Add(item);
    }

    private static void OpenMenu(Button parent, ContextMenu menu)
    {
        parent.ContextMenu = menu;
        menu.PlacementTarget = parent;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void BuildToolbar()
    {
        Tool("▤", () => ShowSidebar(!_showSidebar), "显示或隐藏侧栏", false);
        _previous = Tool("‹", () => Go(_page - 1), "上一页");
        _toolbar.Children.Add(_pageEntry);
        _toolbar.Children.Add(_pageCount);
        _documentControls.Add(_pageEntry);
        _pageEntry.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            CommitPageEntry();
            _surface.Focus();
            e.Handled = true;
        };
        _pageEntry.LostKeyboardFocus += (_, _) => RefreshPageLabel();
        _pageEntry.GotKeyboardFocus += (_, _) => { _pageEntry.Text = (_page + 1).ToString(CultureInfo.InvariantCulture); _pageEntry.SelectAll(); };
        _next = Tool("›", () => Go(_page + 1), "下一页");
        Separate();
        Tool("−", () => Zoom(1 / 1.2), "缩小");
        _scaleButton = Tool("整页", ShowScaleMenu, "页面缩放");
        Tool("+", () => Zoom(1.2), "放大");
        Separate();
        _query.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            if (_query.Text.Trim() == _lastQuery) FindNext((Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? -1 : 1);
            else StartSearch();
            e.Handled = true;
        };
        _documentControls.Add(_query);
        _toolbar.Children.Add(_query);
        Tool("搜索", StartSearch, "搜索（Ctrl+F）");
        if (!_preview)
        {
            Separate();
            _copy = Tool("复制", CopySelection, "复制选中文字（Ctrl+C）");
            _markup = Tool("标注 ⌄", ShowMarkupMenu, "高亮、笔迹与批注");
            _pages = Tool("页面 ⌄", ShowPageMenu, "旋转、插入和提取页面");
            _print = Tool("打印", () => _ = PrintAsync(), "打印（Ctrl+P）");
            _save = Tool("另存为", () => _ = SaveAsAsync(), "另存为（Ctrl+S）");
            _fileMenu = Tool("…", OpenFileMenu, "编辑历史、导出和演示");
        }
    }

    private void BuildSidebar()
    {
        var switches = new WrapPanel { Margin = new Thickness(5, 6, 5, 6) };
        switches.Children.Add(Action("页面", () => SidebarContent(_previews)));
        switches.Children.Add(Action("目录", () =>
        {
            SidebarContent(_bookmarks);
            RefreshBookmarks();
        }));
        switches.Children.Add(Action("结果", () => SidebarContent(_matches)));
        DockPanel.SetDock(switches, Dock.Top);
        _sidebar.Children.Add(switches);
        _sidebar.Children.Add(_sideBody);
        _sideBody.Children.Add(_previews);
        _sideBody.Children.Add(_bookmarks);
        _sideBody.Children.Add(_matches);
        SidebarContent(_previews);

        _previews.SetValue(VirtualizingPanel.IsVirtualizingProperty, true);
        _previews.SetValue(VirtualizingPanel.VirtualizationModeProperty, VirtualizationMode.Recycling);
        ScrollViewer.SetCanContentScroll(_previews, true);
        ScrollViewer.SetHorizontalScrollBarVisibility(_previews, ScrollBarVisibility.Disabled);
        _previews.ItemTemplate = CreateThumbnailTemplate();
        _previews.SelectionChanged += (_, _) =>
        {
            if (!_previewsChanging && _previews.SelectedIndex >= 0) Go(_previews.SelectedIndex);
        };
        _previews.PreviewMouseLeftButtonDown += (_, e) =>
        {
            _dragOrigin = e.GetPosition(_previews);
            _dragIndex = ThumbnailIndex(e.OriginalSource as DependencyObject);
        };
        _previews.PreviewMouseMove += (_, e) =>
        {
            if (_dragIndex < 0 || _preview || _busy || _document?.CanEditPages != true || e.LeftButton != MouseButtonState.Pressed) return;
            var delta = e.GetPosition(_previews) - _dragOrigin;
            if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            int page = _dragIndex;
            _dragIndex = -1;
            DragDrop.DoDragDrop(_previews, new DataObject("ViewEverything.PdfPage", page), DragDropEffects.Move);
        };
        _previews.AllowDrop = !_preview;
        _previews.DragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent("ViewEverything.PdfPage") && _document?.CanEditPages == true && !_busy
                ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
        };
        _previews.Drop += (_, e) =>
        {
            if (e.Data.GetData("ViewEverything.PdfPage") is int source &&
                ThumbnailIndex(e.OriginalSource as DependencyObject) is int target && target >= 0 && source != target)
                _ = MutateAsync(doc => doc.Move(source, target), target, "已移动页面", true);
            e.Handled = true;
        };
        _matches.SelectionChanged += (_, _) =>
        {
            if (_matches.SelectedItem is PdfHit match) JumpToMatch(match);
        };
        _bookmarks.SelectedItemChanged += (_, e) =>
        {
            if (e.NewValue is TreeViewItem { Tag: int index } && index >= 0) Go(index);
        };
    }

    private int ThumbnailIndex(DependencyObject? source)
    {
        if (source == null) return -1;
        var container = ItemsControl.ContainerFromElement(_previews, source);
        return container is ListBoxItem ? _previews.ItemContainerGenerator.IndexFromContainer(container) : -1;
    }

    private DataTemplate CreateThumbnailTemplate()
    {
        var panel = new FrameworkElementFactory(typeof(StackPanel));
        panel.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        panel.SetValue(MarginProperty, new Thickness(6, 6, 6, 8));
        var frame = new FrameworkElementFactory(typeof(Border));
        frame.SetValue(WidthProperty, 106d);
        frame.SetValue(HeightProperty, 131d);
        frame.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        frame.SetResourceReference(Border.BorderBrushProperty, "Line");
        frame.SetResourceReference(Border.BackgroundProperty, "Panel");
        var image = new FrameworkElementFactory(typeof(PdfThumbnailImage));
        image.SetValue(Image.StretchProperty, Stretch.Uniform);
        image.SetValue(RenderOptions.BitmapScalingModeProperty, BitmapScalingMode.HighQuality);
        frame.AppendChild(image);
        panel.AppendChild(frame);
        var label = new FrameworkElementFactory(typeof(TextBlock));
        label.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding());
        label.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        label.SetValue(MarginProperty, new Thickness(0, 4, 0, 0));
        label.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        panel.AppendChild(label);
        return new DataTemplate { VisualTree = panel };
    }

    internal async Task LoadThumbnailAsync(Image image)
    {
        if (_document is not { } document || image.DataContext is not int value || value < 1 || value > _pageTotal) return;
        int page = value - 1;
        int generation = _thumbnailGeneration;
        image.Source = _thumbnailCache.GetValueOrDefault(page);
        if (image.Source != null) return;
        _thumbnailJob ??= CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var cancellation = _thumbnailJob.Token;
        try
        {
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle, cancellation);
            var thumbnail = await Task.Run(() => document.Render(page, 160, 193, false, cancellation).Bitmap, cancellation);
            if (_disposed || generation != _thumbnailGeneration || cancellation.IsCancellationRequested) return;
            if (_thumbnailCache.Count >= 120) _thumbnailCache.Remove(_thumbnailCache.Keys.First());
            _thumbnailCache[page] = thumbnail;
            if (image.DataContext is int current && current == value) image.Source = thumbnail;
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
    }

    private void SidebarContent(UIElement selected)
    {
        foreach (UIElement child in _sideBody.Children) child.Visibility = child == selected ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowSidebar(bool show)
    {
        _showSidebar = show;
        _sidebarColumn.Width = new GridLength(show ? 180 : 0);
        _sidebar.Visibility = _splitter.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (_bookmarks.Visibility == Visibility.Visible) RefreshBookmarks();
    }

    private void Status(string text) => _status.Text = text;

    private void ShowMessage(string message, bool password = false)
    {
        _screenControls.Children.Clear();
        var text = new TextBlock { Text = message, FontSize = 15, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 9) };
        text.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
        _screenControls.Children.Add(text);
        _screenMessage.Visibility = Visibility.Visible;
        if (!password) return;
        var entry = new PasswordBox { Width = 235, MinHeight = 32, HorizontalAlignment = HorizontalAlignment.Left, VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 6) };
        AutomationProperties.SetName(entry, "PDF 密码");
        void Submit() => _ = OpenAsync(entry.Password);
        entry.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter) { Submit(); e.Handled = true; } };
        _screenControls.Children.Add(entry);
        _screenControls.Children.Add(Action("解锁", Submit));
        entry.Focus();
    }

    private async Task OpenAsync(string? password)
    {
        if (_disposed || _busy) return;
        _busy = true;
        ShowMessage("正在打开 PDF…");
        try
        {
            var document = await Task.Run(() => new PdfDocument(_path, password), _lifetime.Token);
            if (_disposed) { await Task.Run(document.Dispose); return; }
            _document = document;
            _workingPassword = password;
            _pageTotal = document.Count;
            RebuildThumbnails();
            Status(Path.GetFileName(_path));
        }
        catch (PdfPasswordException)
        {
            if (!_disposed) ShowMessage(password == null ? "输入密码以打开此 PDF" : "密码不正确，请重试", true);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (!_disposed) ShowMessage(error.Message); }
        finally
        {
            _busy = false;
            if (!_disposed) UpdateControls();
        }
        if (_document != null && !_disposed) RequestRender(true);
    }

    private void RefreshBookmarks()
    {
        Cancel(ref _bookmarkJob);
        if (_document is not { } document || _bookmarks.Visibility != Visibility.Visible || !_showSidebar || _disposed) return;
        _bookmarkJob = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _ = LoadBookmarksAsync(document, _bookmarkJob.Token);
    }

    private async Task LoadBookmarksAsync(PdfDocument document, CancellationToken token)
    {
        try
        {
            var entries = await Task.Run(document.Bookmarks, token);
            if (_disposed || _document != document || token.IsCancellationRequested) return;
            _bookmarks.Items.Clear();
            foreach (var mark in entries) _bookmarks.Items.Add(BuildBookmark(mark));
            var controller = new TreeViewItem { Header = "我的书签", IsExpanded = true };
            _bookmarks.Items.Insert(0, controller);
            int pages = document.Count;
            var own = await Task.Run(() =>
            {
                var result = new List<PdfBookmark>();
                for (int index = 0; index < pages; index++)
                {
                    token.ThrowIfCancellationRequested();
                    string title = document.PageBookmark(index);
                    if (title.Length > 0) result.Add(new PdfBookmark(title, index, []));
                }
                return result;
            }, token);
            if (_disposed || _document != document || token.IsCancellationRequested || !_bookmarks.Items.Contains(controller)) return;
            foreach (var mark in own) controller.Items.Add(BuildBookmark(mark));
            if (own.Count == 0) controller.Items.Add(new TextBlock { Text = "没有书签", Margin = new Thickness(4) });
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
    }

    private static TreeViewItem BuildBookmark(PdfBookmark mark)
    {
        var item = new TreeViewItem { Header = mark.Title, Tag = mark.Page, ToolTip = mark.Title };
        foreach (var child in mark.Children) item.Items.Add(BuildBookmark(child));
        return item;
    }

    private void UpdateControls()
    {
        bool ready = _document != null && !_busy && !_disposed;
        foreach (UIElement item in _documentControls) item.IsEnabled = ready;
        if (_previous == null || _next == null) return;
        _previous.IsEnabled = ready && _page > 0;
        _next.IsEnabled = ready && _page + 1 < _pageTotal;
        if (_preview) return;
        _copy.IsEnabled = ready && _document?.CanCopy == true && _surface.Selection.HasValue;
        _print.IsEnabled = ready && _document?.CanPrint == true;
        _markup.IsEnabled = ready && (_document?.CanAnnotate == true || _document?.CanFill == true || _document?.CanEditPages == true);
        _pages.IsEnabled = ready && _document?.CanEditPages == true;
        _save.IsEnabled = ready;
    }

    private void RefreshPageLabel()
    {
        if (!_pageEntry.IsKeyboardFocusWithin) _pageEntry.Text = (_page + 1).ToString(CultureInfo.InvariantCulture);
        _pageCount.Text = _pageTotal == 0 ? "/ …" : $"/ {_pageTotal:N0}";
    }

    private void CommitPageEntry()
    {
        if (int.TryParse(_pageEntry.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int page)) Go(page - 1);
        _pageEntry.Text = (_page + 1).ToString(CultureInfo.InvariantCulture);
    }

    private void Go(int page, bool keepSearch = false)
    {
        if (_document == null || _busy || _pageTotal == 0) return;
        page = Math.Clamp(page, 0, _pageTotal - 1);
        if (!keepSearch) _activeHit = null;
        bool changed = _page != page;
        _page = page;
        RefreshPageLabel();
        _previewsChanging = true;
        _previews.SelectedIndex = _page;
        if (_previews.Visibility == Visibility.Visible) _previews.ScrollIntoView(_previews.SelectedItem);
        _previewsChanging = false;
        UpdateControls();
        if (changed) RequestRender(true);
        else if (_displayedPage == page) ShowActiveHit();
    }

    private void RebuildThumbnails()
    {
        _thumbnailGeneration++;
        Cancel(ref _thumbnailJob);
        Cancel(ref _bookmarkJob);
        _thumbnailCache.Clear();
        _pageSizes.Clear();
        _previewsChanging = true;
        _previews.ItemsSource = Enumerable.Range(1, _pageTotal);
        _previews.SelectedIndex = _page;
        if (_previews.Visibility == Visibility.Visible) _previews.ScrollIntoView(_previews.SelectedItem);
        _previewsChanging = false;
        RefreshPageLabel();
    }

    private static void Cancel(ref CancellationTokenSource? job)
    {
        var previous = job;
        job = null;
        if (previous == null) return;
        previous.Cancel();
        previous.Dispose();
    }

    private Size ViewSize(Size points)
    {
        double width = Math.Max(110, _scroll.ViewportWidth - 50);
        double height = Math.Max(110, _scroll.ViewportHeight - 51);
        double factor = _fit switch
        {
            FitMode.Page => Math.Min(width / points.Width, height / points.Height),
            FitMode.Width => width / points.Width,
            _ => 96d / 72
        };
        double absolute = Math.Min(Math.Max(.025, factor * _zoom), 26000 / Math.Max(points.Width, points.Height));
        return new Size(points.Width * absolute, points.Height * absolute);
    }

    private void RequestRender(bool newPage = false)
    {
        if (_document == null || _disposed || _busy || _pageTotal == 0) return;
        Cancel(ref _renderJob);
        _renderJob = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        if (newPage)
        {
            _surface.ClearSelection();
            _surface.Find(null);
            _scroll.ScrollToHome();
            _surface.IsEnabled = false;
        }
        _ = RenderAsync(_document, _page, newPage, _renderJob.Token);
    }

    private async Task RenderAsync(PdfDocument document, int page, bool newPage, CancellationToken cancellation)
    {
        try
        {
            if (!_pageSizes.TryGetValue(page, out Size points))
            {
                points = await Task.Run(() => document.PageSize(page), cancellation);
                if (cancellation.IsCancellationRequested || _disposed) return;
                _pageSizes[page] = points;
            }
            Size view = ViewSize(points);
            _surface.Width = view.Width;
            _surface.Height = view.Height;
            var displayDpi = VisualTreeHelper.GetDpi(this);
            var snapshot = await Task.Run(() => document.Render(page, view.Width * displayDpi.DpiScaleX,
                view.Height * displayDpi.DpiScaleY, true, cancellation), cancellation);
            if (cancellation.IsCancellationRequested || _disposed) return;
            _snapshot = snapshot;
            _displayedPage = page;
            _surface.Present(snapshot, newPage);
            _surface.IsEnabled = true;
            _paper.Visibility = Visibility.Visible;
            _screenMessage.Visibility = Visibility.Collapsed;
            ShowActiveHit();
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception error)
        {
            if (cancellation.IsCancellationRequested || _disposed) return;
            _paper.Visibility = Visibility.Hidden;
            ShowMessage(error.Message);
        }
    }

    private void ShowScaleMenu()
    {
        var menu = new ContextMenu();
        AddMenu(menu, "适合整页", () => Fit(FitMode.Page));
        AddMenu(menu, "适合宽度", () => Fit(FitMode.Width));
        AddMenu(menu, "实际大小", () => Fit(FitMode.Actual));
        foreach (int value in new[] { 50, 75, 100, 125, 150, 200, 300 })
            AddMenu(menu, $"{value}%", () => Fit(FitMode.Actual, value / 100d));
        OpenMenu(_scaleButton, menu);
    }

    private void Fit(FitMode mode, double scale = 1)
    {
        _fit = mode;
        _zoom = scale;
        _scaleButton.Content = mode == FitMode.Page ? "整页" : mode == FitMode.Width ? "宽度" : $"{scale:P0}";
        RequestRender();
    }

    private void Zoom(double ratio)
    {
        if (_snapshot == null || _busy) return;
        var current = ViewSize(_snapshot.Points);
        double absolute = current.Width / _snapshot.Points.Width / (96d / 72);
        Fit(FitMode.Actual, Math.Clamp(absolute * ratio, .15, 8));
    }

    private void HandleKeys(object sender, KeyEventArgs e)
    {
        if (_document == null) return;
        bool control = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        bool typing = e.OriginalSource is TextBox or PasswordBox;
        if (control)
        {
            switch (e.Key)
            {
                case Key.F: _query.Focus(); _query.SelectAll(); break;
                case Key.A when !typing && _document.CanCopy: _surface.SelectAll(); break;
                case Key.C when !typing: CopySelection(); break;
                case Key.OemPlus or Key.Add: Zoom(1.2); break;
                case Key.OemMinus or Key.Subtract: Zoom(1 / 1.2); break;
                case Key.D0 or Key.NumPad0: Fit(FitMode.Page); break;
                case Key.P when !_preview: _ = PrintAsync(); break;
                case Key.S when !_preview: _ = SaveAsAsync(); break;
                case Key.Z when !_preview && !typing: _ = ReplayPdfAsync(true); break;
                case Key.Y when !_preview && !typing: _ = ReplayPdfAsync(false); break;
                default: return;
            }
        }
        else if (e.Key == Key.F3) FindNext((Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? -1 : 1);
        else if (typing || _preview) return;
        else
        {
            switch (e.Key)
            {
                case Key.PageDown: Go(_page + 1); break;
                case Key.PageUp: Go(_page - 1); break;
                case Key.Home: Go(0); break;
                case Key.End: Go(_pageTotal - 1); break;
                default: return;
            }
        }
        e.Handled = true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _lifetime.Cancel();
        Cancel(ref _renderJob);
        Cancel(ref _searchJob);
        Cancel(ref _thumbnailJob);
        _resizeTimer.Stop();
        if (_document is { } document) _ = Task.Run(document.Dispose);
        _document = null;
        _workingPassword = null;
        ClearHistory(_undo);
        ClearHistory(_redo);
        _lifetime.Dispose();
    }
}
