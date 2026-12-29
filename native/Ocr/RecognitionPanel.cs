using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ViewEverything.Native;

public sealed partial class ImageView
{
    internal BitmapSource VisiblePixels()
    {
        if (Current is not { } state) throw new InvalidOperationException("图片尚未就绪");
        if (playback.IsEnabled) StopPlayback();
        var result = Flatten(state);
        return canvas.Selection.IsEmpty ? result : ImageRaster.Crop(result, canvas.Selection);
    }

    internal void StartQuickAction(bool? rotateRight)
    {
        if (preview || disposed) return;
        void Apply()
        {
            if (rotateRight is bool clockwise) Transform(new RotateTransform(clockwise ? 90 : -90));
            else if (markup.Visibility != Visibility.Visible) ToggleMarkup();
        }
        if (Ready) Apply();
        else afterLoad = Apply;
    }
    private Action? afterLoad;
    internal bool HasMarkupTools => markup.Visibility == Visibility.Visible;
}

public sealed partial class PdfView
{
    internal Task<BitmapSource> OcrPage(CancellationToken token)
    {
        if (_document == null || _busy) throw new InvalidOperationException("页面尚未就绪");
        if (!_document.CanCopy) throw new InvalidOperationException("此 PDF 限制了文字复制");
        var document = _document;
        int index = _page;
        return Task.Run(() => document.Render(index, 2500, 2500, false, token).Bitmap, token);
    }
}

internal sealed partial class Workspace
{
    CancellationTokenSource? recognition;
    internal TextBox? RecognizedText { get; private set; }
    internal bool IsPreviewTarget(nint window) =>
        IsActive && IsVisible && !closing && !QuickEditing && settings == null &&
        Keyboard.FocusedElement is not (TextBoxBase { IsReadOnly: false } or PasswordBox) &&
        PresentationSource.FromVisual(this) is System.Windows.Interop.HwndSource source && source.Handle == window;

    internal async Task RecognizeAsync()
    {
        if (CurrentFile is not { } doc || doc.View is not (ImageView or PdfView)) return;
        slideTimer.Stop();
        var stack = new StackPanel();
        var result = new TextBox
        {
            MinHeight = 210, MaxHeight = 368, VerticalContentAlignment = VerticalAlignment.Top,
            Padding = new Thickness(12), FontSize = 16, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, AcceptsReturn = true, IsReadOnly = true,
            Text = "正在识别…"
        };
        System.Windows.Automation.AutomationProperties.SetName(result, "识别结果");
        var commands = Row();
        commands.Margin = new Thickness(0, 12, 0, 0);
        var copy = Ui.Action("复制全部", () =>
        {
            try { if (result.Text.Length > 0) Clipboard.SetText(result.Text); }
            catch (Exception error) { Ui.Error(error); }
        });
        var export = Ui.Action("导出文本…", async () =>
        {
            var file = Ui.Save(this, Ui.Name(doc.Path, "-识别.txt"));
            if (file == null) return;
            try
            {
                var data = Encoding.UTF8.GetBytes(result.Text);
                await Ui.Write(file, output => output.WriteAsync(data).AsTask());
            }
            catch (Exception error) { Ui.Error(error); }
        });
        copy.IsEnabled = export.IsEnabled = false;
        commands.Children.Add(copy);
        commands.Children.Add(export);
        stack.Children.Add(result);
        stack.Children.Add(commands);
        Sheet("识别文字", stack, 590);
        RecognizedText = result;
        using var source = new CancellationTokenSource();
        recognition = source;
        try
        {
            var pixels = doc.View is ImageView image ? image.VisiblePixels() : await ((PdfView)doc.View).OcrPage(source.Token);
            string text = await OcrReader.ReadAsync(pixels, source.Token);
            if (source.IsCancellationRequested || !IsVisible || CurrentFile != doc) return;
            if (string.IsNullOrWhiteSpace(text)) { result.Text = "未识别到文字"; return; }
            result.Text = text;
            result.IsReadOnly = false;
            result.TextChanged += (_, _) => copy.IsEnabled = export.IsEnabled = result.Text.Length > 0;
            copy.IsEnabled = export.IsEnabled = true;
            result.Focus();
            result.SelectAll();
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (!source.IsCancellationRequested) result.Text = error.Message; }
        finally { if (recognition == source) recognition = null; }
    }
}
