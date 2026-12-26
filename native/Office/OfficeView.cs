using System;
using System.Collections.Generic;
using System.Diagnostics;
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
using System.Windows.Shapes;
using Microsoft.Win32;
using Image = System.Windows.Controls.Image;
using Path = System.IO.Path;

namespace ViewEverything.Native;

public sealed class OfficeView : UserControl, IDocumentView
{
    private readonly string path;
    private readonly bool preview;
    private readonly CancellationTokenSource lifetime = new();
    private readonly Grid stage = new();
    private readonly DockPanel surface = new();
    private readonly TextBlock caption = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
    private readonly TextBlock notice = new() { Margin = new Thickness(10, 4, 10, 4), TextWrapping = TextWrapping.Wrap };
    private readonly WrapPanel tools = new() { Margin = new Thickness(6, 4, 6, 4) };
    private readonly Button previous;
    private readonly Button next;
    private readonly Button edit;
    private readonly ComboBox slideIndex = new() { MinWidth = 145, Margin = new Thickness(2), VerticalAlignment = VerticalAlignment.Center };
    private readonly OfficePageViewer pages = new() { Visibility = Visibility.Collapsed, MinZoom = 15, MaxZoom = 300 };
    private readonly ScrollViewer scrolling = new()
    {
        Visibility = Visibility.Collapsed, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(12)
    };
    private readonly Border slideFrame = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, ClipToBounds = true
    };
    private readonly Border editor = new() { Visibility = Visibility.Collapsed, Width = 270, BorderThickness = new Thickness(1, 0, 0, 0) };
    private readonly TextBox replacement = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 115, MaxHeight = 250, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxLength = 16_000 };
    private readonly ComboBox textChoices = new() { Margin = new Thickness(0, 4, 0, 8), MinHeight = 28, MaxDropDownHeight = 380 };
    private readonly Dictionary<OfficeText, string> saved = [];
    private readonly HashSet<OfficeText> modified = [];
    private readonly List<(OfficeText Text, string Before, string After)> undo = [];
    private readonly List<(OfficeText Text, string Before, string After)> redo = [];
    private OfficeModel? model;
    private OfficeText? selection;
    private bool started;
    private bool disposed;
    private bool saving;
    private bool selecting;
    private bool fitSlide = true;
    private bool fitDocument = true;
    private double zoom = 1;
    private int slide;

    public OfficeView(string path, bool preview)
    {
        this.path = path;
        this.preview = preview;
        var root = new DockPanel();
        root.SetResourceReference(BackgroundProperty, "Canvas");
        tools.SetResourceReference(Panel.BackgroundProperty, "Panel");
        DockPanel.SetDock(tools, Dock.Top);
        root.Children.Add(tools);
        previous = Action("上一页", () => Navigate(-1), "‹");
        next = Action("下一页", () => Navigate(1), "›");
        tools.Children.Add(previous);
        tools.Children.Add(next);
        slideIndex.Visibility = Visibility.Collapsed;
        AutomationProperties.SetName(slideIndex, "幻灯片");
        slideIndex.SelectionChanged += (_, _) =>
        {
            if (!selecting && slideIndex.SelectedIndex >= 0)
                ShowSlide(slideIndex.SelectedIndex);
        };
        tools.Children.Add(slideIndex);
        tools.Children.Add(Action("缩小", () => ChangeZoom(1 / 1.2), "−"));
        tools.Children.Add(Action("放大", () => ChangeZoom(1.2), "+"));
        tools.Children.Add(Action("适应窗口", Fit, "适应"));
        edit = Action("编辑文字", ToggleEditor, "编辑文字");
        if (!preview)
        {
            tools.Children.Add(edit);
            tools.Children.Add(Action("撤销修改", Undo, "撤销"));
            tools.Children.Add(Action("重做修改", Redo, "重做"));
            tools.Children.Add(Action("导出副本", async () => await SaveAsAsync(), "导出"));
            tools.Children.Add(Action("打印", Print));
        }
        caption.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        tools.Children.Add(caption);
        notice.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        DockPanel.SetDock(notice, Dock.Bottom);
        root.Children.Add(notice);
        root.Children.Add(surface);
        editor.SetResourceReference(BorderBrushProperty, "Line");
        editor.SetResourceReference(BackgroundProperty, "Panel");
        DockPanel.SetDock(editor, Dock.Right);
        editor.Child = MakeEditor();
        if (!preview)
            surface.Children.Add(editor);
        surface.Children.Add(stage);
        stage.Children.Add(pages);
        scrolling.Content = slideFrame;
        stage.Children.Add(scrolling);
        scrolling.SizeChanged += (_, _) =>
        {
            if (fitSlide)
                FitSlide();
        };
        pages.PageViewsChanged += (_, _) => UpdateCaption();
        pages.SizeChanged += (_, _) => { if (fitDocument) FitDocument(); };
        foreach (var property in new[] { DocumentViewerBase.MasterPageNumberProperty, DocumentViewerBase.PageCountProperty })
        {
            var value = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(property, typeof(FlowDocumentPageViewer));
            value.AddValueChanged(pages, PageStatusChanged);
        }
        Content = root;
        Notice("正在读取文档…");
        Loaded += (_, _) =>
        {
            if (!started && !disposed)
            {
                started = true;
                _ = Load();
            }
        };
        PreviewKeyDown += OnShortcut;
    }

    public bool IsDirty => modified.Count > 0;
    public event EventHandler? DirtyChanged;

    private async Task Load()
    {
        try
        {
            CancellationToken cancellation = lifetime.Token;
            var loaded = await Task.Run(() => OfficeModel.Load(path, cancellation), cancellation);
            if (disposed)
            {
                loaded.Dispose();
                return;
            }
            model = loaded;
            if (loaded.IsSlides)
            {
                scrolling.Visibility = Visibility.Visible;
                slideIndex.Visibility = Visibility.Visible;
                slideIndex.ItemsSource = loaded.Slides.Select(s => s.Label).ToArray();
                if (loaded.Slides.Count > 0)
                    ShowSlide(0);
                else
                    Notice("演示文稿没有幻灯片。");
            }
            else
            {
                pages.Visibility = Visibility.Visible;
                ShowDocument();
                Fit();
            }
            if (!loaded.IsSlides || loaded.Slides.Count > 0)
                Notice(loaded.Partial ? "文档超过预览范围，已载入部分内容。" : "");
        }
        catch (OperationCanceledException) when (disposed)
        {
        }
        catch (Exception error)
        {
            Debug.WriteLine(error);
            if (!disposed)
                Notice(error is InvalidDataException ? error.Message : "无法读取此办公文档。");
        }
        UpdateCaption();
    }

    private FrameworkElement MakeEditor()
    {
        var panel = new StackPanel { Margin = new Thickness(12) };
        panel.Children.Add(new TextBlock { Text = "编辑文字", FontSize = 16, FontWeight = FontWeights.SemiBold });
        var instructions = new TextBlock { Text = "选择文档中的文字段，或从下面的列表选择。", Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };
        instructions.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        panel.Children.Add(instructions);
        AutomationProperties.SetName(textChoices, "选择文字段");
        textChoices.SelectionChanged += (_, _) =>
        {
            if (!selecting && textChoices.SelectedItem is TextChoice choice)
                Pick(choice.Text, false);
        };
        panel.Children.Add(textChoices);
        AutomationProperties.SetName(replacement, "替换文字");
        panel.Children.Add(replacement);
        panel.Children.Add(Action("应用文字修改", ApplyEdit, "应用"));
        return new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    private void ToggleEditor()
    {
        if (model is null || preview)
            return;
        editor.Visibility = editor.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        if (editor.Visibility == Visibility.Visible)
            RefreshEditor(selectFirst: true);
    }

    private void RefreshEditor(bool selectFirst)
    {
        if (model is null || editor.Visibility != Visibility.Visible)
            return;
        IEnumerable<OfficeText> choices = model.IsSlides && model.Slides.Count > slide
            ? model.Slides[slide].Shapes.SelectMany(shape => AllText(shape.Blocks))
            : model.Texts;
        var list = choices.Distinct().Take(800).Select(item => new TextChoice(item)).ToArray();
        if (selection is null || (model.IsSlides && !list.Any(item => ReferenceEquals(item.Text, selection))))
            selection = selectFirst ? list.FirstOrDefault()?.Text : null;
        selecting = true;
        textChoices.ItemsSource = list;
        textChoices.SelectedItem = list.FirstOrDefault(item => ReferenceEquals(item.Text, selection));
        selecting = false;
        replacement.IsEnabled = selection is not null && !saving;
        replacement.Text = selection?.Value ?? "";
    }

    private static IEnumerable<OfficeText> AllText(IEnumerable<OfficeBlock> blocks)
    {
        foreach (var block in blocks)
        {
            if (block is OfficeParagraph paragraph)
            {
                foreach (var inline in paragraph.Inlines)
                {
                    if (inline.Editable is { } t)
                        yield return t;
                }
            }
            else if (block is OfficeTable table)
            {
                foreach (var item in AllText(table.Rows.SelectMany(row => row.Cells).SelectMany(cell => cell.Blocks)))
                    yield return item;
            }
        }
    }

    private void Pick(OfficeText text, bool focusBox)
    {
        if (preview || saving)
            return;
        selection = text;
        editor.Visibility = Visibility.Visible;
        RefreshEditor(selectFirst: false);
        if (focusBox)
        {
            replacement.Focus();
            replacement.SelectAll();
        }
    }

    private void ApplyEdit()
    {
        if (selection is not { } item || saving || preview)
            return;
        string value = replacement.Text;
        if (value == item.Value)
            return;
        undo.Add((item, item.Value, value));
        redo.Clear();
        Modify(item, value);
    }

    private void Undo()
    {
        if (undo.Count == 0 || saving || preview)
            return;
        var change = undo[^1];
        undo.RemoveAt(undo.Count - 1);
        redo.Add(change);
        Modify(change.Text, change.Before);
    }

    private void Redo()
    {
        if (redo.Count == 0 || saving || preview)
            return;
        var change = redo[^1];
        redo.RemoveAt(redo.Count - 1);
        undo.Add(change);
        Modify(change.Text, change.After);
    }

    private void Modify(OfficeText item, string value)
    {
        bool dirty = IsDirty;
        item.Value = value;
        string baseline = saved.GetValueOrDefault(item, item.Original);
        if (value == baseline)
            modified.Remove(item);
        else
            modified.Add(item);
        selection = item;
        if (model?.IsSlides == true)
            ShowSlide(slide);
        else
            ShowDocument();
        RefreshEditor(selectFirst: false);
        if (dirty != IsDirty)
            DirtyChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ShowDocument()
    {
        if (model is not { } office)
            return;
        int page = pages.MasterPageNumber;
        var document = new FlowDocument
        {
            PageWidth = office.Page.Width,
            PageHeight = office.Page.Height,
            PagePadding = office.Margins,
            ColumnWidth = office.Page.Width,
            ColumnGap = 0,
            FontFamily = new FontFamily("Calibri, Microsoft YaHei"),
            FontSize = 15,
            Background = Brushes.White,
            Foreground = Brushes.Black,
            IsColumnWidthFlexible = false
        };
        var maxWidth = office.Page.Width - office.Margins.Left - office.Margins.Right;
        foreach (var body in office.Blocks)
            document.Blocks.Add(DocumentBlock(body, maxWidth));
        if (document.Blocks.Count == 0)
            document.Blocks.Add(new Paragraph());
        pages.Document = document;
        if (page > 1)
            pages.Dispatcher.BeginInvoke(() => pages.GoToPage(Math.Min(page, Math.Max(1, pages.PageCount))));
    }

    private Block DocumentBlock(OfficeBlock block, double available)
    {
        if (block is OfficeParagraph paragraph)
        {
            var format = paragraph.Style;
            var result = new Paragraph
            {
                FontSize = FontSizeOf(format.Size),
                TextAlignment = format.Align ?? TextAlignment.Left,
                Margin = BlockMargin(format),
                TextIndent = Math.Clamp(format.Indent ?? 0, -200, 350),
                BreakPageBefore = paragraph.PageBreak
            };
            if (format.Line is > 0 and < 500)
            {
                result.LineHeight = format.Line.Value;
                result.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
            }
            if (format.Background is Color background)
                result.Background = Brush(background);
            FillInlines(result.Inlines, paragraph, available);
            return result;
        }

        if (block is OfficeTable table)
        {
            var result = new Table { CellSpacing = 0, Margin = new Thickness(0, 6, 0, 9), BorderBrush = TableBorder(), BorderThickness = new Thickness(0, 0, 1, 1) };
            int count = Math.Max(1, table.Rows.Select(row => row.Cells.Sum(cell => cell.Span)).DefaultIfEmpty(1).Max());
            double[] widths = ScaledColumns(table.Widths, count, available);
            for (int i = 0; i < widths.Length; i++)
                result.Columns.Add(new TableColumn { Width = new GridLength(widths[i]) });
            var rows = new TableRowGroup();
            foreach (var row in table.Rows)
            {
                var line = new TableRow();
                int column = 0;
                foreach (var cell in row.Cells)
                {
                    var box = new TableCell
                    {
                        ColumnSpan = Math.Clamp(cell.Span, 1, 1000),
                        RowSpan = Math.Clamp(cell.Rows, 1, 1000),
                        Padding = new Thickness(5, 3, 5, 3),
                        BorderThickness = new Thickness(1, 1, 0, 0),
                        BorderBrush = TableBorder(),
                        Background = cell.Fill is Color fill ? Brush(fill) : Brushes.Transparent
                    };
                    double cellWidth = Math.Max(20, widths.Skip(column).Take(cell.Span).Sum() - 10);
                    foreach (var item in cell.Blocks)
                        box.Blocks.Add(DocumentBlock(item, cellWidth));
                    if (box.Blocks.Count == 0)
                        box.Blocks.Add(new Paragraph());
                    line.Cells.Add(box);
                    column += cell.Span;
                }
                rows.Rows.Add(line);
            }
            result.RowGroups.Add(rows);
            return result;
        }
        return new Paragraph();
    }

    private void FillInlines(InlineCollection collection, OfficeParagraph paragraph, double available)
    {
        if (paragraph.Prefix.Length > 0)
            collection.Add(new Run(paragraph.Prefix));
        foreach (var fragment in paragraph.Inlines)
        {
            if (fragment.Break)
            {
                collection.Add(new LineBreak());
                continue;
            }
            if (fragment.Image is { } picture)
            {
                if (fragment.Width <= 0 || fragment.Height <= 0)
                    continue;
                double scale = Math.Min(1, Math.Max(25, available) / fragment.Width);
                var image = new Image
                {
                    Source = picture, Width = Math.Min(8000, fragment.Width * scale),
                    Height = Math.Min(8000, fragment.Height * scale), Stretch = Stretch.Uniform
                };
                collection.Add(new InlineUIContainer(image) { BaselineAlignment = BaselineAlignment.Center });
                continue;
            }
            var format = fragment.Style;
            if (fragment.Value.Length == 0)
                continue;
            var run = new Run(fragment.Value)
            {
                FontSize = FontSizeOf(format.Size),
                FontFamily = Font(format.Font),
                Foreground = format.Color is Color color ? Brush(color) : Brushes.Black,
                FontWeight = format.Bold == true ? FontWeights.Bold : FontWeights.Normal,
                FontStyle = format.Italic == true ? FontStyles.Italic : FontStyles.Normal
            };
            if (format.Underline == true)
                run.TextDecorations = TextDecorations.Underline;
            if (fragment.Editable is { } source && !preview)
            {
                run.MouseLeftButtonDown += (_, e) =>
                {
                    if (e.ClickCount == 2 || editor.Visibility == Visibility.Visible && Keyboard.Modifiers == ModifierKeys.Control)
                    {
                        Pick(source, true);
                        e.Handled = true;
                    }
                };
            }
            collection.Add(run);
        }
    }

    private void ShowSlide(int index)
    {
        if (model is not { IsSlides: true } office || index < 0 || index >= office.Slides.Count)
            return;
        slide = index;
        slideFrame.Child = SlideCanvas(office.Slides[slide]);
        selecting = true;
        slideIndex.SelectedIndex = slide;
        selecting = false;
        if (fitSlide)
            FitSlide();
        else
            SetSlideScale();
        RefreshEditor(selectFirst: true);
        UpdateCaption();
    }

    private Canvas SlideCanvas(OfficeSlide page)
    {
        var canvas = new Canvas { Width = page.Size.Width, Height = page.Size.Height, Background = Brush(page.Background), ClipToBounds = true };
        foreach (var shape in page.Shapes)
        {
            var box = new Grid { Width = shape.Bounds.Width, Height = shape.Bounds.Height, ClipToBounds = true };
            Canvas.SetLeft(box, shape.Bounds.X);
            Canvas.SetTop(box, shape.Bounds.Y);
            if (shape.Rotate != 0 || shape.FlipX || shape.FlipY)
            {
                var transformations = new TransformGroup();
                transformations.Children.Add(new ScaleTransform(shape.FlipX ? -1 : 1, shape.FlipY ? -1 : 1));
                transformations.Children.Add(new RotateTransform(shape.Rotate));
                box.RenderTransformOrigin = new Point(.5, .5);
                box.RenderTransform = transformations;
            }
            Shape? outline = shape.Geometry switch
            {
                "ellipse" => new Ellipse(),
                "line" => new Line { X2 = box.Width, Y2 = box.Height },
                "roundRect" => new Rectangle { RadiusX = Math.Min(18, box.Width * .1), RadiusY = Math.Min(18, box.Height * .1) },
                _ when shape.Fill is not null || shape.Stroke is not null => new Rectangle(),
                _ => null
            };
            if (outline is not null)
            {
                outline.Fill = shape.Fill is Color fill ? Brush(fill) : Brushes.Transparent;
                outline.Stroke = shape.Stroke is Color stroke ? Brush(stroke) : Brushes.Transparent;
                outline.StrokeThickness = shape.Line;
                box.Children.Add(outline);
            }
            if (shape.Image is not null)
            {
                if (shape.ImageCrop is Rect crop)
                {
                    box.Children.Add(new Border
                    {
                        Background = new ImageBrush(shape.Image) { Viewbox = crop, ViewboxUnits = BrushMappingMode.RelativeToBoundingBox, Stretch = Stretch.Fill }
                    });
                }
                else
                    box.Children.Add(new Image { Source = shape.Image, Stretch = Stretch.Fill });
            }
            if (shape.Blocks.Count > 0)
            {
                var paragraphs = new StackPanel { Margin = shape.Padding, VerticalAlignment = shape.Vertical };
                foreach (var block in shape.Blocks)
                    paragraphs.Children.Add(SlideBlock(block, Math.Max(12, box.Width - shape.Padding.Left - shape.Padding.Right)));
                box.Children.Add(paragraphs);
            }
            canvas.Children.Add(box);
        }
        return canvas;
    }

    private FrameworkElement SlideBlock(OfficeBlock block, double available)
    {
        if (block is OfficeParagraph paragraph)
        {
            var text = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                FontSize = FontSizeOf(paragraph.Style.Size),
                TextAlignment = paragraph.Style.Align ?? TextAlignment.Left,
                Margin = BlockMargin(paragraph.Style)
            };
            if (paragraph.Style.Line is > 0 and < 500)
                text.LineHeight = paragraph.Style.Line.Value;
            FillInlines(text.Inlines, paragraph, available);
            return text;
        }
        if (block is OfficeTable table)
        {
            var grid = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch, Background = Brushes.White };
            int count = Math.Max(1, table.Rows.Select(row => row.Cells.Sum(cell => cell.Span)).DefaultIfEmpty(1).Max());
            double[] widths = ScaledColumns(table.Widths, count, available);
            foreach (var width in widths)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width) });
            var covered = new HashSet<(int Row, int Column)>();
            for (int row = 0; row < table.Rows.Count; row++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                int column = 0;
                foreach (var cell in table.Rows[row].Cells)
                {
                    while (covered.Contains((row, column)))
                        column++;
                    if (column >= count)
                        break;
                    int span = Math.Clamp(cell.Span, 1, count - column);
                    int rowSpan = Math.Clamp(cell.Rows, 1, table.Rows.Count - row);
                    double width = Math.Max(12, widths.Skip(column).Take(span).Sum() - 10);
                    var text = new StackPanel { Margin = new Thickness(5, 3, 5, 3) };
                    foreach (var content in cell.Blocks)
                        text.Children.Add(SlideBlock(content, width));
                    var border = new Border
                    {
                        BorderBrush = TableBorder(), BorderThickness = new Thickness(1),
                        Child = text, Background = cell.Fill is Color fill ? Brush(fill) : Brushes.White
                    };
                    Grid.SetColumn(border, column);
                    Grid.SetColumnSpan(border, span);
                    Grid.SetRow(border, row);
                    Grid.SetRowSpan(border, rowSpan);
                    grid.Children.Add(border);
                    for (int offsetRow = 1; offsetRow < rowSpan; offsetRow++)
                    for (int offsetCol = 0; offsetCol < span; offsetCol++)
                        covered.Add((row + offsetRow, column + offsetCol));
                    column += span;
                }
            }
            return grid;
        }
        return new TextBlock();
    }

    private static double[] ScaledColumns(IReadOnlyList<double> source, int count, double available)
    {
        count = Math.Clamp(count, 1, 150);
        double equal = Math.Max(10, available / count);
        var measured = Enumerable.Range(0, count).Select(i => i < source.Count ? Math.Clamp(source[i], 5, 8000) : equal).ToArray();
        double scale = Math.Min(1, Math.Max(10, available) / measured.Sum());
        return measured.Select(width => Math.Max(2, width * scale)).ToArray();
    }

    private void Navigate(int delta)
    {
        if (model?.IsSlides == true)
            ShowSlide(slide + delta);
        else
        {
            if (delta < 0)
                pages.PreviousPage();
            else
                pages.NextPage();
            pages.ScrollToTop();
        }
    }

    private void ChangeZoom(double factor)
    {
        if (model?.IsSlides == true)
        {
            fitSlide = false;
            zoom = Math.Clamp(zoom * factor, .10, 4);
            SetSlideScale();
        }
        else
        {
            fitDocument = false;
            pages.Zoom = Math.Clamp(pages.Zoom * factor, pages.MinZoom, pages.MaxZoom);
        }
        UpdateCaption();
    }

    private void Fit()
    {
        if (model?.IsSlides == true)
        {
            fitSlide = true;
            FitSlide();
        }
        else
        {
            fitDocument = true;
            FitDocument();
        }
        UpdateCaption();
    }

    private void FitDocument()
    {
        if (model is not { IsSlides: false } source || pages.ActualWidth <= 0)
            return;
        pages.Zoom = Math.Clamp(100 * Math.Max(24, pages.ActualWidth - 44) / source.Page.Width, pages.MinZoom, 140);
    }

    private static ControlTemplate PageViewerTemplate()
    {
        var host = new FrameworkElementFactory(typeof(ScrollViewer), "Viewport");
        host.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
        host.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
        host.SetValue(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch);
        host.SetValue(Control.VerticalContentAlignmentProperty, VerticalAlignment.Top);
        var adorner = new FrameworkElementFactory(typeof(AdornerDecorator));
        var page = new FrameworkElementFactory(typeof(DocumentPageView));
        page.SetValue(DocumentViewerBase.IsMasterPageProperty, true);
        page.SetValue(DocumentPageView.PageNumberProperty, 0);
        page.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        page.SetValue(VerticalAlignmentProperty, VerticalAlignment.Top);
        page.SetValue(MarginProperty, new Thickness(14));
        adorner.AppendChild(page);
        host.AppendChild(adorner);
        return new ControlTemplate(typeof(FlowDocumentPageViewer)) { VisualTree = host };
    }

    private sealed class OfficePageViewer : FlowDocumentPageViewer
    {
        internal OfficePageViewer()
        {
            Template = PageViewerTemplate();
            Loaded += (_, _) => Refresh();
        }

        internal void ScrollToTop() => (GetTemplateChild("Viewport") as ScrollViewer)?.ScrollToTop();

        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            Refresh();
        }

        private void Refresh()
        {
            // ScrollViewer creates its content presenter on the next layout pass.
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
            {
                if (IsLoaded && PageViews.Count == 0)
                    InvalidatePageViews();
            });
        }
    }

    private void PageStatusChanged(object? sender, EventArgs e) => UpdateCaption();

    private void FitSlide()
    {
        if (model is not { IsSlides: true } office || office.Slides.Count <= slide || scrolling.ActualWidth <= 0)
            return;
        var size = office.Slides[slide].Size;
        zoom = Math.Max(.08, Math.Min((scrolling.ActualWidth - 32) / size.Width, (scrolling.ActualHeight - 32) / size.Height));
        SetSlideScale();
        UpdateCaption();
    }

    private void SetSlideScale() => slideFrame.LayoutTransform = new ScaleTransform(zoom, zoom);

    private void UpdateCaption()
    {
        if (disposed)
            return;
        if (model?.IsSlides == true)
        {
            previous.IsEnabled = slide > 0;
            next.IsEnabled = slide + 1 < model.Slides.Count;
            caption.Text = model.Slides.Count == 0 ? "" : $"{slide + 1} / {model.Slides.Count}  ·  {zoom:P0}";
        }
        else
        {
            previous.IsEnabled = model is not null && pages.CanGoToPreviousPage;
            next.IsEnabled = model is not null && pages.CanGoToNextPage;
            caption.Text = model is null ? "" : $"{Math.Max(1, pages.MasterPageNumber):N0} / {Math.Max(1, pages.PageCount):N0}  ·  {pages.Zoom / 100:P0}";
        }
        edit.IsEnabled = model?.Texts.Count > 0;
    }

    public async Task<bool> SaveAsAsync()
    {
        if (preview || saving || disposed || model is not { } source)
            return false;
        string extension = Path.GetExtension(path);
        var dialog = new SaveFileDialog
        {
            Title = "导出文档副本", FileName = Path.GetFileNameWithoutExtension(path) + " - 副本",
            DefaultExt = extension, Filter = $"源文件格式 (*{extension})|*{extension}", OverwritePrompt = true
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true)
            return false;
        string destination = dialog.FileName;
        if (!string.Equals(Path.GetExtension(destination), extension, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Path.GetFullPath(path), Path.GetFullPath(destination), StringComparison.OrdinalIgnoreCase))
        {
            Notice("请使用相同文件格式和不同文件名导出副本。");
            return false;
        }
        saving = true;
        replacement.IsEnabled = false;
        try
        {
            var changedParts = source.Texts.Where(item => item.Value != item.Original).Select(item => item.Part).Distinct();
            var changes = changedParts.ToDictionary(part => part, part => OfficePackage.Serialize(source.Package.Xml(part)!));
            var snapshot = modified.ToDictionary(item => item, item => item.Value);
            var cancellation = lifetime.Token;
            await Ui.Write(destination, output => Task.Run(() => source.Package.Write(output, changes, cancellation), cancellation));
            if (disposed)
                return true;
            bool dirty = IsDirty;
            foreach (var entry in snapshot)
                saved[entry.Key] = entry.Value;
            modified.Clear();
            if (dirty)
                DirtyChanged?.Invoke(this, EventArgs.Empty);
            Notice("已导出 " + Path.GetFileName(destination));
            return true;
        }
        catch (OperationCanceledException) when (disposed)
        {
            return false;
        }
        catch (Exception error)
        {
            Debug.WriteLine(error);
            if (!disposed)
                Notice(error is IOException ? error.Message : "无法导出文档副本。");
            return false;
        }
        finally
        {
            saving = false;
            if (disposed)
                source.Dispose();
            else
                replacement.IsEnabled = selection is not null;
        }
    }

    private void Print()
    {
        if (model is null || preview)
            return;
        try
        {
            var dialog = new PrintDialog();
            if (dialog.ShowDialog() != true)
                return;
            if (model.IsSlides && model.Slides.Count > slide)
            {
                var source = model.Slides[slide];
                var canvas = SlideCanvas(source);
                var max = new Size(dialog.PrintableAreaWidth, dialog.PrintableAreaHeight);
                var scale = Math.Min(max.Width / source.Size.Width, max.Height / source.Size.Height);
                canvas.LayoutTransform = new ScaleTransform(scale, scale);
                canvas.Measure(max);
                canvas.Arrange(new Rect(max));
                dialog.PrintVisual(canvas, Path.GetFileName(path));
            }
            else if (pages.Document is IDocumentPaginatorSource document)
                dialog.PrintDocument(document.DocumentPaginator, Path.GetFileName(path));
        }
        catch (Exception error)
        {
            Debug.WriteLine(error);
            Notice("无法打印文档。");
        }
    }

    private void OnShortcut(object sender, KeyEventArgs e)
    {
        if (model is null || e.OriginalSource is TextBox)
            return;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            switch (e.Key)
            {
                case Key.Add or Key.OemPlus: ChangeZoom(1.2); break;
                case Key.Subtract or Key.OemMinus: ChangeZoom(1 / 1.2); break;
                case Key.D0: Fit(); break;
                case Key.S when !preview: _ = SaveAsAsync(); break;
                case Key.Z when !preview: Undo(); break;
                case Key.Y when !preview: Redo(); break;
                case Key.P when !preview: Print(); break;
                default: return;
            }
            e.Handled = true;
        }
        else if (model.IsSlides && Keyboard.Modifiers == ModifierKeys.None && e.Key is Key.PageUp or Key.PageDown)
        {
            Navigate(e.Key == Key.PageUp ? -1 : 1);
            e.Handled = true;
        }
    }

    private void Notice(string text)
    {
        notice.Text = text;
        notice.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private static Button Action(string name, Action click, string? label = null)
    {
        var button = new Button { Content = label ?? name, ToolTip = name, MinWidth = 30, MinHeight = 29, Margin = new Thickness(2), Padding = new Thickness(8, 2, 8, 2) };
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => click();
        return button;
    }

    private static SolidColorBrush Brush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
    private static SolidColorBrush TableBorder() => Brush(Color.FromRgb(194, 202, 211));
    private static double FontSizeOf(double? size) => Math.Clamp(size ?? 15, 3, 360);
    private static Thickness BlockMargin(OfficeTextStyle style) => new(Math.Clamp(style.Left ?? 0, 0, 1000),
        Math.Clamp(style.Before ?? 0, 0, 600), Math.Clamp(style.Right ?? 0, 0, 1000), Math.Clamp(style.After ?? 0, 0, 600));

    private static FontFamily Font(string? name)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(name) && name.IndexOfAny([':', '/', '\\', '#']) < 0)
                return new FontFamily(name + ", Microsoft YaHei UI");
        }
        catch (ArgumentException)
        {
        }
        return new FontFamily("Calibri, Microsoft YaHei UI");
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        lifetime.Cancel();
        lifetime.Dispose();
        if (!saving)
            model?.Dispose();
        model = null;
        pages.Document = null;
        foreach (var property in new[] { DocumentViewerBase.MasterPageNumberProperty, DocumentViewerBase.PageCountProperty })
        {
            var value = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(property, typeof(FlowDocumentPageViewer));
            value.RemoveValueChanged(pages, PageStatusChanged);
        }
        Content = null;
    }

    private sealed record TextChoice(OfficeText Text)
    {
        public override string ToString()
        {
            string label = Text.Value.Replace('\n', ' ').Replace('\r', ' ').Trim();
            return label.Length > 40 ? label[..39] + "…" : label.Length == 0 ? "空白文字段" : label;
        }
    }
}
