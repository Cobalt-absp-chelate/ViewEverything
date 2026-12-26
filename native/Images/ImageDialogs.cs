using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace ViewEverything.Native;

public sealed partial class ImageView
{
    private void ResizeImage()
    {
        if (!CanEdit || Current is not { } state)
            return;
        var source = state.Bitmap;
        var fields = new StackPanel { MinWidth = 270 };
        var width = TextField(fields, "宽度（像素）", source.PixelWidth.ToString(CultureInfo.CurrentCulture));
        var height = TextField(fields, "高度（像素）", source.PixelHeight.ToString(CultureInfo.CurrentCulture));
        var dpi = TextField(fields, "分辨率（DPI）", source.DpiX.ToString("0.##", CultureInfo.CurrentCulture));
        var keep = new CheckBox { Content = "保持宽高比", IsChecked = true, Margin = new Thickness(0, 6, 0, 0) };
        var resample = new CheckBox { Content = "重新采样像素", IsChecked = true, Margin = new Thickness(0, 8, 0, 0) };
        fields.Children.Add(keep);
        fields.Children.Add(resample);
        double ratio = (double)source.PixelWidth / source.PixelHeight;
        bool updating = false;
        width.TextChanged += (_, _) =>
        {
            if (!updating && keep.IsChecked == true && int.TryParse(width.Text, out int value) && value > 0)
            {
                updating = true;
                height.Text = Math.Max(1, Math.Round(value / ratio)).ToString(CultureInfo.CurrentCulture);
                updating = false;
            }
        };
        height.TextChanged += (_, _) =>
        {
            if (!updating && keep.IsChecked == true && int.TryParse(height.Text, out int value) && value > 0)
            {
                updating = true;
                width.Text = Math.Max(1, Math.Round(value * ratio)).ToString(CultureInfo.CurrentCulture);
                updating = false;
            }
        };
        resample.Checked += (_, _) => width.IsEnabled = height.IsEnabled = keep.IsEnabled = true;
        resample.Unchecked += (_, _) => width.IsEnabled = height.IsEnabled = keep.IsEnabled = false;

        int targetWidth = source.PixelWidth;
        int targetHeight = source.PixelHeight;
        double resolution = source.DpiX;
        if (!Prompt("调整尺寸", fields, "应用", () =>
            {
                if (!double.TryParse(dpi.Text, out resolution) || !double.IsFinite(resolution) || resolution < 1 || resolution > 2400)
                    return "请输入 1 至 2400 之间的分辨率。";
                if (resample.IsChecked != true)
                {
                    targetWidth = source.PixelWidth;
                    targetHeight = source.PixelHeight;
                    return null;
                }
                if (!int.TryParse(width.Text, out targetWidth) || !int.TryParse(height.Text, out targetHeight))
                    return "请输入像素宽度和高度。";
                try
                {
                    ImageRaster.ValidateSize(targetWidth, targetHeight);
                    return null;
                }
                catch (System.IO.InvalidDataException error)
                {
                    return error.Message;
                }
            }))
            return;

        if (targetWidth == source.PixelWidth && targetHeight == source.PixelHeight && Math.Abs(resolution - source.DpiX) < .001)
            return;
        var image = ImageRaster.Resize(Flatten(state), targetWidth, targetHeight, resolution);
        Change(new EditState(image, []), reset: true);
    }

