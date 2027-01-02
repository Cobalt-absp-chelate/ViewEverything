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
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace ViewEverything.Native;

public sealed partial class ImageView : UserControl, IDocumentView
{
    private readonly string path;
    private readonly bool preview;
    private readonly Border imageSurface = new();
    private readonly DispatcherTimer playback = new(DispatcherPriority.Background);
    private readonly CancellationTokenSource lifetime = new();
    private readonly TextBlock status = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock dimensions = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
    private readonly StackPanel frameTools = new() { Orientation = Orientation.Horizontal, Visibility = Visibility.Collapsed };
    private readonly WrapPanel markup = new() { Margin = new Thickness(7, 0, 7, 4), Visibility = Visibility.Collapsed };
    private readonly List<Control> editing = [];
    private readonly Dictionary<ImageTool, Button> toolButtons = [];
    private readonly Dictionary<int, FrameEdits> history = [];
    private readonly Button cropButton;
    private readonly Button undoButton;
    private readonly Button redoButton;
    private readonly Button playButton;
    private readonly Button prevButton;
    private readonly Button nextButton;
    private readonly Button saveButton;
    private readonly Button infoButton;
    private readonly Button markupButton;
    private readonly Button moreButton;
    private Button? adjustments;
    private Button? actualSize;
    private bool condensed;
    private double availableCommandsWidth;
    internal void FitCommands(double width)
    {
        if (preview || width <= 0) return;
        availableCommandsWidth=width;
        double space = width - (frameTools.Visibility == Visibility.Visible ? 108 : 0);
        bool compact = space < 617;
        if (compact != condensed)
        {
            condensed = compact;
            foreach (var button in new[] { markupButton, saveButton })
            {
                if (button.Content is StackPanel group && group.Children.Count > 1)
                    group.Children[1].Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
                button.Padding = compact ? new Thickness(0) : new Thickness(8,3,8,3);
                button.Width = compact ? 32 : double.NaN;
            }
        }
        infoButton.Visibility = space < 552 ? Visibility.Collapsed : Visibility.Visible;
        if (actualSize != null) actualSize.Visibility = space < 514 ? Visibility.Collapsed : Visibility.Visible;
        if (adjustments != null) adjustments.Visibility = space < 476 ? Visibility.Collapsed : Visibility.Visible;
        undoButton.Visibility = redoButton.Visibility = space < 440 ? Visibility.Collapsed : Visibility.Visible;
    }
    private ImageRaster.Loaded? document;
    private bool disposed;
    private bool busy;
    private bool started;
    private bool renderLimited;
    private int frame;
    private BitmapSource? materialized;
    private EditState? materializedState;
    private Point[][]? signature;

    private readonly string detectedExtension;

