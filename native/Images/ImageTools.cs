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
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace ViewEverything.Native;

public sealed partial class ImageView
{
    private (string Label, string Value)[] imageProperties = [];

    private void ShowMore()
    {
        if (!CanEdit)
            return;
        var menu = new ContextMenu { Placement = PlacementMode.Bottom, PlacementTarget = moreButton };
        if (undoButton.Visibility == Visibility.Collapsed)
        {
            Append("撤销", Undo, undoButton.IsEnabled);
            Append("重做", Redo, redoButton.IsEnabled);
            menu.Items.Add(new Separator());
        }
        if (actualSize?.Visibility == Visibility.Collapsed) Append("实际像素", ActualImagePixels);
        if (adjustments?.Visibility == Visibility.Collapsed) Append("调整色彩…", AdjustImage);
        if (infoButton.Visibility == Visibility.Collapsed) Append("图片信息", ShowInfo);
        Append("向左旋转", () => Transform(new RotateTransform(-90)));
        Append("水平翻转", () => Transform(new ScaleTransform(-1, 1)));
        Append("垂直翻转", () => Transform(new ScaleTransform(1, -1)));
        Append("调整尺寸…", ResizeImage);
        menu.Items.Add(new Separator());
        Append("移除背景…", RemoveBackground);
        Append("导出选区…", ExtractSelection, !canvas.Selection.IsEmpty);
        if (tiffMode)
            Append("导出当前页…", async () => await SaveImageAsync(true));
        if (document?.Pictures.Count > 1)
        {
            Append("导出所有帧预览图…", ExportContactSheet);
        }
        menu.Items.Add(new Separator());
        Append("色彩软打样…", SoftProof);
        Append("打印…", Print);
        moreButton.ContextMenu = menu;
        menu.IsOpen = true;

        void Append(string label, Action action, bool enabled = true)
        {
            var item = new MenuItem { Header = label, IsEnabled = enabled };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
    }

    private void RemoveBackground() => MaskDialog(null, false);
    private void InstantAlpha(Point sample, bool global) => MaskDialog(sample, global);

    private async void MaskDialog(Point? sample, bool global)
    {
        if (!CanEdit || Current is not { } state)
            return;

        BitmapSource original = state.Bitmap;
        double ratio = Math.Min(1, 410.0 / Math.Max(original.PixelWidth, original.PixelHeight));
        var reduced = ratio == 1 ? original : ImageRaster.Resize(original, Math.Max(1, (int)Math.Round(original.PixelWidth * ratio)),
            Math.Max(1, (int)Math.Round(original.PixelHeight * ratio)), 96);
        Point? reducedSample = sample is { } seed
            ? new Point(seed.X * reduced.PixelWidth / original.PixelWidth, seed.Y * reduced.PixelHeight / original.PixelHeight)
            : null;

        var content = Group();
        var previewImage = new Image { Source = reduced, Stretch = Stretch.Uniform };
        var previewSurface = new Border
        {
            Width = 360, Height = 250, Padding = new Thickness(8), Child = previewImage,
            Background = PreviewChecker()
        };
        content.Children.Add(previewSurface);
        var fields = new StackPanel { Width = 186, Margin = new Thickness(15, 0, 0, 0) };
        content.Children.Add(fields);
        var explanation = new TextBlock
        {
            Text = sample is null ? "从图像四周查找背景颜色。" : "移除与取样点颜色相近的像素。",
            Margin = new Thickness(0, 0, 0, 10), TextWrapping = TextWrapping.Wrap
        };
        explanation.SetResourceReference(ForegroundProperty, "Muted");
        fields.Children.Add(explanation);
        var tolerance = SliderField(fields, "颜色容差", 5, 115);
        tolerance.Value = sample is null ? 33 : 27;
        var feather = SliderField(fields, "边缘柔化", 0, 1);
        feather.Value = .45;
        var everywhere = new CheckBox { Content = "匹配整张图片", IsChecked = global, Margin = new Thickness(0, 8, 0, 0), Visibility = sample is null ? Visibility.Collapsed : Visibility.Visible };
        fields.Children.Add(everywhere);
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(90) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            previewImage.Source = ImageMask.Remove(reduced, reducedSample, everywhere.IsChecked == true,
                (int)tolerance.Value, feather.Value, CancellationToken.None);
        };
        void QueuePreview()
        {
            timer.Stop();
            timer.Start();
        }
        tolerance.ValueChanged += (_, _) => QueuePreview();
        feather.ValueChanged += (_, _) => QueuePreview();
        everywhere.Checked += (_, _) => QueuePreview();
        everywhere.Unchecked += (_, _) => QueuePreview();
        QueuePreview();
        bool accepted = Prompt(sample is null ? "移除背景" : "即时 Alpha", content, "应用");
        timer.Stop();
        if (!accepted)
            return;

        bool matchAll = everywhere.IsChecked == true;
        int distance = (int)tolerance.Value;
        double softness = feather.Value;
        SetBusy(true);
        Status("正在处理透明区域…");
        try
        {
            CancellationToken cancellation = lifetime.Token;
            var result = await Task.Run(() => ImageMask.Remove(original, sample, matchAll, distance, softness, cancellation), cancellation);
            if (disposed)
                return;
            SetBusy(false);
            if (ReferenceEquals(result, original))
            {
                Status("未找到匹配的背景。");
                return;
            }
            Change(state with { Bitmap = result });
            Status("已处理透明区域。");
        }
        catch (OperationCanceledException) when (disposed)
        {
        }
        catch (Exception error)
        {
            Debug.WriteLine(error);
            if (!disposed)
                Status("无法处理背景。");
        }
        finally
        {
            if (!disposed)
                SetBusy(false);
        }
    }