    private async void AdjustImage()
    {
        if (!CanEdit || Current is not { } state)
            return;
        var image = Flatten(state);
        double factor = Math.Min(1, 520.0 / Math.Max(image.PixelWidth, image.PixelHeight));
        var sampled = factor == 1 ? image : ImageRaster.Resize(image, Math.Max(1, (int)Math.Round(image.PixelWidth * factor)),
            Math.Max(1, (int)Math.Round(image.PixelHeight * factor)), 96);
        var compare = new Image { Source = sampled, Stretch = Stretch.Uniform, Width = 330, Height = 265 };
        var group = new Grid { VerticalAlignment = VerticalAlignment.Center };
        group.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        group.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        group.Children.Add(compare);
        var fields = new StackPanel { Width = 210, Margin = new Thickness(16, 0, 0, 0) };
        Grid.SetColumn(fields, 1);
        group.Children.Add(fields);
        Slider exposure = SliderField(fields, "曝光", -2, 2);
        Slider contrast = SliderField(fields, "对比度", -1, 1);
        Slider saturation = SliderField(fields, "饱和度", -1, 1);
        Slider warmth = SliderField(fields, "色温", -1, 1);
        Slider gamma = SliderField(fields, "中间调", -1, 1);
        var auto = new CheckBox { Content = "自动色阶", Margin = new Thickness(0, 7, 0, 4) };
        fields.Children.Add(auto);
        ImageRaster.Adjustment Settings() => new(exposure.Value, contrast.Value, saturation.Value, warmth.Value, gamma.Value, auto.IsChecked == true);

        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(60) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            compare.Source = ImageRaster.Adjust(sampled, Settings(), CancellationToken.None);
        };
        Slider[] sliders = [exposure, contrast, saturation, warmth, gamma];
        void QueuePreview()
        {
            timer.Stop();
            timer.Start();
        }
        foreach (Slider slider in sliders)
            slider.ValueChanged += (_, _) => QueuePreview();
        auto.Checked += (_, _) => QueuePreview();
        auto.Unchecked += (_, _) => QueuePreview();
        fields.Children.Add(Command("重置色彩", () =>
        {
            foreach (Slider slider in sliders)
                slider.Value = 0;
            auto.IsChecked = false;
            timer.Stop();
            compare.Source = sampled;
        }, "重置"));