    public ImageView(string path, bool preview, string detectedExtension)
    {
        this.path = path;
        this.detectedExtension = detectedExtension;
        this.preview = preview;
        Focusable = false;
        BuildContextMenu();
        singleCanvas.AllowEditing = !preview;
        singleCanvas.InsetChanged += SetImageInset;
        BindCanvas(singleCanvas);
        SetupTiff();
        playback.Tick += (_, _) => AdvanceFrame();
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible)
                StopPlayback();
            else if (preview && document?.Animated == true)
                StartPlayback();
        };
        PreviewKeyDown += OnEditorKeyDown;

        var root = new DockPanel { LastChildFill = true };
        root.SetResourceReference(BackgroundProperty, "Canvas");
        var tools = commandStack;
        tools.SetResourceReference(Panel.BackgroundProperty, "Panel");
        DockPanel.SetDock(tools, Dock.Top);
        root.Children.Add(tools);
        var view = new WrapPanel { Margin = new Thickness(7, 4, 7, 4) };
        view.Children.Add(Group(
            Icon("\uE71F", "缩小", () => StepImageZoom(-1), tooltip: "缩小　Ctrl+−"),
            Icon("\uE8A3", "放大", () => StepImageZoom(1), tooltip: "放大　Ctrl++"),
            Icon("\uE9A6", "适应窗口", FitImage, tooltip: "适应窗口　Ctrl+0"),
            actualSize = Command("实际像素", ActualImagePixels, "1:1", "实际像素　Ctrl+1")));
        prevButton = Icon("\uE76B", "上一帧", () => SetFrame(frame - 1));
        nextButton = Icon("\uE76C", "下一帧", () => SetFrame(frame + 1));
        playButton = Icon("\uE768", "播放动画", TogglePlayback);
        frameTools.Children.Add(prevButton);
        frameTools.Children.Add(nextButton);
        frameTools.Children.Add(playButton);
        view.Children.Add(frameTools);
        tools.Children.Add(view);
        tools.PreviewKeyDown += (_, args) =>
        {
            if (tools.Parent != root)
                OnEditorKeyDown(tools, args);
        };

        undoButton = Icon("\uE7A7", "撤销", Undo, tooltip: "撤销　Ctrl+Z");
        redoButton = Icon("\uE7A6", "重做", Redo, tooltip: "重做　Ctrl+Y");
        cropButton = Icon("\uE7A8", "裁剪选区", CropSelection, tooltip: "裁剪选区　Enter");
        saveButton = Icon("\uE792", "导出图片", async () => await SaveAsAsync(), "导出", "导出　Ctrl+S");
        infoButton = Icon("\uE946", "图片信息", ShowInfo);
        markupButton = Icon("\uED63", "显示标注工具", ToggleMarkup, "标注");
        moreButton = Icon("\uE712", "更多图片操作", ShowMore);
        if (!preview)
        {
            var rotate = Icon("\uE7AD", "向右旋转", () => Transform(new RotateTransform(90)));
            var select = Icon("\uEF20", "创建裁剪选区", () => StartTool(ImageTool.Select, "拖动框选后按 Enter 裁剪。"));
            var adjust = adjustments = Icon("\uE9E9", "调整色彩", AdjustImage);
            view.Children.Add(Divider());
            view.Children.Add(Group(undoButton, redoButton, rotate, select, cropButton, adjust));
            view.Children.Add(Divider());
            view.Children.Add(Group(markupButton, saveButton, infoButton, moreButton));
            editing.AddRange([undoButton, redoButton, rotate, select, cropButton, adjust, markupButton, saveButton, moreButton]);
            AddTool(markup, ImageTool.Pan, "\uE7C9", "平移", "按住 Ctrl 拖动可随时平移");
            AddTool(markup, ImageTool.Select, "\uEF20", "选区", "选择像素、移动标注或编辑裁剪区域");
            AddTool(markup, ImageTool.Rectangle, "\uE91B", "矩形");
            AddTool(markup, ImageTool.Ellipse, "\uEA3A", "椭圆");
            AddTool(markup, ImageTool.Arrow, "\uE72A", "箭头");
            AddTool(markup, ImageTool.Ink, "\uED63", "画笔");
            AddTool(markup, ImageTool.Text, "\uE8D2", "文字");
            AddTool(markup, ImageTool.Signature, "\uE70D", "签名");
            AddTool(markup, ImageTool.Redact, "\uE8FB", "遮盖", "以不透明像素覆盖选定范围");
            AddTool(markup, ImageTool.Alpha, "\uF158", "即时 Alpha", "点击相近颜色的区域以移除背景");
            var removal = Icon("\uE74D", "移除背景", RemoveBackground, "去背景");
            editing.Add(removal);
            markup.Children.Add(removal);
            markup.Children.Add(Divider());
            var colors = Choice("标注颜色", ["红色", "蓝色", "绿色", "黄色", "黑色", "白色"], 0);
            Color[] palette = [Colors.Crimson, Color.FromRgb(32, 103, 221), Colors.SeaGreen, Colors.Gold, Colors.Black, Colors.White];
            colors.SelectionChanged += (_, _) =>
            {
                if (colors.SelectedIndex >= 0)
                {
                    singleCanvas.MarkColor = palette[colors.SelectedIndex];
                    foreach (var page in tiffPages.RealizedContent.OfType<ImageCanvas>())
                        page.MarkColor = singleCanvas.MarkColor;
                }
            };
            var widths = Choice("线条粗细", ["细线", "中线", "粗线"], 1);
            widths.SelectionChanged += (_, _) =>
            {
                singleCanvas.MarkWidth = widths.SelectedIndex switch { 0 => 1.5, 2 => 7, _ => 3 };
                foreach (var page in tiffPages.RealizedContent.OfType<ImageCanvas>())
                    page.MarkWidth = singleCanvas.MarkWidth / Math.Min(1, tiffScale);
            };
            editing.Add(colors);
            editing.Add(widths);
            markup.Children.Add(colors);
            markup.Children.Add(widths);
            tools.Children.Add(markup);
            UpdateToolButtons();
        }
        else
        {
            view.Children.Add(Divider());
            view.Children.Add(infoButton);
        }

        dimensions.SetResourceReference(ForegroundProperty, "Muted");
        DockPanel.SetDock(dimensions, Dock.Right);
        var foot = new DockPanel();
        foot.Children.Add(dimensions);
        foot.Children.Add(status);
        var bar = new Border
        {
            Padding = new Thickness(11, 4, 11, 4),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = foot
        };
        bar.SetResourceReference(BorderBrushProperty, "Line");
        status.SetResourceReference(ForegroundProperty, "Muted");
        DockPanel.SetDock(bar, Dock.Bottom);
        root.Children.Add(bar);
        imageSurface.Child = singleCanvas;
        imageSurface.SetResourceReference(BackgroundProperty, "Canvas");
        imageSurface.SetResourceReference(BorderBrushProperty, "Line");
        root.Children.Add(imageSurface);
        Content = root;
        Status("正在读取图片…");
        UpdateCommands();
        Loaded += (_, _) =>
        {
            if (!started && !disposed)
            {
                started = true;
                _ = LoadAsync();
            }
        };
    }

    internal long CacheBytes=>document?.Pictures.Sum(p=>(long)(p.Fit??p.Bitmap).PixelWidth*(p.Fit??p.Bitmap).PixelHeight*4)??0;
    public bool IsDirty => history.Values.Any(edits => !ReferenceEquals(edits.Current, edits.Saved));
    public event EventHandler? DirtyChanged;

    private FrameEdits? Edits => history.TryGetValue(frame, out var value) ? value : null;
    private EditState? Current => Edits?.Current;
    private bool Ready => document is not null && Current is not null && !disposed;
    private bool CanEdit => Ready && !preview && !busy;

    private async Task LoadAsync()
    {
        try
        {
            CancellationToken cancellation = lifetime.Token;
            var loaded = await ImageRaster.ReadAsync(path, detectedExtension, cancellation);
            if (disposed)
                return;
            document = loaded;
            renderLimited = loaded.Limited;
            string extension = detectedExtension;
            tiffMode = loaded.Pictures.Count > 1 && extension is ".tif" or ".tiff";
            if (tiffMode)
            {
                imageSurface.Child = tiffScroll;
                EnsureFrame(0);
                FitImage();
                FocusTiff();
                ReportSize();
            }
            else
                SetFrame(0);
            afterLoad?.Invoke(); afterLoad=null;
            Status(loaded.Limited ? "图片帧数或总尺寸过大，已载入部分帧。" : "");
            if (preview && loaded.Animated)
                StartPlayback();
        }
        catch (OperationCanceledException) when (disposed)
        {
        }
        catch (Exception error)
        {
            Debug.WriteLine(error);
            if (!disposed)
                Status($"无法读取图片。{(error is InvalidDataException ? error.Message : "")}");
        }
        finally
        {
            if (!disposed)
                UpdateCommands();
        }
    }

    private void SetFrame(int index)
    {
        if (document is null || index < 0 || index >= document.Pictures.Count || busy)
            return;
        frame = index;
        EnsureFrame(frame);
        Display(reset: true);
    }

    private void TogglePlayback()
    {
        if (playback.IsEnabled)
            StopPlayback();
        else
            StartPlayback();
    }

    private void StartPlayback()
    {
        if (document?.Animated != true || busy || !IsVisible || disposed)
            return;
        canvas.ClearSelection();
        canvas.AllowEditing = false;
        playback.Interval = document.Pictures[frame].Delay;
        playback.Start();
        UpdateCommands();
    }

    private void StopPlayback()
    {
        bool wasPlaying = playback.IsEnabled;
        playback.Stop();
        canvas.AllowEditing = !preview && !busy;
        if (wasPlaying)
            SetFrame(frame);
        UpdateCommands();
    }

    private void AdvanceFrame()
    {
        if (document is null || disposed)
            return;
        frame = (frame + 1) % document.Pictures.Count;
        if (history.TryGetValue(frame, out var edits))
            canvas.Update(edits.Current.Bitmap, edits.Current.Marks, false);
        else
            canvas.Update(document.Pictures[frame].Bitmap, Array.Empty<ImageMark>(), false);
        playback.Interval = document.Pictures[frame].Delay;
        UpdateCommands();
    }

    private void Display(bool reset)
    {
        materialized = null;
        materializedState = null;
        if (tiffMode)
            DisplayTiff(reset);
        else if (Current is { } state)
            canvas.Update(state.Bitmap, state.Marks, reset,
                document?.Pictures[frame] is {} original && ReferenceEquals(state.Bitmap,original.Bitmap) ? original.Fit : null);
        if (!tiffMode)
            ReportSize();
        UpdateCommands();
    }

    private void Change(EditState next, bool reset = false)
    {
        if (!CanEdit || playback.IsEnabled || Edits is not { } edits)
            return;
        bool dirty = IsDirty;
        edits.Commit(next);
        Display(reset);
        if (dirty != IsDirty)
            DirtyChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Undo()
    {
        if (CanEdit && Edits is { CanUndo: true } edits)
        {
            bool dirty = IsDirty;
            var previous = edits.Current;
            edits.Undo();
            Display(reset: !SameSize(previous, edits.Current));
            if (dirty != IsDirty)
                DirtyChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void Redo()
    {
        if (CanEdit && Edits is { CanRedo: true } edits)
        {
            bool dirty = IsDirty;
            var previous = edits.Current;
            edits.Redo();
            Display(reset: !SameSize(previous, edits.Current));
            if (dirty != IsDirty)
                DirtyChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private static bool SameSize(EditState left, EditState right) =>
        left.Bitmap.PixelWidth == right.Bitmap.PixelWidth && left.Bitmap.PixelHeight == right.Bitmap.PixelHeight;

    private BitmapSource Flatten(EditState state)
    {
        if (state.Marks.Count == 0)
            return state.Bitmap;
        if (ReferenceEquals(state, materializedState) && materialized is not null)
            return materialized;
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawImage(state.Bitmap, new Rect(0, 0, state.Bitmap.PixelWidth, state.Bitmap.PixelHeight));
            foreach (var mark in state.Marks)
                mark.Draw(context, 1);
        }
        materialized = ImageRaster.Render(visual, state.Bitmap.PixelWidth, state.Bitmap.PixelHeight);
        materializedState = state;
        return materialized;
    }

    private void AddMark(ImageMark mark)
    {
        if (Current is not { } state)
            return;
        if (mark.Tool == ImageTool.Redact)
        {
            var blackedOut = state with { Marks = [.. state.Marks, mark] };
            var raster = ImageRaster.Copy(Flatten(blackedOut), PixelFormats.Bgra32, state.Bitmap.DpiX, state.Bitmap.DpiY);
            Change(new EditState(raster, []));
            return;
        }
        Change(state with { Marks = [.. state.Marks, mark] });
    }

    private void ChangeMark(int index, ImageMark? mark)
    {
        if (Current is not { } state || index < 0 || index >= state.Marks.Count)
            return;
        var marks = state.Marks.ToList();
        if (mark is null)
            marks.RemoveAt(index);
        else
            marks[index] = mark;
        Change(state with { Marks = marks });
    }

    private void Transform(Transform transformation)
    {
        if (CanEdit && Current is { } state)
        {
            var image = ImageRaster.Transform(Flatten(state), transformation);
            Change(new EditState(image, []), reset: !SameSize(state, new EditState(image, [])));
        }
    }

    private void CropSelection()
    {
        if (!CanEdit || Current is not { } state || canvas.Selection.IsEmpty)
            return;
        var cropped = ImageRaster.Crop(Flatten(state), canvas.Selection);
        Change(new EditState(cropped, []), reset: true);
    }

    private void CopySelection()
    {
        if (!Ready || Current is not { } state)
            return;
        try
        {
            var image = Flatten(state);
            Clipboard.SetImage(canvas.Selection.IsEmpty ? image : ImageRaster.Crop(image, canvas.Selection));
            Status(canvas.Selection.IsEmpty ? "已复制图片。" : "已复制选区。");
        }
        catch (Exception error)
        {
            Debug.WriteLine(error);
            Status("无法访问剪贴板。");
        }
    }

    public Task<bool> SaveAsAsync() => SaveImageAsync(false);

    private async Task<bool> SaveImageAsync(bool currentPageOnly)
    {
        if (!CanEdit || Edits is not { } edits || playback.IsEnabled)
            return false;
        var state = edits.Current;
        var formats = ImageRaster.ExportFormats;
        string extension = detectedExtension;
        string canonical = currentPageOnly ? ".png" : extension switch { ".tif" => ".tiff", ".jpeg" or ".jfif" => ".jpg", _ => extension };
        int index = Array.FindIndex(formats, format => format.Extension == canonical);
        bool multipage = document?.Pictures.Count > 1;
        var dialog = new SaveFileDialog
        {
            Title = tiffMode ? currentPageOnly ? "导出当前页" : "导出 TIFF 或当前页" : multipage ? "导出当前帧" : "导出图片",
            FileName = Path.GetFileNameWithoutExtension(path) + (tiffMode && !currentPageOnly ? " - 副本" :
                multipage ? $"-{frame + 1}" : ""),
            InitialDirectory = Path.GetDirectoryName(path),
            OverwritePrompt = true,
            AddExtension = true,
            FilterIndex = index < 0 ? 1 : index + 1,
            Filter = string.Join("|", formats.Select(format => $"{format.Name}|*{format.Extension}"))
        };
        SetBusy(true);
        try
        {
            if (dialog.ShowDialog(Window.GetWindow(this)) != true)
                return false;
            var file = dialog.FileName;
            if (multipage &&
                string.Equals(Path.GetFullPath(path), Path.GetFullPath(file), StringComparison.OrdinalIgnoreCase))
            {
                Status("请使用其他文件名导出。");
                return false;
            }
            var resultExtension = Path.GetExtension(file).ToLowerInvariant();
            if (!formats.Any(format => format.Extension == resultExtension) && resultExtension is not (".jpeg" or ".tif"))
            {
                Status("请选择受支持的图片扩展名。");
                return false;
            }
            bool overwrite = File.Exists(file);
            bool wholeTiff = tiffMode && !currentPageOnly && resultExtension is ".tif" or ".tiff";
            if (wholeTiff)
            {
                if (renderLimited)
                {
                    Status("部分页面未载入。请使用“导出当前页”。");
                    return false;
                }
                var pages = Enumerable.Range(0, document!.Pictures.Count).Select(i => Flatten(StateAt(i))).ToArray();
                await Task.Run(() => ImageRaster.ExportTiff(pages, file, overwrite));
            }
            else
            {
                var source = Flatten(state);
                await Task.Run(() => ImageRaster.Export(source, file, resultExtension, overwrite));
            }
            if (disposed)
                return true;
            bool dirty = IsDirty;
            if (wholeTiff)
            {
                foreach (var historyEntry in history.Values)
                    historyEntry.Saved = historyEntry.Current;
            }
            else
                edits.Saved = state;
            if (dirty != IsDirty)
                DirtyChanged?.Invoke(this, EventArgs.Empty);
            Status($"已导出 {Path.GetFileName(file)}");
            return true;
        }
        catch (Exception error)
        {
            Debug.WriteLine(error);
            if (!disposed)
                Status("无法导出图片。");
            return false;
        }
        finally
        {
            if (!disposed)
                SetBusy(false);
        }
    }

    private void Print()
    {
        if (!CanEdit || Current is not { } state)
            return;
        try
        {
            var dialog = new PrintDialog();
            if (dialog.ShowDialog() != true)
                return;
            var source = Flatten(state);
            double width = dialog.PrintableAreaWidth;
            double height = dialog.PrintableAreaHeight;
            double margin = Math.Min(24, Math.Min(width, height) / 4);
            double scale = Math.Min((width - 2 * margin) / source.PixelWidth, (height - 2 * margin) / source.PixelHeight);
            double w = source.PixelWidth * scale;
            double h = source.PixelHeight * scale;
            var page = new DrawingVisual();
            using (var drawing = page.RenderOpen())
            {
                drawing.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));
                drawing.DrawImage(source, new Rect((width - w) / 2, (height - h) / 2, w, h));
            }
            dialog.PrintVisual(page, Path.GetFileName(path));
        }
        catch (Exception error)
        {
            Debug.WriteLine(error);
            Status("无法打印图片。");
        }
    }

    private void AddTool(Panel panel, ImageTool tool, string glyph, string name, string? tooltip = null)
    {
        var button = Icon(glyph, name, () => StartTool(tool, tool switch
        {
            ImageTool.Signature => signature is null ? "点击图片上的位置创建并放置签名。" : "点击图片上的位置放置签名。",
            ImageTool.Redact => "拖动以覆盖区域。导出的图片中只保留遮盖后的像素。",
            ImageTool.Alpha => "点击要透明化的颜色。按住 Shift 点击以选中整张图内的相近颜色。",
            _ => ""
        }), tooltip: tooltip);
        toolButtons.Add(tool, button);
        editing.Add(button);
        panel.Children.Add(button);
    }

    private void StartTool(ImageTool tool, string text)
    {
        singleCanvas.Tool = tool;
        foreach (var page in tiffPages.RealizedContent.OfType<ImageCanvas>())
            page.Tool = tool;
        UpdateToolButtons();
        Status(text);
        canvas.Focus();
    }

    private void ToggleMarkup()
    {
        bool opening = markup.Visibility == Visibility.Collapsed;
        markup.Visibility = opening ? Visibility.Visible : Visibility.Collapsed;
        if (opening)
            markupButton.SetResourceReference(Control.BackgroundProperty, "Hover");
        else
        {
            markupButton.ClearValue(Control.BackgroundProperty);
            StartTool(ImageTool.Pan, "");
        }
        if (tiffMode)
            HighlightTiffPage();
        markupButton.ToolTip = opening ? "隐藏标注工具" : "显示标注工具";
    }

    private void UpdateToolButtons()
    {
        foreach (var pair in toolButtons)
        {
            if (singleCanvas.Tool == pair.Key)
            {
                pair.Value.SetResourceReference(Control.BorderBrushProperty, "Accent");
                pair.Value.SetResourceReference(Control.ForegroundProperty, "Accent");
                pair.Value.SetResourceReference(Control.BackgroundProperty, "Hover");
            }
            else
            {
                pair.Value.ClearValue(Control.BorderBrushProperty);
                pair.Value.ClearValue(Control.ForegroundProperty);
                pair.Value.ClearValue(Control.BackgroundProperty);
            }
        }
    }

    private void UpdateCommands()
    {
        if (disposed)
            return;
        var current = document is not null ? document.Pictures[frame].Bitmap : null;
        var image = Current?.Bitmap ?? current;
        bool available = CanEdit && !playback.IsEnabled;
        foreach (var control in editing)
            control.IsEnabled = available;
        cropButton.IsEnabled = available && !canvas.Selection.IsEmpty;
        undoButton.IsEnabled = available && Edits?.CanUndo == true;
        redoButton.IsEnabled = available && Edits?.CanRedo == true;
        var framesVisible = !tiffMode && document?.Pictures.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        if(frameTools.Visibility!=framesVisible)
        {
            frameTools.Visibility=framesVisible;
            FitCommands(availableCommandsWidth);
        }
        prevButton.IsEnabled = !busy && !playback.IsEnabled && frame > 0;
        nextButton.IsEnabled = !busy && !playback.IsEnabled && frame + 1 < document?.Pictures.Count;
        playButton.Visibility = document?.Animated == true ? Visibility.Visible : Visibility.Collapsed;
        playButton.Content = Glyph(playback.IsEnabled ? "\uE769" : "\uE768");
        playButton.ToolTip = playback.IsEnabled ? "暂停动画" : "播放动画";
        AutomationProperties.SetName(playButton, playback.IsEnabled ? "暂停动画" : "播放动画");
        infoButton.IsEnabled = document is not null;
        if (image is null)
            return;
        double scale = (tiffMode ? tiffScale : canvas.Zoom) * VisualTreeHelper.GetDpi(imageSurface).DpiScaleX;
        var size = $"{image.PixelWidth:N0} × {image.PixelHeight:N0} 像素 · {scale:P0}";
        if (document?.Pictures.Count > 1)
            size += $" · {frame + 1} / {document.Pictures.Count}";
        if (!canvas.Selection.IsEmpty)
            size += $" · 选区 {Math.Round(canvas.Selection.Width):N0} × {Math.Round(canvas.Selection.Height):N0}";
        dimensions.Text = size;
    }

    private void SetBusy(bool value)
    {
        busy = value;
        singleCanvas.AllowEditing = !value && !preview && !playback.IsEnabled;
        foreach (var page in tiffPages.RealizedContent.OfType<ImageCanvas>())
            page.AllowEditing = !value && !preview;
        if (!value)
            QueueTiffRefresh();
        UpdateCommands();
    }

    private void Status(string text) => status.Text = text.Length == 0 && renderLimited ? "已载入部分图片帧。" : text;

    private void OnEditorKeyDown(object sender, KeyEventArgs e)
    {
        if (!Ready || e.OriginalSource is TextBox or ComboBox || Keyboard.FocusedElement is TextBox or ComboBox)
            return;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            switch (e.Key)
            {
                case Key.Add:
                case Key.OemPlus: StepImageZoom(1); break;
                case Key.Subtract:
                case Key.OemMinus: StepImageZoom(-1); break;
                case Key.D0: FitImage(); break;
                case Key.D1: ActualImagePixels(); break;
                case Key.A when CanEdit:
                    StartTool(ImageTool.Select, "");
                    canvas.SelectAll();
                    break;
                case Key.C: CopySelection(); break;
                case Key.Z when CanEdit:
                    if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
                        Redo();
                    else
                        Undo();
                    break;
                case Key.Y when CanEdit: Redo(); break;
                case Key.S when CanEdit: _ = SaveAsAsync(); break;
                case Key.P when CanEdit: Print(); break;
                default: return;
            }
            e.Handled = true;
        }
        else if (tiffMode && Keyboard.Modifiers == ModifierKeys.None && TiffKey(e.Key))
            e.Handled = true;
        else if (e.Key == Key.Delete && canvas.DeleteSelection())
            e.Handled = true;
        else if (e.Key == Key.Enter && cropButton.IsEnabled && ReferenceEquals(e.OriginalSource, canvas))
        {
            CropSelection();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && !canvas.Selection.IsEmpty)
        {
            canvas.ClearSelection();
            e.Handled = true;
        }
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        playback.Stop();
        StopTiffWheel();
        FinishTiffPan();
        ReleaseTiffWindow();
        singleCanvas.ReleasePixels();
        tiffPages.ClearPages();
        lifetime.Cancel();
        lifetime.Dispose();
        history.Clear();
        document = null;
        materialized = null;
        materializedState = null;
        Content = null;
    }

    private static Button Command(string name, Action execute, string? label = null, string? tooltip = null)
    {
        var button = new Button
        {
            Content = label ?? name,
            ToolTip = tooltip ?? name,
            Margin = new Thickness(2),
            MinWidth = 31,
            MinHeight = 29,
            Padding = new Thickness(8, 3, 8, 3)
        };
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => execute();
        return button;
    }

    private static TextBlock Glyph(string glyph) => new()
    {
        Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
        FontSize = 16, VerticalAlignment = VerticalAlignment.Center
    };

    private static Button Icon(string glyph, string name, Action execute, string? label = null, string? tooltip = null)
    {
        var button = Command(name, execute, label, tooltip);
        button.MinHeight = 30;
        if (label is null)
        {
            button.Content = EditorSymbols.Icon(name,glyph);
            button.Width = 32;
            button.Padding = new Thickness(0);
        }
        else
        {
            button.Content = Group(EditorSymbols.Icon(name,glyph),
                new TextBlock { Text = label, Margin = new Thickness(5, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        }
        return button;
    }

    private static StackPanel Group(params UIElement[] children)
    {
        var group = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var child in children)
            group.Children.Add(child);
        return group;
    }

    private static Border Divider()
    {
        var divider = new Border { Width = 1, Height = 17, Margin = new Thickness(5, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center };
        divider.SetResourceReference(Border.BackgroundProperty, "Line");
        return divider;
    }

    private static ComboBox Choice(string name, string[] items, int selected)
    {
        var choice = new ComboBox
        {
            ItemsSource = items,
            SelectedIndex = selected,
            ToolTip = name,
            Margin = new Thickness(3, 2, 2, 2),
            MinHeight = 29,
            MinWidth = 66
        };
        AutomationProperties.SetName(choice, name);
        return choice;
    }

    private sealed record EditState(BitmapSource Bitmap, IReadOnlyList<ImageMark> Marks);

    private sealed class FrameEdits(EditState original)
    {
        private readonly List<EditState> undo = [];
        private readonly List<EditState> redo = [];
        internal EditState Current { get; private set; } = original;
        internal EditState Saved { get; set; } = original;
        internal bool CanUndo => undo.Count > 0;
        internal bool CanRedo => redo.Count > 0;

        internal void Commit(EditState state)
        {
            undo.Add(Current);
            Current = state;
            redo.Clear();
            while (undo.Count > 40 || (undo.Count > 1 && HistoryPixels() > 45_000_000))
                undo.RemoveAt(0);
        }

        private long HistoryPixels() => undo.Select(edit => edit.Bitmap).Distinct()
            .Sum(bitmap => (long)bitmap.PixelWidth * bitmap.PixelHeight);

        internal void Undo()
        {
            redo.Add(Current);
            Current = undo[^1];
            undo.RemoveAt(undo.Count - 1);
        }

        internal void Redo()
        {
            undo.Add(Current);
            Current = redo[^1];
            redo.RemoveAt(redo.Count - 1);
        }
    }
}
