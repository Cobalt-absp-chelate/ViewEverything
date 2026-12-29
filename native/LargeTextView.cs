using System;
using System.Buffers;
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
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace ViewEverything.Native;

internal sealed class LargeTextView : ToolbarDocument
{
    private readonly TextSurface surface = new();
    private readonly ScrollViewer scroll = new()
    {
        CanContentScroll = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, PanningMode = PanningMode.Both
    };
    private readonly ComboBox encoding = new() { Width = 106, Margin = new Thickness(4, 0, 4, 0) };
    private readonly TextBox query = new() { Width = 186, MaxLength = 256, Margin = new Thickness(4, 0, 4, 0) };
    private readonly TextBox jump = new() { Width = 112, Margin = new Thickness(4, 0, 4, 0) };
    private readonly TextBlock heading = Ui.Label("", 12);
    private readonly WrapPanel searchBar = new() { Margin = new Thickness(12, 3, 12, 4), Visibility = Visibility.Collapsed };
    private readonly Border searchPanel = new() { Visibility = Visibility.Collapsed };
    private readonly Button searchPrevious;
    private readonly Button searchNext;
    private readonly Button jumpButton;
    private TextIndex? index;
    private CancellationTokenSource? openSource;
    private CancellationTokenSource? findSource;
    private CancellationTokenSource? sliceSource;
    private bool initialized;
    private bool busyReading;
    private (long Row, int Rows, long Column, int Columns)? pending;
    private (long Row, int Rows, long Column, int Columns)? reading;
    private Hit? match;
    private string priorQuery = "";
    private double topInset;

    internal LargeTextView(string path, bool preview, bool forceHex = false) : base(path, preview)
    {
        encoding.ItemsSource = new[] { "自动编码", "UTF-8", "GB18030", "UTF-16 LE", "UTF-16 BE", "Windows-1252", "十六进制" };
        encoding.SelectedIndex = forceHex ? 6 : 0;
        AutomationProperties.SetName(encoding, "文本编码");
        if (!forceHex) Tools.Children.Add(encoding);
        encoding.SelectionChanged += (_, _) => { if (initialized) _ = Open(reset: true); };
        AddIcon(Tools, "\uE721", "在整个文件中查找 · Ctrl+F", FindBox);
        AddIcon(Tools, "\uE72C", "重新读取文件", () => _ = Open(reset: false));
        AddIcon(Tools, "\uE71F", "缩小文字 · Ctrl+−", () => Zoom(-1));
        AddIcon(Tools, "\uE8A3", "放大文字 · Ctrl+＋", () => Zoom(1));
        heading.Margin = new Thickness(8, 0, 6, 0);
        heading.SetResourceReference(ForegroundProperty, "Muted");
        Tools.Children.Add(heading);

        AutomationProperties.SetName(query, "在整个文件中查找");
        query.ToolTip = "在整个文件中查找";
        searchBar.Children.Add(query);
        searchPrevious = AddIcon(searchBar, "\uE70E", "上一个结果 · Shift+F3", () => _ = Find(previous: true));
        searchNext = AddIcon(searchBar, "\uE70D", "下一个结果 · F3", () => _ = Find(previous: false));
        AutomationProperties.SetName(jump, "行号或字节偏移");
        jump.ToolTip = "输入行号，或在十六进制模式输入字节偏移";
        searchBar.Children.Add(jump);
        jumpButton = AddIcon(searchBar, "\uE72A", "跳转 · Ctrl+G", () => _ = Run(Go));
        jumpButton.IsEnabled = false;
        AddIcon(searchBar, "\uE8BB", "收起查找栏 · Esc", CloseSearch);
        searchPanel.Child = searchBar;
        searchPanel.SetResourceReference(BackgroundProperty, "Panel");
        DockPanel.SetDock(searchPanel, Dock.Top);
        Layout.Children.Add(searchPanel);

        AutomationProperties.SetName(surface, "大型文件内容");
        scroll.Content = surface;
        scroll.PreviewMouseWheel += (_, args) =>
        {
            if (Keyboard.Modifiers == ModifierKeys.Control) return;
            surface.Wheel(args.Delta);
            args.Handled = true;
        };
        scroll.PreviewMouseDown += (_, _) => surface.StopWheel();
        Layout.Children.Add(scroll);
        surface.WindowChanged += QueueSlice;
        surface.CopyRequested += () => _ = CopyLines();
        query.TextChanged += (_, _) =>
        {
            findSource?.Cancel();
            match = null;
            surface.Mark(null);
        };
        query.KeyDown += (_, args) =>
        {
            if (args.Key != Key.Enter) return;
            _ = Find(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
            args.Handled = true;
        };
        jump.KeyDown += (_, args) =>
        {
            if (args.Key != Key.Enter) return;
            _ = Run(Go);
            args.Handled = true;
        };
        PreviewKeyDown += HandleKey;
        PreviewMouseWheel += (_, args) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            Zoom(args.Delta > 0 ? 1 : -1);
            args.Handled = true;
        };
        Loaded += (_, _) =>
        {
            if (initialized) return;
            initialized = true;
            _ = Open(reset: true);
        };
    }

