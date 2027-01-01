using System;
using System.Collections.Generic;
using System.Diagnostics;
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

public sealed partial class OfficeView : UserControl, IDocumentView, IReadingSurface
{
    private readonly string path;
    private readonly bool preview;
    private readonly CancellationTokenSource lifetime = new();
    private readonly DockPanel root = new();
    private readonly DockPanel surface = new();
    private readonly TextBlock caption = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
    private readonly TextBlock notice = new() { Margin = new Thickness(10, 4, 10, 4), TextWrapping = TextWrapping.Wrap };
    private readonly WrapPanel tools = new() { Margin = new Thickness(2), VerticalAlignment = VerticalAlignment.Center };
    private readonly Button edit;
    private readonly Button undoButton;
    private readonly Button redoButton;
    private readonly Button saveButton;
    private readonly Button printButton;
    private readonly Border editor = new() { Visibility = Visibility.Collapsed, Width = 270, BorderThickness = new Thickness(1, 0, 0, 0) };
    private readonly TextBox replacement = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 115, MaxHeight = 250, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxLength = 16_000 };
    private readonly ComboBox textChoices = new() { Margin = new Thickness(0, 4, 0, 8), MinHeight = 28, MaxDropDownHeight = 380 };
    private readonly Button applyEdit;
    private readonly Dictionary<OfficeText, string> saved = [];
    private readonly Dictionary<OfficeText, Run> displayedRuns = [];
    private readonly HashSet<OfficeText> modified = [];
    private readonly List<(OfficeText Text, string Before, string After)> undo = [];
    private readonly List<(OfficeText Text, string Before, string After)> redo = [];
    private OfficeModel? model;
    private OfficeText? selection;
    private bool started;
    private bool disposed;
    private bool saving;
    private bool selecting;
    private int slide;

    readonly string format;
    public OfficeView(string path, bool preview,string format)
    {
        this.format=format;
        this.path = path;
        this.preview = preview;
        root.SetResourceReference(BackgroundProperty, "Canvas");
        tools.SetResourceReference(Panel.BackgroundProperty, "Panel");
        DockPanel.SetDock(tools, Dock.Top);
        root.Children.Add(tools);
        tools.Children.Add(Ui.Icon("\uE71F", "缩小　Ctrl+−", () => ChangeZoom(1 / 1.2)));
        tools.Children.Add(Ui.Icon("\uE8A3", "放大　Ctrl++", () => ChangeZoom(1.2)));
        tools.Children.Add(Ui.Icon("\uE9A6", "适应宽度　Ctrl+0", Fit));
        edit = Ui.Icon("\uE70F", "编辑文字", ToggleEditor);
        undoButton = Ui.Icon("\uE7A7", "撤销　Ctrl+Z", Undo);
        redoButton = Ui.Icon("\uE7A6", "重做　Ctrl+Y", Redo);
        saveButton = Ui.Icon("\uE792", "导出副本　Ctrl+S", async () => await SaveAsAsync());
        printButton = Ui.Icon("\uE749", "打印　Ctrl+P", Print);
        applyEdit = Action("应用文字修改", ApplyEdit, "应用");
        if (!preview)
        {
            tools.Children.Add(ToolDivider());
            tools.Children.Add(edit);
            tools.Children.Add(undoButton);
            tools.Children.Add(redoButton);
            tools.Children.Add(ToolDivider());
            tools.Children.Add(saveButton);
            tools.Children.Add(printButton);
        }
        tools.Children.Add(ToolDivider());
        caption.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        caption.Margin = new Thickness(4, 0, 6, 0);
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
        surface.Children.Add(scrolling);
        SetupScrolling();
        Content = root;
        Notice("正在读取文档…");
        UpdateCaption();
        Loaded += (_, _) =>
        {
            if (!started && !disposed)
            {
                started = true;
                _ = Load();
            }
        };
        PreviewKeyDown += OnShortcut;
        tools.PreviewKeyDown += (_, args) =>
        {
            if (tools.Parent != root)
                OnShortcut(tools, args);
        };
    }

    public bool IsDirty => modified.Count > 0;
    public event EventHandler? DirtyChanged;
    public event Action<Size>? PageSizeAvailable;
    public Size? NaturalPageSize { get; private set; }
    public FrameworkElement CommandBar => tools;

    public void SetCommandBarHosted(bool hosted)
    {
        if (hosted)
        {
            root.Children.Remove(tools);
            tools.Background = Brushes.Transparent;
        }
        else if (tools.Parent is null && !disposed)
        {
            tools.SetResourceReference(Panel.BackgroundProperty, "Panel");
            root.Children.Insert(0, tools);
        }
    }

    private async Task Load()
    {
        try
        {
            CancellationToken cancellation = lifetime.Token;
            var loaded = await Task.Run(() => OfficeModel.Load(path, cancellation,format), cancellation);
            if (disposed)
            {
                loaded.Dispose();
                return;
            }
            model = loaded;
            if (loaded.IsSlides && loaded.Slides.Count == 0)
            {
                Notice("演示文稿没有幻灯片。");
            }
            else
            {
                UpdateNaturalSize(loaded.IsSlides ? loaded.Slides[0].Size : loaded.Page);
                if (!loaded.IsSlides)
                    ShowDocument();
                Fit();
                FocusReader();
                Notice(loaded.Partial ? "文档超过预览范围，已载入部分内容。" : "");
            }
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
        replacement.TextChanged += (_, _) => UpdateEditorState();
        panel.Children.Add(applyEdit);
        return new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    private void ToggleEditor()
    {
        if (model is null || preview)
            return;
        editor.Visibility = editor.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        if (editor.Visibility == Visibility.Visible)
        {
            edit.SetResourceReference(Control.BackgroundProperty, "Hover");
            edit.SetResourceReference(Control.ForegroundProperty, "Accent");
            RefreshEditor(selectFirst: true);
        }
        else
        {
            edit.ClearValue(Control.BackgroundProperty);
            edit.ClearValue(Control.ForegroundProperty);
        }
    }

    private void RefreshEditor(bool selectFirst)
    {
        if (model is null || editor.Visibility != Visibility.Visible)
            return;
        IEnumerable<OfficeText> choices = model.IsSlides && model.Slides.Count > slide
            ? model.Slides[slide].Shapes.SelectMany(shape => AllText(shape.Blocks))
            : model.Texts;
        var list = choices.Distinct().Take(800).Select(item => new TextChoice(item)).ToArray();
        if (selection is null)
            selection = selectFirst ? list.FirstOrDefault()?.Text : null;
        if (selection is not null && !list.Any(item => ReferenceEquals(item.Text, selection)))
            list = [new TextChoice(selection), .. list];
        selecting = true;
        textChoices.ItemsSource = list;
        textChoices.SelectedItem = list.FirstOrDefault(item => ReferenceEquals(item.Text, selection));
        selecting = false;
        replacement.Text = selection?.Value ?? "";
        UpdateEditorState();
    }

    private void UpdateEditorState()
    {
        replacement.IsEnabled = selection is not null && !saving;
        applyEdit.IsEnabled = selection is { } item && !saving && replacement.Text != item.Value;
        UpdateCaption();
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
        edit.SetResourceReference(Control.BackgroundProperty, "Hover");
        edit.SetResourceReference(Control.ForegroundProperty, "Accent");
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
        {
            int changedSlide = model.Slides.Select((page, index) => (page, index))
                .Where(entry => entry.page.Shapes.Any(shape => AllText(shape.Blocks).Contains(item)))
                .Select(entry => entry.index).DefaultIfEmpty(-1).First();
            if (changedSlide >= 0)
                continuous.RemovePage(changedSlide);
            QueueRefresh();
        }
        else if (displayedRuns.TryGetValue(item, out var run))
            run.Text = value;
        RefreshEditor(selectFirst: false);
        if (dirty != IsDirty)
            DirtyChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ShowDocument()
    {
        if (model is not { } office)
            return;
        var position = CapturePosition(0);
        displayedRuns.Clear();
        AssignDocument(CreateDocument(office, displayedRuns));
        Reflow(position);
    }

    private FlowDocument CreateDocument(OfficeModel office, Dictionary<OfficeText, Run>? runs = null)
    {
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
            document.Blocks.Add(DocumentBlock(body, maxWidth, runs));
        if (document.Blocks.Count == 0)
            document.Blocks.Add(new Paragraph());
        return document;
    }

    private Block DocumentBlock(OfficeBlock block, double available, Dictionary<OfficeText, Run>? runs)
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
            FillInlines(result.Inlines, paragraph, available, runs);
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
                        box.Blocks.Add(DocumentBlock(item, cellWidth, runs));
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

    private void FillInlines(InlineCollection collection, OfficeParagraph paragraph, double available,
        Dictionary<OfficeText, Run>? runs = null)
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
            if (fragment.Value.Length == 0 && fragment.Editable is null)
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
                runs?.TryAdd(source, run);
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

    public async Task<bool> SaveAsAsync()
    {
        if (preview || saving || disposed || model is not { } source)
            return false;
        string extension = format;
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
        UpdateEditorState();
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
                UpdateEditorState();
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
            else if (!model.IsSlides)
                dialog.PrintDocument(((IDocumentPaginatorSource)CreateDocument(model)).DocumentPaginator, Path.GetFileName(path));
        }
        catch (Exception error)
        {
            Debug.WriteLine(error);
            Notice("无法打印文档。");
        }
    }

    private void OnShortcut(object sender, KeyEventArgs e)
    {
        if (model is null || e.OriginalSource is TextBoxBase or ComboBox ||
            Keyboard.FocusedElement is TextBoxBase or ComboBox)
            return;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            switch (e.Key)
            {
                case Key.Add or Key.OemPlus: ChangeZoom(1.2); break;
                case Key.Subtract or Key.OemMinus: ChangeZoom(1 / 1.2); break;
                case Key.D0: Fit(); break;
                case Key.Home: AnimateScroll(0); break;
                case Key.End: AnimateScroll(scrolling.ScrollableHeight); break;
                case Key.S when !preview: _ = SaveAsAsync(); break;
                case Key.Z when !preview: Undo(); break;
                case Key.Y when !preview: Redo(); break;
                case Key.P when !preview: Print(); break;
                default: return;
            }
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == ModifierKeys.None)
        {
            switch (e.Key)
            {
                case Key.Up: ScrollBy(-40); break;
                case Key.Down: ScrollBy(40); break;
                case Key.PageUp: ScrollBy(-scrolling.ViewportHeight * .90); break;
                case Key.PageDown: ScrollBy(scrolling.ViewportHeight * .90); break;
                case Key.Home: AnimateScroll(0); break;
                case Key.End: AnimateScroll(scrolling.ScrollableHeight); break;
                default: return;
            }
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

    private static Border ToolDivider()
    {
        var divider = new Border { Width = 1, Height = 17, Margin = new Thickness(5, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center };
        divider.SetResourceReference(Border.BackgroundProperty, "Line");
        return divider;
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
        ReleaseFocusWindow();
        StopWheel();
        AssignDocument(null);
        displayedRuns.Clear();
        if (!saving)
            model?.Dispose();
        model = null;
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
