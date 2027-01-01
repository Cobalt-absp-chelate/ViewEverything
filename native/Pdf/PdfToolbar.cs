using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace ViewEverything.Native;

public sealed partial class PdfView
{
    private static readonly FontFamily CommandFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private sealed class PdfGlyphs
    {
        internal const string Sidebar = "M 2.5,3 H 15.5 V 15 H 2.5 Z M 7,3 V 15", Left = "\uE76B", Right = "\uE76C", Search = "\uE721";
        internal const string Page = "\uE7C3", Pages = "M 6,2.5 H 14.5 V 13 H 6 Z M 4,5 H 3 V 15.5 H 12 V 14",
            Fit = "M 7,3 H 3 V 7 M 11,3 H 15 V 7 M 7,15 H 3 V 11 M 11,15 H 15 V 11",
            Width = "M 3,5 V 13 M 15,5 V 13 M 5.5,9 H 12.5 M 8,6.5 L 5.5,9 L 8,11.5 M 10,6.5 L 12.5,9 L 10,11.5";
        internal const string ZoomIn = "", ZoomOut = "", Copy = "", Print = "", Save = "", More = "";
        internal const string Pen = "\uE70F", Text = "\uE8D2", Ink = "\uE929", Hand = "\uE962", Note = "\uE90B", Form = "\uE9F3";
        internal const string Highlight = "\uE7E6", Underline = "\uE8DC", Strikeout = "\uEDE0", Crop = "\uE8A7";
        internal const string Undo = "", Redo = "", Bookmark = "", Image = "", Lock = "";
        internal const string Fullscreen = "", Compress = "", Rotate = "", Delete = "", Add = "";
        internal const string Up = "", Down = "", Outline = "", Close = "";
    }

    private Button _sidebarToggle = null!;
    private Button _searchToggle = null!;
    private Popup _searchPopup = null!;
    private FrameworkElement _fullNavigation = null!;
    private FrameworkElement _wideZoom = null!;
    private FrameworkElement _secondaryCommands = null!;
    private FrameworkElement _saveCommands = null!;
    private bool _compactToolbar;