    public override void SetTopInset(double dips)
    {
        topInset = double.IsFinite(dips) ? Math.Max(0, dips) : 0;
        surface.SetInset(searchPanel.Visibility == Visibility.Visible ? 0 : topInset);
        searchPanel.Padding = new Thickness(0, topInset, 0, 0);
    }

    private async Task Open(bool reset)
    {
        openSource?.Cancel();
        findSource?.Cancel();
        sliceSource?.Cancel();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token);
        openSource = request;
        index = null;
        pending = null;
        match = null;
        long prior = reset ? 0 : surface.FirstRow;
        surface.Reset();
        jumpButton.IsEnabled = false;
        Notice("正在读取文件…");
        try
        {
            int selected = encoding.SelectedIndex;
            var document = await Task.Run(() => TextIndex.Open(FilePath, selected), request.Token);
            request.Token.ThrowIfCancellationRequested();
            index = document;
            jumpButton.IsEnabled = true;
            jump.ToolTip = document.Hex ? "输入 0x 十六进制字节偏移或十进制字节偏移" : "输入行号，或输入 50% 跳到文件中部";
            query.ToolTip = document.Hex ? "查找文本或字节，例如 4D 5A" : "在整个文件中查找";
            RefreshExtent(document);
            if (document.Hex) surface.Go(prior, 0);
            Notice("");
            if (document.Hex) return;

            var update = new Progress<bool>(_ =>
            {
                if (ReferenceEquals(index, document) && !request.IsCancellationRequested)
                    RefreshExtent(document);
            });
            await Task.Run(() => document.Build(update, request.Token), request.Token);
            request.Token.ThrowIfCancellationRequested();
            RefreshExtent(document);
            if (prior > 0) surface.Go(prior, 0);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (!request.IsCancellationRequested) Notice(error.Message); }
        finally
        {
            if (ReferenceEquals(openSource, request)) openSource = null;
        }
    }

    private void RefreshExtent(TextIndex document)
    {
        long minimum = document.Hex ? 0 : (match?.Start.Column ?? 0) + (match is null ? 0 : 35);
        surface.SetExtent(document.Rows, Math.Max(document.Columns, minimum), document.Hex);
        heading.Text = $"{document.Label}   {Ui.Size(document.Length)}";
        QueueSlice();
    }

    private void QueueSlice()
    {
        if (index is null || Lifetime.IsCancellationRequested) return;
        var request = surface.Request();
        if (surface.Has(request) && !surface.NeedsMore(index.Rows, request)) return;
        pending = request;
        if (reading is { } active && (Math.Abs(active.Row - request.Row) >= 96 || Math.Abs(active.Column - request.Column) >= 288))
            sliceSource?.Cancel();
        if (!busyReading) _ = ReadSlice();
    }

    private async Task ReadSlice()
    {
        busyReading = true;
        try
        {
            while (pending is { } request && index is { } document)
            {
                pending = null;
                reading = request;
                using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token);
                sliceSource = cancel;
                try
                {
                    var data = await Task.Run(() => document.Read(request.Row, request.Rows, request.Column, request.Columns, cancel.Token), cancel.Token);
                    if (!cancel.IsCancellationRequested && ReferenceEquals(index, document))
                        surface.Present(request.Row, request.Column, data, request.Columns);
                }
                catch (OperationCanceledException) { }
                catch (Exception error) { if (!cancel.IsCancellationRequested && ReferenceEquals(index, document)) Notice(error.Message); }
                finally { if (ReferenceEquals(sliceSource, cancel)) sliceSource = null; }
            }
        }
        finally { reading = null; busyReading = false; }
    }

    private async Task Find(bool previous)
    {
        if (index is not { } document || query.Text.Length == 0) { FindBox(); return; }
        findSource?.Cancel();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token);
        findSource = request;
        searchPrevious.IsEnabled = searchNext.IsEnabled = false;
        string term = query.Text;
        TextPosition from = match is { } hit && priorQuery == term
            ? hit.Start with { Column = hit.Start.Column + (previous ? 0 : 1) }
            : new TextPosition(surface.FirstRow, 0);
        Notice("正在查找整个文件…");
        try
        {
            Hit? found = await Task.Run(() => document.Search(term, from, previous, request.Token), request.Token);
            request.Token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(index, document)) return;
            if (found is not { } next) { Notice("没有找到匹配内容"); return; }
            match = next;
            priorQuery = term;
            surface.Mark(next);
            if (!document.Hex && next.Start.Row >= document.Rows)
                await WaitForRow(document, next.Start.Row, request.Token);
            if (!ReferenceEquals(index, document)) return;
            RefreshExtent(document);
            surface.Go(next.Start.Row, document.Hex ? next.Start.Column * 3 : next.Start.Column);
            Notice(document.Hex ? $"找到匹配，偏移 0x{next.Start.Row * 16 + next.Start.Column:X}" : $"找到匹配，第 {next.Start.Row + 1:N0} 行");
        }
        catch (OperationCanceledException) { if (ReferenceEquals(findSource, request)) Notice(""); }
        catch (Exception error) { if (!request.IsCancellationRequested) Notice(error.Message); }
        finally
        {
            if (ReferenceEquals(findSource, request))
            {
                findSource = null;
                searchPrevious.IsEnabled = searchNext.IsEnabled = true;
            }
        }
    }

    private async Task Go()
    {
        if (index is not { } document) return;
        string value = jump.Text.Trim();
        long row;
        if (value.EndsWith('%') && double.TryParse(value[..^1], out double fraction) && double.IsFinite(fraction))
        {
            if (!document.Hex && !document.Indexed) await WaitForRow(document, long.MaxValue, Lifetime.Token);
            row = (long)((document.Rows - 1) * Math.Clamp(fraction / 100, 0, 1));
        }
        else if (document.Hex)
        {
            long number;
            bool valid = value.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                ? long.TryParse(value.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out number)
                : long.TryParse(value, NumberStyles.Integer | NumberStyles.AllowThousands, CultureInfo.CurrentCulture, out number);
            if (!valid || number < 0) { Notice("请输入有效的字节偏移"); return; }
            row = number / 16;
        }
        else
        {
            if (!long.TryParse(value, NumberStyles.Integer | NumberStyles.AllowThousands, CultureInfo.CurrentCulture, out long line) || line < 1)
            { Notice("请输入有效的行号"); return; }
            row = line - 1;
            if (row >= document.Rows && !document.Indexed)
            {
                Notice("正在定位行号…");
                await WaitForRow(document, row, Lifetime.Token);
            }
        }
        if (!ReferenceEquals(index, document) || Lifetime.IsCancellationRequested) return;
        RefreshExtent(document);
        surface.Go(Math.Clamp(row, 0, document.Rows - 1), 0);
        surface.Focus();
        Notice("");
    }

    private static async Task WaitForRow(TextIndex document, long row, CancellationToken token)
    {
        while (!document.Indexed && document.Rows <= row) await Task.Delay(50, token);
    }

    private async Task CopyLines()
    {
        if (index is not { } document || surface.Selection is not { } selection) return;
        try
        {
            string[] rows = await Task.Run(() => document.Read(selection.First,
                (int)Math.Min(160, selection.Last - selection.First + 1), 0, 4096, Lifetime.Token), Lifetime.Token);
            if (Lifetime.IsCancellationRequested || !ReferenceEquals(index, document)) return;
            Clipboard.SetText(string.Join(Environment.NewLine, rows));
            if (selection.Last - selection.First >= 160) Notice("已复制所选范围的前 160 行");
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (!Lifetime.IsCancellationRequested) Notice(error.Message); }
    }

    private void HandleKey(object sender, KeyEventArgs args)
    {
        Key key = args.Key == Key.System ? args.SystemKey : args.Key;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            if (key == Key.F) FindBox();
            else if (key == Key.G) { FindBox(); jump.Focus(); jump.SelectAll(); }
            else if (key is Key.Add or Key.OemPlus) Zoom(1);
            else if (key is Key.Subtract or Key.OemMinus) Zoom(-1);
            else if (!query.IsKeyboardFocused && !jump.IsKeyboardFocused && key == Key.Home) surface.Go(0, 0);
            else if (!query.IsKeyboardFocused && !jump.IsKeyboardFocused && key == Key.End && index is { } document) surface.Go(document.Rows - 1, 0);
            else return;
        }
        else if (key == Key.F3) _ = Find(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        else if (key == Key.Escape && searchPanel.Visibility == Visibility.Visible) CloseSearch();
        else return;
        args.Handled = true;
    }

    private void Zoom(int delta) => surface.Zoom(delta);
    private void FindBox()
    {
        searchPanel.Visibility = searchBar.Visibility = Visibility.Visible;
        SetTopInset(topInset);
        query.Focus();
        query.SelectAll();
    }
    private void CloseSearch()
    {
        searchPanel.Visibility = searchBar.Visibility = Visibility.Collapsed;
        SetTopInset(topInset);
        surface.Focus();
    }
    private static Button AddIcon(Panel panel, string glyph, string name, Action command)
    {
        var button = Ui.Icon(glyph, name, command);
        panel.Children.Add(button);
        return button;
    }

    public override void Dispose()
    {
        base.Dispose();
        surface.Reset();
        index = null;
    }

    private readonly record struct TextPosition(long Row, long Column)
    {
        internal bool Before(TextPosition other) => Row < other.Row || Row == other.Row && Column < other.Column;
    }
    private readonly record struct Hit(TextPosition Start, int Length);

    private sealed class TextIndex
    {
        private const int CheckpointStep = 128;
        private readonly string path;
        private readonly Encoding codec;
        private readonly int preamble;
        private readonly List<long> checkpoints;
        private long rows;
        private long columns = 120;
        private volatile bool indexed;

        internal bool Hex { get; }
        internal long Length { get; }
        internal string Label => Hex ? "HEX" : codec.WebName.ToUpperInvariant();
        internal bool Indexed => Hex || indexed;
        internal long Rows => Interlocked.Read(ref rows);
        internal long Columns => Hex ? 66 : Interlocked.Read(ref columns);

        private TextIndex(string path, Encoding codec, int preamble, bool hex, long length)
        {
            this.path = path;
            this.codec = codec;
            this.preamble = preamble;
            Hex = hex;
            Length = length;
            checkpoints = [preamble];
            rows = hex ? Math.Max(1, length / 16 + (length % 16 == 0 ? 0 : 1)) : 1;
        }

        internal static TextIndex Open(string path, int requested)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            using var stream = OpenRead(path);
            long length = stream.Length;
            byte[] head = new byte[Math.Min(48 * 1024L, length)];
            stream.ReadExactly(head);
            var sample = head.AsSpan();
            int bom = sample.StartsWith(new byte[] { 0xef, 0xbb, 0xbf }) ? 65001
                : sample.StartsWith(new byte[] { 0xff, 0xfe }) ? 1200 : sample.StartsWith(new byte[] { 0xfe, 0xff }) ? 1201 : 0;
            int page = requested switch { 1 => 65001, 2 => 54936, 3 => 1200, 4 => 1201, 5 => 1252, _ => bom };
            bool binary = requested == 6;
            if (page == 0 && !binary)
            {
                int evenZeros = 0, oddZeros = 0, controls = 0;
                for (int i = 0; i < head.Length; i++)
                {
                    if (head[i] == 0)
                    {
                        if ((i & 1) == 0) evenZeros++;
                        else oddZeros++;
                    }
                    if (head[i] < 32 && head[i] is not (9 or 10 or 12 or 13)) controls++;
                }
                if (oddZeros >= sample.Length / 7 && oddZeros > evenZeros * 7 && oddZeros > 4) page = 1200;
                else if (evenZeros >= sample.Length / 7 && evenZeros > oddZeros * 7 && evenZeros > 4) page = 1201;
                else if (evenZeros + oddZeros > 0 || controls > Math.Max(12, sample.Length / 45)) binary = true;
                else
                {
                    try { new UTF8Encoding(false, true).GetDecoder().GetCharCount(sample, false); page = 65001; }
                    catch (DecoderFallbackException) { page = 54936; }
                }
            }
            if (page == 0) page = 65001;
            return new TextIndex(path, Encoding.GetEncoding(page), !binary && bom == page ? page == 65001 ? 3 : 2 : 0, binary, length);
        }

        internal void Build(IProgress<bool> progress, CancellationToken token)
        {
            long row = 0, start = preamble, widest = 120;
            bool cr = false;
            int unit = codec.CodePage is 1200 or 1201 ? 2 : 1;
            using var stream = OpenRead(path);
            stream.Position = preamble;
            byte[] buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
            int capacity = 128 * 1024;
            long lastReport = Environment.TickCount64;
            try
            {
                while (stream.Position < Length)
                {
                    token.ThrowIfCancellationRequested();
                    long position = stream.Position;
                    int count = (int)Math.Min(capacity, Length - position);
                    stream.ReadExactly(buffer.AsSpan(0, count));
                    for (int i = 0; i + unit <= count; i += unit)
                    {
                        int character;
                        if (unit == 1)
                        {
                            if (!cr)
                            {
                                int delimiter = buffer.AsSpan(i, count - i).IndexOfAny((byte)'\r', (byte)'\n');
                                if (delimiter < 0) break;
                                i += delimiter;
                            }
                            character = buffer[i];
                        }
                        else character = codec.CodePage == 1200 ? buffer[i] | buffer[i + 1] << 8 : buffer[i] << 8 | buffer[i + 1];
                        long at = position + i;
                        if (cr)
                        {
                            cr = false;
                            if (character == '\n') { Boundary(at + unit, at - unit); continue; }
                            Boundary(at, at - unit);
                        }
                        if (character == '\r') cr = true;
                        else if (character == '\n') Boundary(at + unit, at);
                    }
                    Publish();
                    long now = Environment.TickCount64;
                    if (now - lastReport >= 200 || position == preamble) { lastReport = now; progress.Report(false); }
                }
                if (cr) Boundary(Length, Length - unit);
                widest = Math.Max(widest, (Length - start) / unit);
                Publish();
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
                indexed = true;
                progress.Report(true);
            }

            void Boundary(long next, long end)
            {
                widest = Math.Max(widest, (end - start) / unit);
                start = next;
                row++;
                if (row % CheckpointStep == 0)
                    lock (checkpoints) checkpoints.Add(next);
            }
            void Publish()
            {
                Interlocked.Exchange(ref rows, row + 1);
                Interlocked.Exchange(ref columns, widest + 2);
            }
        }

        internal string[] Read(long first, int count, long column, int width, CancellationToken token)
        {
            count = (int)Math.Clamp(Rows - first, 0, count);
            if (count == 0) return [];
            return Hex ? ReadHex(first, count, column, width, token) : ReadText(first, count, column, width, token);
        }

        private string[] ReadHex(long first, int count, long column, int width, CancellationToken token)
        {
            var rows = new string[count];
            using var stream = OpenRead(path);
            stream.Position = first * 16;
            byte[] data = new byte[Math.Min(count * 16L, Math.Max(0, Length - stream.Position))];
            stream.ReadExactly(data);
            for (int i = 0; i < rows.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                int length = Math.Max(0, Math.Min(16, data.Length - i * 16));
                var line = new StringBuilder(66);
                for (int j = 0; j < 16; j++)
                    line.Append(j < length ? data[i * 16 + j].ToString("X2") : "  ").Append(' ');
                line.Append("  ");
                for (int j = 0; j < length; j++)
                {
                    byte value = data[i * 16 + j];
                    line.Append(value is >= 32 and < 127 ? (char)value : '·');
                }
                string result = line.ToString();
                rows[i] = column >= result.Length ? "" : result.Substring((int)column, Math.Min(width, result.Length - (int)column));
            }
            return rows;
        }

        private string[] ReadText(long first, int count, long column, int width, CancellationToken token)
        {
            var partial = new StringBuilder?[count];
            Visit(first, first + count - 1, token, (part, row, offset) =>
            {
                long start = Math.Max(offset, column), end = Math.Min(offset + part.Length, column + width);
                if (end > start)
                {
                    int item = (int)(row - first);
                    (partial[item] ??= new StringBuilder()).Append(part.Slice((int)(start - offset), (int)(end - start)));
                }
                return row == first + count - 1 && offset + part.Length >= column + width;
            });
            return partial.Select(line => line?.ToString() ?? "").ToArray();
        }

        private delegate bool TextPart(ReadOnlySpan<char> characters, long row, long column);

        private void Visit(long first, long last, CancellationToken token, TextPart part)
        {
            long block, position;
            lock (checkpoints)
            {
                block = Math.Min(first / CheckpointStep, checkpoints.Count - 1);
                position = checkpoints[(int)block];
            }
            long row = block * CheckpointStep, column = 0;
            bool skipLf = false;
            using var file = OpenRead(path);
            file.Position = position;
            using var reader = new StreamReader(new SnapshotStream(file, Length), codec, false, 32 * 1024, leaveOpen: false);
            char[] chars = ArrayPool<char>.Shared.Rent(32 * 1024);
            try
            {
                int count;
                while (row <= last && (count = reader.Read(chars, 0, 32 * 1024)) > 0)
                {
                    token.ThrowIfCancellationRequested();
                    ReadOnlySpan<char> remaining = chars.AsSpan(0, count);
                    while (!remaining.IsEmpty && row <= last)
                    {
                        if (skipLf)
                        {
                            skipLf = false;
                            if (remaining[0] == '\n') { remaining = remaining[1..]; continue; }
                        }
                        int ending = remaining.IndexOfAny('\r', '\n');
                        int length = ending < 0 ? remaining.Length : ending;
                        if (length > 0 && row >= first && part(remaining[..length], row, column)) return;
                        column += length;
                        if (ending < 0) break;
                        skipLf = remaining[ending] == '\r';
                        remaining = remaining[(ending + 1)..];
                        row++;
                        column = 0;
                    }
                }
            }
            finally { ArrayPool<char>.Shared.Return(chars); }
        }

        internal Hit? Search(string query, TextPosition from, bool previous, CancellationToken token)
        {
            if (!Hex)
                return previous ? FindText(query, from, true, false, token) ?? FindText(query, from, true, true, token)
                    : FindText(query, from, false, false, token) ?? FindText(query, from, false, true, token);
            string compact = string.Concat(query.Where(character => !char.IsWhiteSpace(character)));
            byte[] needle;
            if (compact.Length >= 2 && compact.Length % 2 == 0 && compact.All(Uri.IsHexDigit))
                needle = Convert.FromHexString(compact);
            else needle = Encoding.UTF8.GetBytes(query);
            if (needle.Length == 0) return null;
            return previous ? FindBytes(needle, from, true, false, token) ?? FindBytes(needle, from, true, true, token)
                : FindBytes(needle, from, false, false, token) ?? FindBytes(needle, from, false, true, token);
        }

        private Hit? FindText(string needle, TextPosition from, bool previous, bool wrap, CancellationToken token)
        {
            Hit? answer = null;
            string carry = "";
            long lastRow = -1;
            long first = !previous && !wrap ? from.Row : 0;
            long last = previous != wrap ? from.Row : long.MaxValue;
            Visit(first, last, token, (part, row, column) =>
            {
                if (row != lastRow) { carry = ""; lastRow = row; }
                string window = carry.Length == 0 ? part.ToString() : string.Concat(carry.AsSpan(), part);
                long offset = column - carry.Length;
                int searchAt = 0;
                while (searchAt < window.Length)
                {
                    int found = window.IndexOf(needle, searchAt, StringComparison.OrdinalIgnoreCase);
                    if (found < 0) break;
                    var location = new TextPosition(row, offset + found);
                    bool accept = wrap ? previous || location.Before(from) : previous == location.Before(from);
                    if (accept)
                    {
                        answer = new Hit(location, needle.Length);
                        if (!previous) return true;
                    }
                    searchAt = found + 1;
                }
                carry = window[^Math.Min(needle.Length - 1, window.Length)..];
                return false;
            });
            return answer;
        }

        private Hit? FindBytes(byte[] needle, TextPosition from, bool previous, bool wrap, CancellationToken token)
        {
            long boundary = Math.Min(Length, from.Row * 16 + from.Column);
            long start = !previous && !wrap ? boundary : 0;
            long stop = previous != wrap ? Math.Min(Length, boundary + needle.Length - 1) : Length;
            using var stream = OpenRead(path);
            stream.Position = start;
            const int capacity = 128 * 1024;
            byte[] buffer = ArrayPool<byte>.Shared.Rent(capacity + needle.Length);
            Hit? result = null;
            int carry = 0;
            try
            {
                while (stream.Position < stop)
                {
                    token.ThrowIfCancellationRequested();
                    long origin = stream.Position - carry;
                    int count = (int)Math.Min(capacity, stop - stream.Position);
                    stream.ReadExactly(buffer.AsSpan(carry, count));
                    int length = carry + count, search = 0;
                    while (search <= length - needle.Length)
                    {
                        int hit = buffer.AsSpan(search, length - search).IndexOf(needle);
                        if (hit < 0) break;
                        long address = origin + search + hit;
                        bool accept = wrap ? previous || address < boundary : previous == (address < boundary);
                        if (accept)
                        {
                            result = new Hit(new TextPosition(address / 16, address % 16), needle.Length);
                            if (!previous) return result;
                        }
                        search += hit + 1;
                    }
                    carry = Math.Min(needle.Length - 1, length);
                    buffer.AsSpan(length - carry, carry).CopyTo(buffer);
                }
                return result;
            }
            finally { ArrayPool<byte>.Shared.Return(buffer); }
        }

        private static FileStream OpenRead(string path) => new(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 64 * 1024, FileOptions.SequentialScan);

        private sealed class SnapshotStream(FileStream source, long limit) : Stream
        {
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => limit;
            public override long Position { get => source.Position; set => throw new NotSupportedException(); }
            public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
            public override int Read(Span<byte> buffer) => source.Read(buffer[..(int)Math.Clamp(limit - source.Position, 0, buffer.Length)]);
            public override void Flush() => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }

    private sealed class TextSurface : FrameworkElement, IScrollInfo
    {
        private readonly Typeface mono = new(new FontFamily("Cascadia Mono, Consolas, Microsoft YaHei UI"),
            FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        private readonly DispatcherTimer wheel = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(15) };
        private readonly Dictionary<int, FormattedText> formatted = [];
        private string[] data = [];
        private long dataRow, dataColumn, rows = 1, columns = 120;
        private long selectStart = -1, selectEnd = -1;
        private double fontSize = 14, inset, vertical, horizontal;
        private double wheelTarget;
        private Size viewport;
        private Brush? previousInk;
        private double previousScale;
        private bool hex;
        private Hit? currentMatch;

        internal event Action? WindowChanged;
        internal event Action? CopyRequested;
        internal long FirstRow => Math.Clamp((long)Math.Floor(Math.Max(0, vertical - inset) / RowHeight), 0, rows - 1);
        private double RowHeight => Math.Max(20, fontSize * 1.48);
        private double CharacterWidth => fontSize * .61;
        private double Gutter => Math.Max(hex ? 95 : 55, (rows.ToString(CultureInfo.InvariantCulture).Length + 2) * CharacterWidth + 18);

        internal (long First, long Last)? Selection => selectStart < 0 || selectEnd < 0 ? null
            : (Math.Min(selectStart, selectEnd), Math.Max(selectStart, selectEnd));

        internal TextSurface()
        {
            Focusable = true;
            ClipToBounds = true;
            wheel.Tick += (_, _) =>
            {
                wheelTarget = Math.Clamp(wheelTarget, 0, Math.Max(0, ExtentHeight - ViewportHeight));
                double remaining = wheelTarget - vertical;
                if (Math.Abs(remaining) < .75)
                {
                    wheel.Stop();
                    SetVerticalOffset(wheelTarget);
                }
                else SetVerticalOffset(vertical + remaining * .28);
            };
            Unloaded += (_, _) => wheel.Stop();
        }

        internal void Reset()
        {
            wheel.Stop();
            data = [];
            formatted.Clear();
            selectStart = selectEnd = -1;
            currentMatch = null;
            vertical = horizontal = 0;
            rows = 1;
            columns = 120;
            Commit();
        }

        internal void SetExtent(long maxRows, long maxColumns, bool binary)
        {
            if (rows == maxRows && columns == maxColumns && hex == binary) return;
            rows = Math.Max(1, maxRows);
            columns = maxColumns;
            hex = binary;
            Clamp();
            Commit();
        }

        internal void SetInset(double dpi)
        {
            if (Math.Abs(dpi - inset) < .25) return;
            double change = dpi - inset;
            inset = dpi;
            if (vertical > 1) vertical += change;
            Clamp();
            Commit();
        }

        internal void Zoom(int change)
        {
            wheel.Stop();
            double old = RowHeight;
            fontSize = Math.Clamp(fontSize + change, 10, 32);
            vertical = vertical <= inset ? vertical : inset + (vertical - inset) * RowHeight / old;
            formatted.Clear();
            Clamp();
            Commit();
        }

        internal void Mark(Hit? hit)
        {
            currentMatch = hit;
            InvalidateVisual();
        }

        internal void Go(long row, long column)
        {
            wheel.Stop();
            SetVerticalOffset(row <= 0 ? 0 : inset + row * RowHeight - .22 * viewport.Height);
            if (column == 0) SetHorizontalOffset(0);
            else if (column < horizontal / CharacterWidth + 3 || column > (horizontal + viewport.Width - Gutter) / CharacterWidth - 8)
                SetHorizontalOffset(Math.Max(0, (column - 8) * CharacterWidth));
        }

        internal (long Row, int Rows, long Column, int Columns) Request()
        {
            long first = Math.Max(0, FirstRow / 32 * 32 - 24);
            long left = Math.Max(0, (long)(horizontal / CharacterWidth) / 96 * 96 - 24);
            int height = Math.Clamp((int)(viewport.Height / RowHeight) + 115, 115, 260);
            int width = Math.Clamp((int)(viewport.Width / CharacterWidth) + 252, 252, 1400);
            return (first, height, left, width);
        }

        internal bool Has((long Row, int Rows, long Column, int Columns) request)
            => data.Length > 0 && dataRow == request.Row && dataColumn == request.Column && measuredColumns == request.Columns;

        internal bool NeedsMore(long maximum, (long Row, int Rows, long Column, int Columns) request)
            => data.Length < Math.Min(request.Rows, maximum - request.Row);

        private int measuredColumns;
        internal void Present(long row, long column, string[] slice, int width)
        {
            dataRow = row;
            dataColumn = column;
            data = slice;
            measuredColumns = width;
            formatted.Clear();
            InvalidateVisual();
        }

        protected override Size MeasureOverride(Size availableSize)
            => new(double.IsFinite(availableSize.Width) ? availableSize.Width : 0,
                   double.IsFinite(availableSize.Height) ? availableSize.Height : 0);

        protected override Size ArrangeOverride(Size finalSize)
        {
            if (viewport == finalSize) return finalSize;
            viewport = finalSize;
            Clamp();
            Commit();
            return finalSize;
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            if (ActualWidth <= 0 || ActualHeight <= 0) return;
            Brush canvas = TryFindResource("Panel") as Brush ?? Brushes.White;
            Brush gutter = TryFindResource("Canvas") as Brush ?? Brushes.WhiteSmoke;
            Brush ink = TryFindResource("Ink") as Brush ?? Brushes.Black;
            Brush muted = TryFindResource("Muted") as Brush ?? Brushes.DimGray;
            Brush line = TryFindResource("Line") as Brush ?? Brushes.LightGray;
            Brush selection = TryFindResource("Selection") as Brush ?? Brushes.LightBlue;
            Brush accent = TryFindResource("Accent") as Brush ?? Brushes.DodgerBlue;
            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            double gutterWidth = Gutter;
            dc.DrawRectangle(canvas, null, new Rect(RenderSize));
            dc.DrawRectangle(gutter, null, new Rect(0, 0, Math.Min(gutterWidth, ActualWidth), ActualHeight));
            if (ActualWidth <= gutterWidth) return;
            dc.DrawLine(new Pen(line, 1), new Point(gutterWidth - .5, 0), new Point(gutterWidth - .5, ActualHeight));

            if (!ReferenceEquals(previousInk, ink) || previousScale != dpi)
            {
                formatted.Clear();
                previousInk = ink;
                previousScale = dpi;
            }
            long last = Math.Min(rows, FirstRow + (int)(ActualHeight / RowHeight) + 2);
            double textLeft = gutterWidth + 10;
            double dataX = textLeft + dataColumn * CharacterWidth - horizontal;
            for (long row = FirstRow; row < last; row++)
            {
                double y = inset + row * RowHeight - vertical;
                if (y >= ActualHeight) break;
                if (Selection is { } selected && row >= selected.First && row <= selected.Last)
                    dc.DrawRectangle(selection, null, new Rect(gutterWidth, y, ActualWidth - gutterWidth, RowHeight));
                string number = hex ? (row * 16).ToString("X10", CultureInfo.InvariantCulture) : (row + 1).ToString(CultureInfo.InvariantCulture);
                var rowNumber = Describe(number, muted, dpi, .87);
                dc.DrawText(rowNumber, new Point(Math.Max(4, gutterWidth - rowNumber.Width - 10), y + (RowHeight - rowNumber.Height) / 2));
            }

            dc.PushClip(new RectangleGeometry(new Rect(textLeft, 0, Math.Max(0, ActualWidth - textLeft), ActualHeight)));
            for (long row = FirstRow; row < last; row++)
            {
                long offset = row - dataRow;
                if (offset < 0 || offset >= data.Length) continue;
                double y = inset + row * RowHeight - vertical;
                if (y >= ActualHeight) break;
                string text = data[(int)offset].Replace('\t', ' ');
                if (text.Length == 0) continue;
                if (!formatted.TryGetValue((int)offset, out var glyphs))
                    formatted[(int)offset] = glyphs = Describe(text, ink, dpi, 1);
                var point = new Point(dataX, y + (RowHeight - glyphs.Height) / 2);
                if (MatchOn(row) is { } marker)
                {
                    int start = (int)Math.Clamp(marker.Start - dataColumn, 0, text.Length);
                    int end = (int)Math.Clamp(marker.Start + marker.Length - dataColumn, start, text.Length);
                    if (end > start && glyphs.BuildHighlightGeometry(point, start, end - start) is { } highlight)
                    {
                        dc.DrawGeometry(selection, null, highlight);
                        Rect bounds = highlight.Bounds;
                        dc.DrawLine(new Pen(accent, 1.5), new Point(bounds.Left, bounds.Bottom),
                            new Point(bounds.Right, bounds.Bottom));
                    }
                }
                dc.DrawText(glyphs, point);
            }
            dc.Pop();
        }

        private (long Start, int Length)? MatchOn(long row)
        {
            if (currentMatch is not { } hit) return null;
            if (!hex) return row == hit.Start.Row ? (hit.Start.Column, hit.Length) : null;
            long first = hit.Start.Row * 16 + hit.Start.Column;
            long begin = Math.Max(first, row * 16), end = Math.Min(first + hit.Length, (row + 1) * 16);
            return end > begin ? ((begin % 16) * 3, (int)((end - begin) * 3 - 1)) : null;
        }

        private FormattedText Describe(string text, Brush brush, double dpi, double size) => new(
            text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, mono, fontSize * size, brush, dpi);

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            var point = e.GetPosition(this);
            Focus();
            wheel.Stop();
            long row = Math.Clamp((long)Math.Floor(Math.Max(0, point.Y + vertical - inset) / RowHeight), 0, rows - 1);
            if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) || selectStart < 0) selectStart = row;
            selectEnd = row;
            CaptureMouse();
            InvalidateVisual();
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed) return;
            double y = e.GetPosition(this).Y;
            if (y < 0) LineUp();
            else if (y > ActualHeight) LineDown();
            selectEnd = Math.Clamp((long)Math.Floor(Math.Max(0, y + vertical - inset) / RowHeight), 0, rows - 1);
            InvalidateVisual();
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            if (IsMouseCaptured) ReleaseMouseCapture();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            wheel.Stop();
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && e.Key == Key.C)
            {
                CopyRequested?.Invoke();
                e.Handled = true;
                return;
            }
            switch (e.Key)
            {
                case Key.Up: LineUp(); break;
                case Key.Down: LineDown(); break;
                case Key.Left: LineLeft(); break;
                case Key.Right: LineRight(); break;
                case Key.PageUp: PageUp(); break;
                case Key.PageDown: PageDown(); break;
                case Key.Home: SetHorizontalOffset(0); break;
                case Key.End: SetHorizontalOffset(ExtentWidth); break;
                default: base.OnKeyDown(e); return;
            }
            e.Handled = true;
        }

        internal void Wheel(int delta)
        {
            int lines = SystemParameters.WheelScrollLines;
            double amount = delta / 120d * (lines < 0 ? ViewportHeight * .88 : Math.Min(24, lines) * RowHeight);
            if (!Theme.Motion) { SetVerticalOffset(vertical - amount); return; }
            if (!wheel.IsEnabled) wheelTarget = vertical;
            wheelTarget = Math.Clamp(wheelTarget - amount, 0, Math.Max(0, ExtentHeight - ViewportHeight));
            wheel.Start();
        }

        internal void StopWheel() => wheel.Stop();

        private void Clamp()
        {
            vertical = Math.Clamp(vertical, 0, Math.Max(0, ExtentHeight - ViewportHeight));
            horizontal = Math.Clamp(horizontal, 0, Math.Max(0, ExtentWidth - ViewportWidth));
        }

        private void Commit()
        {
            ScrollOwner?.InvalidateScrollInfo();
            InvalidateVisual();
            WindowChanged?.Invoke();
        }

        public bool CanHorizontallyScroll { get; set; }
        public bool CanVerticallyScroll { get; set; }
        public double ExtentWidth => Math.Max(viewport.Width, Gutter + 24 + columns * CharacterWidth);
        public double ExtentHeight => inset + rows * RowHeight;
        public double ViewportWidth => viewport.Width;
        public double ViewportHeight => viewport.Height;
        public double HorizontalOffset => horizontal;
        public double VerticalOffset => vertical;
        public ScrollViewer? ScrollOwner { get; set; }
        public void LineUp() => SetVerticalOffset(vertical - RowHeight);
        public void LineDown() => SetVerticalOffset(vertical + RowHeight);
        public void LineLeft() => SetHorizontalOffset(horizontal - CharacterWidth * 5);
        public void LineRight() => SetHorizontalOffset(horizontal + CharacterWidth * 5);
        public void MouseWheelUp() => Wheel(120);
        public void MouseWheelDown() => Wheel(-120);
        public void MouseWheelLeft() => SetHorizontalOffset(horizontal - CharacterWidth * 14);
        public void MouseWheelRight() => SetHorizontalOffset(horizontal + CharacterWidth * 14);
        public void PageUp() => SetVerticalOffset(vertical - Math.Max(RowHeight, ViewportHeight - RowHeight));
        public void PageDown() => SetVerticalOffset(vertical + Math.Max(RowHeight, ViewportHeight - RowHeight));
        public void PageLeft() => SetHorizontalOffset(horizontal - Math.Max(CharacterWidth, ViewportWidth - Gutter));
        public void PageRight() => SetHorizontalOffset(horizontal + Math.Max(CharacterWidth, ViewportWidth - Gutter));
        public void SetHorizontalOffset(double offset)
        {
            double value = double.IsNaN(offset) ? 0 : Math.Clamp(offset, 0, Math.Max(0, ExtentWidth - ViewportWidth));
            if (Math.Abs(value - horizontal) < .05) return;
            horizontal = value;
            Commit();
        }
        public void SetVerticalOffset(double offset)
        {
            double value = double.IsNaN(offset) ? 0 : Math.Clamp(offset, 0, Math.Max(0, ExtentHeight - ViewportHeight));
            if (Math.Abs(value - vertical) < .05) return;
            vertical = value;
            Commit();
        }
        public Rect MakeVisible(Visual visual, Rect rectangle) => rectangle;
    }
}