        bool accepted = Prompt("调整色彩", group, "应用");
        timer.Stop();
        if (!accepted || Settings() == default)
            return;
        var settings = Settings();
        SetBusy(true);
        Status("正在调整图片…");
        try
        {
            CancellationToken cancellation = lifetime.Token;
            var adjusted = await Task.Run(() => ImageRaster.Adjust(image, settings, cancellation), cancellation);
            if (disposed)
                return;
            SetBusy(false);
            Change(new EditState(adjusted, []));
            Status("");
        }
        catch (OperationCanceledException) when (disposed)
        {
        }
        catch (Exception error)
        {
            Debug.WriteLine(error);
            if (!disposed)
                Status("无法调整图片色彩。");
        }
        finally
        {
            if (!disposed)
                SetBusy(false);
        }
    }

    private void AddText(Point location)
    {
        if (!CanEdit || Current is not { } state)
            return;
        var fields = new StackPanel { Width = 295 };
        var text = TextField(fields, "标注文字", "");
        text.AcceptsReturn = true;
        text.TextWrapping = TextWrapping.Wrap;
        text.MinHeight = 72;
        text.MaxLength = 2_500;
        int suggested = (int)Math.Clamp(Math.Min(state.Bitmap.PixelWidth, state.Bitmap.PixelHeight) * .06, 16, 64);
        var size = TextField(fields, "字号（像素）", suggested.ToString(CultureInfo.CurrentCulture));
        double textSize = suggested;
        if (!Prompt("添加文字", fields, "添加", () =>
            {
                if (string.IsNullOrWhiteSpace(text.Text))
                    return "请输入标注文字。";
                if (!double.TryParse(size.Text, out textSize) || !double.IsFinite(textSize) || textSize < 4 || textSize > 1200)
                    return "请输入 4 至 1200 之间的字号。";
                return null;
            }, text))
            return;
        AddMark(new ImageMark(ImageTool.Text, location, location, [], text.Text, canvas.MarkColor, 1, textSize));
    }

    private void AddSignature(Point location)
    {
        if (!CanEdit || Current is not { } state)
            return;
        var fields = new StackPanel { Width = 365 };
        var ink = new InkCanvas
        {
            Width = 365,
            Height = 150,
            Background = Brushes.White,
            DefaultDrawingAttributes = new DrawingAttributes { Color = Colors.Black, Width = 2.4, Height = 2.4 }
        };
        AutomationProperties.SetName(ink, "签名绘制区域");
        if (signature is not null)
        {
            foreach (var path in signature)
            {
                var stroke = new Stroke(new StylusPointCollection(path.Select(point => new StylusPoint(point.X, point.Y))));
                stroke.DrawingAttributes = ink.DefaultDrawingAttributes.Clone();
                ink.Strokes.Add(stroke);
            }
        }
        fields.Children.Add(ink);
        fields.Children.Add(Command("清除签名", () => ink.Strokes.Clear(), "清除"));
        int suggested = (int)Math.Clamp(state.Bitmap.PixelWidth * .22, 24, 340);
        var size = TextField(fields, "签名宽度（像素）", suggested.ToString(CultureInfo.CurrentCulture));
        double targetWidth = suggested;
        if (!Prompt("手写签名", fields, "放置", () =>
            {
                if (ink.Strokes.Count == 0)
                    return "请用鼠标或笔签名。";
                if (!double.TryParse(size.Text, out targetWidth) || !double.IsFinite(targetWidth) || targetWidth < 10 || targetWidth > 2400)
                    return "请输入 10 至 2400 之间的签名宽度。";
                return null;
            }))
            return;

        var bounds = ink.Strokes.GetBounds();
        double scale = targetWidth / Math.Max(bounds.Width, 1);
        signature = ink.Strokes.Select(stroke => stroke.StylusPoints.Select(point => new Point(point.X, point.Y)).ToArray()).ToArray();
        var pathPoints = new List<Point>();
        foreach (var stroke in signature)
        {
            if (pathPoints.Count > 0)
                pathPoints.Add(new Point(double.NaN, double.NaN));
            foreach (var point in stroke)
                pathPoints.Add(new Point(location.X + (point.X - bounds.Left) * scale, location.Y + (point.Y - bounds.Top) * scale));
        }
        AddMark(new ImageMark(ImageTool.Signature, location, location, pathPoints.ToArray(), "", canvas.MarkColor, Math.Max(1, 2.4 * scale), 0));
    }

    private bool Prompt(string title, FrameworkElement fields, string verb, Func<string?>? validate = null, Control? focus = null)
    {
        var window = new Window
        {
            Title = title,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        if (Window.GetWindow(this) is { } owner)
            window.Owner = owner;
        window.SetResourceReference(BackgroundProperty, "Panel");
        window.SetResourceReference(ForegroundProperty, "Ink");
        var layout = new StackPanel { Margin = new Thickness(18) };
        layout.Children.Add(fields);
        var message = new TextBlock { Margin = new Thickness(0, 7, 0, 0), Foreground = Brushes.Crimson, TextWrapping = TextWrapping.Wrap };
        layout.Children.Add(message);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        var cancel = new Button { Content = "取消", IsCancel = true, Margin = new Thickness(0, 0, 7, 0), MinWidth = 58 };
        actions.Children.Add(cancel);
        var confirm = new Button { Content = verb, IsDefault = true, MinWidth = 58 };
        confirm.Click += (_, _) =>
        {
            string? error = validate?.Invoke();
            if (error is null)
                window.DialogResult = true;
            else
                message.Text = error;
        };
        actions.Children.Add(confirm);
        layout.Children.Add(actions);
        window.Content = layout;
        if (focus is not null)
            window.ContentRendered += (_, _) => focus.Focus();
        return window.ShowDialog() == true;
    }

    private static TextBox TextField(Panel panel, string name, string initial)
    {
        var box = new TextBox { Text = initial, MinWidth = 95, Margin = new Thickness(0, 2, 0, 5) };
        panel.Children.Add(new Label { Content = name, Target = box, Padding = new Thickness(0, 3, 0, 0) });
        panel.Children.Add(box);
        AutomationProperties.SetName(box, name);
        return box;
    }

    private static Slider SliderField(Panel panel, string name, double min, double max)
    {
        var value = new TextBlock { HorizontalAlignment = HorizontalAlignment.Right };
        value.SetResourceReference(ForegroundProperty, "Muted");
        var label = new DockPanel { Margin = new Thickness(0, 0, 0, 2) };
        DockPanel.SetDock(value, Dock.Right);
        label.Children.Add(value);
        label.Children.Add(new TextBlock { Text = name });
        panel.Children.Add(label);
        var slider = new Slider
        {
            Minimum = min,
            Maximum = max,
            SmallChange = .05,
            LargeChange = .15,
            Margin = new Thickness(0, 0, 0, 5),
            IsMoveToPointEnabled = true
        };
        void ShowValue() => value.Text = slider.Value.ToString("+0.00;-0.00;0", CultureInfo.CurrentCulture);
        slider.ValueChanged += (_, _) => ShowValue();
        ShowValue();
        AutomationProperties.SetName(slider, name);
        panel.Children.Add(slider);
        return slider;
    }
}