    private static FrameworkElement CommandIcon(string glyph, double size = 15)
    {
        if (glyph.Length == 1)
            return new TextBlock { Text = glyph, FontFamily = CommandFont, FontSize = size, VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center };
        var shape = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse(glyph), Width = size, Height = size, StrokeThickness = 1.2, Stretch = Stretch.Uniform,
            StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center
        };
        shape.SetBinding(System.Windows.Shapes.Shape.StrokeProperty,new System.Windows.Data.Binding(){Path=new PropertyPath("(0)",System.Windows.Documents.TextElement.ForegroundProperty),Source=shape});
        return shape;
    }

    private static void SetCommandLabel(Button button, string label, string? shortcut = null)
    {
        button.ToolTip = shortcut == null ? label : $"{label}  {shortcut}";
        AutomationProperties.SetName(button, label);
        ToolTipService.SetInitialShowDelay(button, 400);
    }

    private Button Command(Panel group, string glyph, string label, Action action, string? shortcut = null, bool enabledBeforeOpen = false)
    {
        var button = Action("", action);
        button.Width = 33;
        button.Height = 31;
        button.MinWidth = 0;
        button.Padding = new Thickness(0);
        button.Margin = new Thickness(1, 0, 1, 0);
        button.Content = CommandIcon(glyph);
        SetCommandLabel(button, label, shortcut);
        group.Children.Add(button);
        if (!enabledBeforeOpen) _documentControls.Add(button);
        button.SetResourceReference(Control.ForegroundProperty, "Ink");
        return button;
    }

    private StackPanel ToolbarGroup()
    {
        var group = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(1,0,1,0) };
        _toolbar.Children.Add(group);
        return group;
    }

    private FrameworkElement SpacedGroup(StackPanel group)
    {
        var line = new Border { Width = 1, Height = 17, Margin = new Thickness(4, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        line.SetResourceReference(Border.BackgroundProperty, "Line");
        group.Children.Add(line);
        return group;
    }

    private void BuildToolbar()
    {
        _statusTimer.Tick += (_, _) => { _statusTimer.Stop(); _statusNotice.Visibility = Visibility.Collapsed; };
        var navigation = ToolbarGroup();
        _sidebarToggle = Command(navigation, PdfGlyphs.Sidebar, "显示侧栏", ToggleSidebar, "F4", true);
        var paging = new StackPanel { Orientation = Orientation.Horizontal };
        navigation.Children.Add(paging);
        _fullNavigation = paging;
        _previous = Command(paging, PdfGlyphs.Left, "上一页", () => Go(_page - 1));
        var pageLine = new StackPanel { Orientation = Orientation.Horizontal };
        navigation.Children.Add(pageLine);
        _pageEntry.MinHeight = 26;
        _pageEntry.Width = 37;
        _pageEntry.Margin = new Thickness(2, 0, 1, 0);
        _pageEntry.HorizontalContentAlignment = HorizontalAlignment.Center;
        _pageEntry.VerticalAlignment = VerticalAlignment.Center;
        _pageEntry.ToolTip = "输入页码并按 Enter 跳转";
        _pageEntry.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            CommitPageEntry();
            if (ActiveSurface?.Focus() != true) Focus();
            e.Handled = true;
        };
        _pageEntry.LostKeyboardFocus += (_, _) => RefreshPageLabel();
        _pageEntry.GotKeyboardFocus += (_, _) => { _pageEntry.Text = (_page + 1).ToString(System.Globalization.CultureInfo.InvariantCulture); _pageEntry.SelectAll(); };
        _documentControls.Add(_pageEntry);
        pageLine.Children.Add(_pageEntry);
        _pageCount.Margin = new Thickness(2, 0, 2, 0);
        _pageCount.FontSize = 12;
        pageLine.Children.Add(_pageCount);
        _next = Command(pageLine, PdfGlyphs.Right, "下一页", () => Go(_page + 1));

        var zoom = ToolbarGroup();
        SpacedGroup(zoom);
        var steps = new StackPanel { Orientation = Orientation.Horizontal };
        zoom.Children.Add(steps);
        _wideZoom = steps;
        Command(steps, PdfGlyphs.ZoomOut, "缩小", () => Zoom(1 / 1.2), "Ctrl+−");
        Command(steps, PdfGlyphs.ZoomIn, "放大", () => Zoom(1.2), "Ctrl++");
        _scaleButton = Command(zoom, PdfGlyphs.Fit, "缩放和页面布局", ShowScaleMenu);
        _scaleButton.Width = 40;

        var finding = ToolbarGroup();
        _searchToggle = Command(finding, PdfGlyphs.Search, "查找文档文字", ShowSearch, "Ctrl+F");
        BuildSearchPopup();

        if (!_preview)
        {
            var secondary = ToolbarGroup();
            _secondaryCommands = SpacedGroup(secondary);
            _copy = Command(secondary, PdfGlyphs.Copy, "复制选中文字", CopySelection, "Ctrl+C");
            _markup = Command(secondary, PdfGlyphs.Pen, "标注工具", ShowMarkupMenu);
            _pages = Command(secondary, PdfGlyphs.Pages, "页面编辑", ShowPageMenu);
            var save = ToolbarGroup();
            _saveCommands = SpacedGroup(save);
            _print = Command(save, PdfGlyphs.Print, "打印", () => _ = PrintAsync(), "Ctrl+P");
            _save = Command(save, PdfGlyphs.Save, "另存为 PDF", () => _ = SaveAsAsync(), "Ctrl+S");
        }
        var remaining = ToolbarGroup();
        _fileMenu = Command(remaining, PdfGlyphs.More, "更多 PDF 命令", OpenFileMenu);
        _commandBar.SizeChanged += (_, args) => LayoutToolbar(args.NewSize.Width);
        _commandBar.Loaded += (_, _) => LayoutToolbar(_commandBar.ActualWidth);
        _commandBar.PreviewKeyDown += (_, e) =>
        {
            if (_externalCommandBar && HandleToolbarKey(e, Keyboard.FocusedElement is TextBox)) e.Handled = true;
        };
    }

    private void LayoutToolbar(double width)
    {
        if (width <= 0) return;
        _compactToolbar = width < (_preview ? 335 : 505);
        _wideZoom.Visibility = width >= (_preview ? 320 : 460) ? Visibility.Visible : Visibility.Collapsed;
        _fullNavigation.Visibility = _next.Visibility = width >= 310 ? Visibility.Visible : Visibility.Collapsed;
        if (!_preview)
        {
            _secondaryCommands.Visibility = width >= 395 ? Visibility.Visible : Visibility.Collapsed;
            _saveCommands.Visibility = width >= 505 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void BuildSearchPopup()
    {
        var group = new StackPanel { Orientation = Orientation.Horizontal };
        var frame = new Border { Child = group, Padding = new Thickness(6), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(9) };
        frame.SetResourceReference(Border.BackgroundProperty, "Panel");
        frame.SetResourceReference(Border.BorderBrushProperty, "Line");
        _query.Width = 185;
        _query.MaxLength = 300;
        _query.ToolTip = "输入文字，按 Enter 搜索";
        AutomationProperties.SetName(_query, "查找文档文字");
        _query.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { _searchPopup.IsOpen = false; e.Handled = true; return; }
            if (e.Key != Key.Enter) return;
            RunFind((Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? -1 : 1);
            e.Handled = true;
        };
        group.Children.Add(_query);
        Command(group, PdfGlyphs.Up, "上一个匹配项", () => RunFind(-1), "Shift+F3");
        Command(group, PdfGlyphs.Down, "下一个匹配项", () => RunFind(1), "F3");
        Command(group, PdfGlyphs.Close, "关闭查找", () => _searchPopup.IsOpen = false, "Esc", true);
        _searchPopup = new Popup { PlacementTarget = _searchToggle, Placement = PlacementMode.Bottom,
            VerticalOffset = 6, StaysOpen = false, AllowsTransparency = true, Child = frame };
        _searchPopup.Opened += (_, _) => _query.Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            _query.Focus();
            Keyboard.Focus(_query);
            _query.SelectAll();
        });
        _searchPopup.Closed += (_, _) =>
        {
            if (_query.IsKeyboardFocusWithin && ActiveSurface?.Focus() != true) Focus();
        };
        frame.PreviewKeyDown += (_, e) =>
        {
            if (HandleToolbarKey(e, Keyboard.FocusedElement is TextBox)) e.Handled = true;
        };
    }

    private void ShowSearch()
    {
        if (_document == null || _busy) return;
        _searchPopup.IsOpen = true;
    }

    private void RunFind(int direction)
    {
        if (_query.Text.Trim() == _lastQuery) FindNext(direction);
        else StartSearch();
    }
}
