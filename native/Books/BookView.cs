using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;

namespace ViewEverything.Native;

internal sealed class BookView : DocumentView, IReadingSurface
{
    private readonly BookStrip reader = new();
    private readonly ComboBox choices = new()
    {
        Margin = new Thickness(5, 0, 5, 0), VerticalContentAlignment = VerticalAlignment.Center
    };
    private readonly TextBlock counter = Ui.Label("", 12);
    private readonly Button back;
    private readonly Button next;
    private readonly Button? export;
    private readonly Button reset;
    private BookPackage? book;
    private bool requested;
    private bool settingChoice;

    public FrameworkElement CommandBar => Tools;
    public Size? NaturalPageSize { get; private set; }
    public event Action<Size>? PageSizeAvailable;

    readonly string format;
    public BookView(string path, bool preview,string format) : base(path, preview)
    {
        this.format=format;
        var navigation = ReadingCommands.Group(Tools);
        back = ReadingCommands.Icon(navigation, "\uE76B", "上一章", () => Choose(reader.Current - 1), "Alt+←");
        AutomationProperties.SetName(choices, "章节");
        choices.Width = preview ? 144 : 215;
        choices.SelectionChanged += (_, _) =>
        {
            if (!settingChoice && choices.SelectedIndex >= 0) Choose(choices.SelectedIndex);
        };
        navigation.Children.Add(choices);
        next = ReadingCommands.Icon(navigation, "\uE76C", "下一章", () => Choose(reader.Current + 1), "Alt+→");

        var scale = ReadingCommands.Group(Tools);
        ReadingCommands.Icon(scale, "\uE71F", "缩小", () => AdjustZoom(-10), "Ctrl+−");
        reset = Ui.Action("100%", () => SetZoom(100), "重置大小 · Ctrl+0");
        AutomationProperties.SetName(reset, "重置阅读大小");
        scale.Children.Add(reset);
        ReadingCommands.Icon(scale, "\uE8A3", "放大", () => AdjustZoom(10), "Ctrl+＋");
        if (!preview)
            export = ReadingCommands.Icon(ReadingCommands.Group(Tools), "\uE74E", "导出本章文本", () => _ = SaveAsAsync(), "Ctrl+S");

        counter.Margin = new Thickness(8, 0, 5, 0);
        counter.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        Tools.Children.Add(counter);
        Layout.Children.Add(reader);
        reader.CurrentChanged += UpdateCurrent;
        reader.PageRealized += _ => UpdateControls();
        reader.LinkClicked += FollowLink;
        reader.SizeAvailable += size =>
        {
            if (NaturalPageSize is not null) return;
            NaturalPageSize = size;
            PageSizeAvailable?.Invoke(size);
        };
        Loaded += (_, _) =>
        {
            if (requested) return;
            requested = true;
            _ = Run(OpenBook);
        };
        PreviewKeyDown += OnReaderKey;
        PreviewMouseWheel += (_, args) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            AdjustZoom(args.Delta > 0 ? 10 : -10);
            args.Handled = true;
        };
        UpdateControls();
    }

    public void SetCommandBarHosted(bool hosted) => ReadingCommands.Host(Layout, Tools, hosted);

    public void SetTopInset(double dips) => reader.SetInset(dips);

    private async Task OpenBook()
    {

        var token = Lifetime.Token;
        BookPackage loaded = await Task.Run(() => BookPackage.Open(FilePath, token,format), token);
        token.ThrowIfCancellationRequested();
        book = loaded;
        string[] labels = new string[book.Chapters.Count];
        for (int i = 0; i < labels.Length; i++) labels[i] = $"{i + 1} · {book.Chapters[i].Title}";
        settingChoice = true;
        choices.ItemsSource = labels;
        settingChoice = false;

        if(format==".md"){
            ReadingCommands.Label(back,"上一节","Alt+←");
            ReadingCommands.Label(next,"下一节","Alt+→");
            if(export!=null)ReadingCommands.Label(export,"导出本节文本","Ctrl+S");
        }
        if (book.Comic)
        {
            ReadingCommands.Label(back, "上一页", "Alt+←");
            ReadingCommands.Label(next, "下一页", "Alt+→");
            AutomationProperties.SetName(choices, "页码");
            if (export is not null) export.Visibility = Visibility.Collapsed;
        }
        choices.ToolTip = book.Author.Length > 0 ? $"{book.Title} · {book.Author}" : book.Title;
        reader.Open(book, token);
        Notice("");
        UpdateControls();
    }

    private void Choose(int index, string? anchor = null) => reader.GoTo(index, anchor);

    private void FollowLink(int from, string reference)
    {
        if (book is null || from < 0 || from >= book.Chapters.Count) return;
        string current = book.Chapters[from].Path;
        string? resolved = BookPackage.Resolve(current, reference);
        if (resolved is null) return;
        int hash = reference.IndexOf('#');
        string? anchor = hash >= 0 ? Uri.UnescapeDataString(reference[(hash + 1)..]) : null;
        for (int i = 0; i < book.Chapters.Count; i++)
        {
            if (!string.Equals(book.Chapters[i].Path, resolved, StringComparison.Ordinal)) continue;
            Choose(i, anchor);
            break;
        }
    }

    private void UpdateCurrent(int index)
    {
        settingChoice = true;
        choices.SelectedIndex = index;
        settingChoice = false;
        UpdateControls();
    }

    private void AdjustZoom(int delta) => SetZoom(reader.Zoom + delta);

    private void SetZoom(double value)
    {
        reader.SetZoom(value);
        reset.Content = $"{reader.Zoom:0}%";
    }

    private void UpdateControls()
    {
        int count = book?.Chapters.Count ?? 0;
        int index = reader.Current;
        back.IsEnabled = count > 0 && index > 0;
        next.IsEnabled = index >= 0 && index + 1 < count;
        choices.IsEnabled = count > 0;
        counter.Text = index >= 0 ? $"{index + 1} / {count}" : "";
        if (export is not null) export.IsEnabled = reader.CurrentDocument is not null && book?.Comic == false;
    }

    private void OnReaderKey(object sender, KeyEventArgs args)
    {
        var key = args.Key == Key.System ? args.SystemKey : args.Key;
        if (choices.IsKeyboardFocusWithin || choices.IsDropDownOpen) return;
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (key is Key.OemPlus or Key.Add) AdjustZoom(10);
            else if (key is Key.OemMinus or Key.Subtract) AdjustZoom(-10);
            else if (key is Key.D0 or Key.NumPad0) SetZoom(100);
            else if (key == Key.Home) Choose(0);
            else if (key == Key.End && book is not null) Choose(book.Chapters.Count - 1);
            else return;
        }
        else if (Keyboard.Modifiers == ModifierKeys.Alt && key is Key.Left or Key.Right)
            Choose(reader.Current + (key == Key.Left ? -1 : 1));
        else if (Keyboard.Modifiers == ModifierKeys.None && key is Key.PageUp or Key.PageDown)
        {
            if (key == Key.PageUp) reader.PageUp();
            else reader.PageDown();
        }
        else return;
        args.Handled = true;
    }

    public override Task<bool> SaveAsAsync()
    {
        if (Preview || reader.CurrentDocument is not { } document || book?.Comic != false) return Task.FromResult(false);
        string text = new TextRange(document.ContentStart, document.ContentEnd).Text.Trim();
        return Export(Ui.Name(FilePath, $"-{reader.Current + 1}.txt"), stream =>
            stream.WriteAsync(Encoding.UTF8.GetBytes(text)).AsTask(), clean: false);
    }

    public override void Dispose()
    {
        base.Dispose();
        reader.Release();
    }
}