    private async void ShowInfo()
    {
        if (document is null)
            return;
        var bitmap = document.Pictures[frame].Bitmap;
        var fields = new StackPanel { MinWidth = 345, MaxWidth = 540 };
        var rows = new List<(string Label, string Value)>
        {
            ("文件", Path.GetFileName(path)),
            ("像素尺寸", $"{bitmap.PixelWidth:N0} × {bitmap.PixelHeight:N0}"),
            ("分辨率", $"{bitmap.DpiX:0.##} × {bitmap.DpiY:0.##} DPI"),
            ("帧数", document.Pictures.Count.ToString(CultureInfo.CurrentCulture))
        };
        if (document.Pictures[frame].Color is {} color)
        {
            rows.Add(("源色彩空间", color.Source));
            rows.Add(("显示转换", color.Display));
        }
        if(imageProperties.Length==0){
            try{imageProperties=await Task.Run(()=>ImageInspection.Metadata(path,detectedExtension),lifetime.Token);}
            catch(OperationCanceledException){return;}
            catch(Exception e){Debug.WriteLine(e.Message);}
            if(disposed||!IsVisible)return;
        }
        rows.AddRange(imageProperties);
        foreach (var (label, value) in rows)
        {
            var line = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
            var name = new TextBlock { Text = label, Width = 86, Padding = new Thickness(0, 3, 5, 0) };
            name.SetResourceReference(ForegroundProperty, "Muted");
            DockPanel.SetDock(name, Dock.Left);
            line.Children.Add(name);
            var text = new TextBox
            {
                Text = value, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0),
                Background = Brushes.Transparent
            };
            AutomationProperties.SetName(text, label);
            line.Children.Add(text);
            fields.Children.Add(line);
        }
        Prompt("图片信息", new ScrollViewer
        {
            Content = fields, MaxHeight = 540, Padding = new Thickness(0, 0, 8, 0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        }, "完成");
    }

    private async void ExtractSelection()
    {
        if (!CanEdit || Current is not { } state || canvas.Selection.IsEmpty)
            return;
        var bitmap = ImageRaster.Crop(Flatten(state), canvas.Selection);
        await ExportCopy(bitmap, Path.GetFileNameWithoutExtension(path) + " - 选区", "导出选区");
    }

    private async void ExportContactSheet()
    {
        if (!CanEdit || document is not { Pictures.Count: > 1 } loaded)
            return;
        const int tileWidth = 240, tileHeight = 174;
        int columns = Math.Min(5, (int)Math.Ceiling(Math.Sqrt(loaded.Pictures.Count)));
        int rows = (loaded.Pictures.Count + columns - 1) / columns;
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using (var art = visual.RenderOpen())
        {
            art.DrawRectangle(Brushes.White, null, new Rect(0, 0, columns * tileWidth, rows * tileHeight));
            for (int i = 0; i < loaded.Pictures.Count; i++)
            {
                var picture = history.TryGetValue(i, out var edits) ? Flatten(edits.Current) : loaded.Pictures[i].Bitmap;
                double x = i % columns * tileWidth, y = i / columns * tileHeight;
                double scale = Math.Min((tileWidth - 18.0) / picture.PixelWidth, (tileHeight - 31.0) / picture.PixelHeight);
                double width = picture.PixelWidth * scale, height = picture.PixelHeight * scale;
                art.DrawImage(picture, new Rect(x + (tileWidth - width) / 2, y + (tileHeight - 22 - height) / 2, width, height));
                var label = new FormattedText($"{i + 1}", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    new Typeface("Segoe UI"), 13, Brushes.Black, 1);
                art.DrawText(label, new Point(x + (tileWidth - label.Width) / 2, y + tileHeight - 21));
            }
        }
        var bitmap = ImageRaster.Render(visual, columns * tileWidth, rows * tileHeight);
        await ExportCopy(bitmap, Path.GetFileNameWithoutExtension(path) + " - 帧预览", "导出所有帧预览图");
    }

