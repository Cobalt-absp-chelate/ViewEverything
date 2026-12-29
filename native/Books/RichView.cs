using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace ViewEverything.Native;

internal sealed class RichView : DocumentView, IReadingSurface
{
    private readonly bool rtf;
    private readonly Grid host = new();
    private readonly RichTextBox rich = new()
    {
        BorderThickness = new Thickness(0), VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Padding = new Thickness(23, 17, 23, 25), FontSize = 17
    };
    private readonly FlowDocumentScrollViewer rendered = new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, IsSelectionEnabled = true,
        MinZoom = 60, MaxZoom = 250
    };
    private readonly TextBox source = new()
    {
        BorderThickness = new Thickness(0), Padding = new Thickness(16), AcceptsReturn = true, AcceptsTab = true,
        FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 14,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        TextWrapping = TextWrapping.NoWrap, Visibility = Visibility.Collapsed
    };
    private readonly Button? editMode;
    private bool requested;
    private bool ready;
    private bool showingSource;
    private string savedSource = "";
    private string renderedSource = "";
    private NativeMarkup.Page? htmlPage;
    private double topInset;

    public FrameworkElement CommandBar => Tools;
    public Size? NaturalPageSize => null;
    public event Action<Size>? PageSizeAvailable { add { } remove { } }

    public RichView(string path, bool preview) : base(path, preview)
    {
        rtf = Path.GetExtension(path).Equals(".rtf", StringComparison.OrdinalIgnoreCase);
        host.SetResourceReference(BackgroundProperty, "Panel");
        if (rtf)
        {
            rich.SetResourceReference(BackgroundProperty, "Panel");
            rich.SetResourceReference(ForegroundProperty, "Ink");
            rich.IsReadOnly = preview;
            host.Children.Add(rich);
            if (!preview)
            {
                var type = ReadingCommands.Group(Tools);
                FormatButton(type, "\uE8DD", "粗体", EditingCommands.ToggleBold, "Ctrl+B");
                FormatButton(type, "\uE8DB", "斜体", EditingCommands.ToggleItalic, "Ctrl+I");
                FormatButton(type, "\uE8DC", "下划线", EditingCommands.ToggleUnderline, "Ctrl+U");
                var alignment = ReadingCommands.Group(Tools);
                FormatButton(alignment, "\uE8E4", "左对齐", EditingCommands.AlignLeft);
                FormatButton(alignment, "\uE8E3", "居中", EditingCommands.AlignCenter);
                FormatButton(alignment, "\uE8E2", "右对齐", EditingCommands.AlignRight);
                var lists = ReadingCommands.Group(Tools);
                FormatButton(lists, "\uE8FD", "项目符号", EditingCommands.ToggleBullets);
                FormatButton(lists, "\uEA1C", "编号", EditingCommands.ToggleNumbering);
                var sizes = new ComboBox { Width = 65, Margin = new Thickness(4), ItemsSource = new[] { 11, 12, 14, 16, 18, 20, 24, 28, 36, 48 } };
                AutomationProperties.SetName(sizes, "文字大小");
                sizes.SelectionChanged += (_, _) => { if (ready && sizes.SelectedItem is int size) { rich.Selection.ApplyPropertyValue(TextElement.FontSizeProperty, (double)size); rich.Focus(); } };
                type.Children.Add(sizes);
                rich.TextChanged += (_, _) => { if (ready) Changed(); };
            }
        }
        else
        {
            source.IsReadOnly = preview;
            source.SetResourceReference(BackgroundProperty, "Panel");
            source.SetResourceReference(ForegroundProperty, "Ink");
            rendered.SetResourceReference(BackgroundProperty, "Panel");
            rendered.SizeChanged += (_, _) => NativeMarkup.FitImages(htmlPage, rendered);
            host.Children.Add(rendered);
            host.Children.Add(source);
            editMode = ReadingCommands.Icon(ReadingCommands.Group(Tools), "\uE943", "查看源代码", () => _ = Run(SwitchMode));
            source.TextChanged += (_, _) => { if (ready) Changed(!string.Equals(source.Text, savedSource, StringComparison.Ordinal)); };
            var zoom = ReadingCommands.Group(Tools);
            ReadingCommands.Icon(zoom, "\uE71F", "缩小", () => ZoomHtml(-10));
            ReadingCommands.Icon(zoom, "\uE8A3", "放大", () => ZoomHtml(10));
        }
        if (!preview)
        {
            var outputs = ReadingCommands.Group(Tools);
            ReadingCommands.Icon(outputs, "\uE74E", "另存为", () => _ = SaveAsAsync(), "Ctrl+S");
            ReadingCommands.Icon(outputs, "\uE8A5", "导出纯文本", () => _ = ExportText());
        }
        Layout.Children.Add(host);
        Loaded += (_, _) =>
        {
            if (requested) return;
            requested = true;
            _ = Run(Open);
        };
    }

    public void SetCommandBarHosted(bool hosted) => ReadingCommands.Host(Layout, Tools, hosted);

    public void SetTopInset(double dips)
    {
        if (!double.IsFinite(dips)) return;
        topInset = Math.Max(0, dips);
        rich.Padding = new Thickness(23, 17 + topInset, 23, 25);
        source.Padding = new Thickness(16, 16 + topInset, 16, 16);
        if (htmlPage is not null) htmlPage.Document.PagePadding = new Thickness(26, 19 + topInset, 26, 35);
    }

    private async Task Open()
    {
        Notice("正在加载文档…");
        if (new FileInfo(FilePath).Length > RichTextFiles.TextLimit) throw new InvalidDataException("文档超过 16 MB。");
        byte[] bytes = await File.ReadAllBytesAsync(FilePath, Lifetime.Token);
        if (rtf)
        {
            var range = new TextRange(rich.Document.ContentStart, rich.Document.ContentEnd);
            using var data = new MemoryStream(bytes, writable: false);
            range.Load(data, DataFormats.Rtf);
        }
        else
        {
            savedSource = RichTextFiles.Decode(bytes);
            source.Text = savedSource;
            await ShowHtml();
        }

        ready = true;
        Notice("");
    }

    private async Task SwitchMode()
    {
        if (!ready) return;
        if (showingSource) await ShowHtml();
        showingSource = !showingSource;
        rendered.Visibility = showingSource ? Visibility.Collapsed : Visibility.Visible;
        source.Visibility = showingSource ? Visibility.Visible : Visibility.Collapsed;
        if (editMode is not null)
        {
            editMode.Content = Ui.Glyph(showingSource ? "\uE890" : "\uE943");
            ReadingCommands.Label(editMode, showingSource ? "返回预览" : "查看源代码", null);
        }
        if (showingSource) source.Focus();
    }

    private async Task ShowHtml()
    {
        string html = source.Text;
        if (rendered.Document is not null && html == renderedSource) return;
        var token = Lifetime.Token;
        var content = await Task.Run(() =>
        {
            MarkupNode tree = NativeMarkup.Parse(html, token);
            return (Tree: tree, Images: RichTextFiles.HtmlImages(FilePath, tree, token));
        }, token);
        token.ThrowIfCancellationRequested();
        NativeMarkup.Page page = null!;
        page = NativeMarkup.Render(content.Tree, content.Images, href =>
        {
            if (href.StartsWith('#') && page.Anchors.TryGetValue(Uri.UnescapeDataString(href[1..]), out var target))
                NativeMarkup.BringAnchorIntoView(rendered, target);
        });
        rendered.Document = page.Document;
        htmlPage = page;
        if (topInset > 0) SetTopInset(topInset);
        NativeMarkup.FitImages(htmlPage, rendered);
        renderedSource = html;
    }

    private void ZoomHtml(int delta)
    {
        rendered.Zoom = Math.Clamp(rendered.Zoom + delta, rendered.MinZoom, rendered.MaxZoom);
        NativeMarkup.FitImages(htmlPage, rendered);
    }

    private void FormatButton(Panel group, string glyph, string label, RoutedUICommand command, string? shortcut = null)
    {
        var button = ReadingCommands.Icon(group, glyph, label, null, shortcut);
        button.Command = command;
        button.CommandTarget = rich;
    }

    private byte[] SaveRtf()
    {
        var range = new TextRange(rich.Document.ContentStart, rich.Document.ContentEnd);
        using var destination = new MemoryStream();
        range.Save(destination, DataFormats.Rtf);
        return destination.ToArray();
    }

    public override async Task<bool> SaveAsAsync()
    {
        if (Preview || !ready) return false;
        string html = source.Text;
        byte[] bytes = rtf ? SaveRtf() : Encoding.UTF8.GetBytes(html);
        bool result = await Export(Ui.Name(FilePath, "-副本" + Path.GetExtension(FilePath)), stream =>
            stream.WriteAsync(bytes).AsTask(), clean: false);
        if (result)
        {
            if (rtf)
            {
                Changed(!SaveRtf().AsSpan().SequenceEqual(bytes));
            }
            else
            {
                savedSource = html;
                Changed(!string.Equals(source.Text, savedSource, StringComparison.Ordinal));
            }
        }
        return result;
    }

    private async Task ExportText()
    {
        if (!ready) return;
        if (!rtf) await Run(ShowHtml);
        var doc = rtf ? rich.Document : rendered.Document;
        if (doc is null) return;
        string plain = new TextRange(doc.ContentStart, doc.ContentEnd).Text.Trim();
        await Export(Ui.Name(FilePath, "-文本.txt"), stream => stream.WriteAsync(Encoding.UTF8.GetBytes(plain)).AsTask(), clean: false);
    }
}
