using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Threading;

namespace ViewEverything.Native;

internal sealed class BookView : DocumentView
{
    private readonly FlowDocumentScrollViewer reader = new()
    {
        MinZoom = 65, MaxZoom = 245, ZoomIncrement = 10,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, IsSelectionEnabled = true
    };
    private readonly ComboBox choices = new() { Width = 300, Margin = new Thickness(4, 1, 4, 1), VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBlock counter = Ui.Label("", 12);
    private readonly Button back;
    private readonly Button next;
    private readonly Button? export;
    private BookPackage? book;
    private NativeMarkup.Page? page;
    private CancellationTokenSource? loading;
    private int chapter = -1;
    private bool requested;
    private bool initializing;
    private string? requestedAnchor;

    public BookView(string path, bool preview) : base(path, preview)
    {
        back = Tool("上一章", () => Choose(chapter - 1));
        AutomationProperties.SetName(choices, "章节");
        choices.SelectionChanged += (_, _) =>
        {
            if (!initializing && choices.SelectedIndex >= 0)
                _ = Run(() => ShowChapter(choices.SelectedIndex, requestedAnchor));
            requestedAnchor = null;
        };
        Tools.Children.Add(choices);
        next = Tool("下一章", () => Choose(chapter + 1));
        Tool("A−", () => AdjustZoom(-10), "缩小");
        Tool("A+", () => AdjustZoom(10), "放大");
        Tool("100%", () =>
        {
            reader.Zoom = 100;
            NativeMarkup.FitImages(page, reader);
        }, "重置大小");
        if (!preview) export = Tool("导出文本", () => _ = SaveAsAsync());
        counter.Margin = new Thickness(8, 0, 5, 0);
        counter.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        Tools.Children.Add(counter);
        reader.SetResourceReference(BackgroundProperty, "Panel");
        reader.SizeChanged += (_, _) => NativeMarkup.FitImages(page, reader);
        Layout.Children.Add(reader);
        Loaded += (_, _) =>
        {
            if (requested) return;
            requested = true;
            _ = Run(OpenBook);
        };
        PreviewKeyDown += OnReaderKey;
        UpdateControls();
    }

    private async Task OpenBook()
    {
        Notice("正在读取电子书…");
        var token = Lifetime.Token;
        BookPackage loaded = await Task.Run(() => BookPackage.Open(FilePath, token), token);
        token.ThrowIfCancellationRequested();
        book = loaded;
        initializing = true;
        for (int i = 0; i < book.Chapters.Count; i++)
            choices.Items.Add($"{i + 1} · {book.Chapters[i].Title}");
        initializing = false;
        if (book.Comic)
        {
            back.Content = "上一页";
            next.Content = "下一页";
            if (export is not null) export.Visibility = Visibility.Collapsed;
        }
        choices.ToolTip = book.Author.Length > 0 ? $"{book.Title} · {book.Author}" : book.Title;
        Choose(0);
    }

    private void Choose(int index, string? anchor = null)
    {
        if (book is null || index < 0 || index >= book.Chapters.Count) return;
        if (choices.SelectedIndex == index)
        {
            if (anchor is not null) ScrollTo(anchor);
            return;
        }
        requestedAnchor = anchor;
        choices.SelectedIndex = index;
    }

    private async Task ShowChapter(int index, string? anchor)
    {
        if (book is null) return;
        loading?.Cancel();
        using var current = CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token);
        loading = current;
        chapter = index;
        page = null;
        reader.Document = null;
        Notice(book.Comic ? "正在加载页面…" : "正在加载章节…");
        UpdateControls();
        try
        {
            var content = await Task.Run(() => book.Read(index, current.Token), current.Token);
            current.Token.ThrowIfCancellationRequested();
            var native = NativeMarkup.Render(content.Markup, content.Images, FollowLink, book.Comic);
            page = native;
            reader.Document = native.Document;
            NativeMarkup.FitImages(page, reader);
            if (anchor is not null) ScrollTo(anchor);
            Notice("");
        }
        finally
        {
            if (ReferenceEquals(loading, current))
            {
                loading = null;
                UpdateControls();
            }
        }
    }

    private void FollowLink(string reference)
    {
        if (book is null || chapter < 0) return;
        string current = book.Chapters[chapter].Path;
        string? resolved = BookPackage.Resolve(current, reference);
        if (resolved is null) return;

        string? anchor = reference.Contains('#') ? Uri.UnescapeDataString(reference[(reference.IndexOf('#') + 1)..]) : null;
        if (resolved == current && anchor is not null) { ScrollTo(anchor); return; }
        for (int i = 0; i < book.Chapters.Count; i++)
        {
            if (!string.Equals(book.Chapters[i].Path, resolved, StringComparison.Ordinal)) continue;
            Choose(i, anchor);
            break;
        }
    }

    private void ScrollTo(string anchor)
    {
        if (page?.Anchors.TryGetValue(anchor, out FrameworkContentElement? target) != true) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (target is not null) NativeMarkup.BringAnchorIntoView(reader, target);
        }));
    }

    private void AdjustZoom(int delta)
    {
        reader.Zoom = Math.Clamp(reader.Zoom + delta, reader.MinZoom, reader.MaxZoom);
        NativeMarkup.FitImages(page, reader);
    }

    private void UpdateControls()
    {
        int count = book?.Chapters.Count ?? 0;
        back.IsEnabled = count > 0 && chapter > 0;
        next.IsEnabled = count > 0 && chapter + 1 < count;
        choices.IsEnabled = count > 0;
        counter.Text = count > 0 ? $"{chapter + 1} / {count}" : "";
        if (export is not null) export.IsEnabled = page is not null && book?.Comic == false;
    }

    private void OnReaderKey(object sender, KeyEventArgs args)
    {
        if (args.OriginalSource is not DependencyObject source || ItemsControl.ItemsControlFromItemContainer(source) is ComboBox
            || choices.IsKeyboardFocusWithin) return;
        if (Keyboard.Modifiers == ModifierKeys.Control && args.Key is Key.OemPlus or Key.Add or Key.OemMinus or Key.Subtract)
        {
            AdjustZoom(args.Key is Key.OemPlus or Key.Add ? 10 : -10);
            args.Handled = true;
        }
        else if (!Preview && Keyboard.Modifiers == ModifierKeys.Alt && args.Key is Key.Left or Key.Right)
        {
            Choose(chapter + (args.Key == Key.Left ? -1 : 1));
            args.Handled = true;
        }
    }

    public override Task<bool> SaveAsAsync()
    {
        if (Preview || page is null || book?.Comic != false) return Task.FromResult(false);
        string text = new TextRange(page.Document.ContentStart, page.Document.ContentEnd).Text.Trim();
        return Export(Ui.Name(FilePath, $"-{chapter + 1}.txt"), stream =>
            stream.WriteAsync(Encoding.UTF8.GetBytes(text)).AsTask(), clean: false);
    }

    public override void Dispose()
    {
        base.Dispose();
        loading?.Cancel();
        page = null;
        reader.Document = null;
    }
}