    private async Task ExportCopy(BitmapSource bitmap, string name, string title)
    {
        var dialog = new SaveFileDialog
        {
            Title = title, FileName = name, DefaultExt = ".png", AddExtension = true,
            Filter = "PNG 图像|*.png", OverwritePrompt = true
        };
        SetBusy(true);
        try
        {
            if (dialog.ShowDialog(Window.GetWindow(this)) != true)
                return;
            if (!Path.GetExtension(dialog.FileName).Equals(".png", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Path.GetFullPath(dialog.FileName), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
            {
                Status("请选择不同的 PNG 文件名。");
                return;
            }
            string file = dialog.FileName;
            bool overwrite = File.Exists(file);
            await Task.Run(() => ImageRaster.Export(bitmap, file, ".png", overwrite));
            if (!disposed)
                Status("已导出 " + Path.GetFileName(file));
        }
        catch (Exception error)
        {
            Debug.WriteLine(error);
            if (!disposed)
                Status("无法导出图片。");
        }
        finally
        {
            if (!disposed)
                SetBusy(false);
        }
    }

    private async void SoftProof()
    {
        if (!CanEdit || Current is not { } state)
            return;
        var picker = new OpenFileDialog
        {
            Title = "选择色彩配置文件",
            InitialDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "spool", "drivers", "color"),
            Filter = "ICC/ICM 色彩配置文件|*.icc;*.icm"
        };
        if (picker.ShowDialog(Window.GetWindow(this)) != true)
            return;
        string profile = picker.FileName;
        var flattened = Flatten(state);
        double scale = Math.Min(1, 910.0 / Math.Max(flattened.PixelWidth, flattened.PixelHeight));
        var image = scale == 1 ? flattened : ImageRaster.Resize(flattened, Math.Max(1, (int)(flattened.PixelWidth * scale)),
            Math.Max(1, (int)(flattened.PixelHeight * scale)), 96);
        SetBusy(true);
        try
        {
            var proof = await Task.Run(() => ImageInspection.SoftProof(image, profile));
            if (disposed)
                return;
            var pair = Group(ProofPanel("当前图片", image), ProofPanel(Path.GetFileNameWithoutExtension(profile), proof));
            Prompt("色彩软打样", pair, "完成");
        }
        catch (Exception error)
        {
            Debug.WriteLine(error);
            if (!disposed)
                Status("配置文件无法用于色彩软打样。");
        }
        finally
        {
            if (!disposed)
                SetBusy(false);
        }
    }

    private static FrameworkElement ProofPanel(string label, BitmapSource image)
    {
        var panel = new StackPanel { Margin = new Thickness(4) };
        panel.Children.Add(new TextBlock
        {
            Text = label, TextTrimming = TextTrimming.CharacterEllipsis, Width = 260,
            TextAlignment = TextAlignment.Center, Padding = new Thickness(0, 0, 0, 5)
        });
        panel.Children.Add(new Border
        {
            Width = 260, Height = 230, Padding = new Thickness(4),
            Background = PreviewChecker(),
            Child = new Image { Source = image, Stretch = Stretch.Uniform }
        });
        return panel;
    }

    private static Brush PreviewChecker()
    {
        var group = new DrawingGroup();
        using (var draw = group.Open())
        {
            var gray = ImageRaster.Frozen(new SolidColorBrush(Color.FromRgb(225, 229, 233)));
            draw.DrawRectangle(Brushes.White, null, new Rect(0, 0, 16, 16));
            draw.DrawRectangle(gray, null, new Rect(0, 0, 8, 8));
            draw.DrawRectangle(gray, null, new Rect(8, 8, 8, 8));
        }
        return ImageRaster.Frozen(new DrawingBrush(group)
        {
            TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute,
            Viewport = new Rect(0, 0, 16, 16)
        });
    }
}
