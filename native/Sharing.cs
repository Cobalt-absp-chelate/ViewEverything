using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using WinRT;

namespace ViewEverything.Native;

internal sealed partial class Workspace
{
    // Desktop Windows requires an HWND-bound sharing manager, not CoreWindow.
    [ComImport, Guid("3A3DCD6C-3EAB-43DC-BCDE-45671CE800C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShareInterop
    {
        nint GetForWindow(nint hwnd, in Guid iid);
        void ShowShareUIForWindow(nint hwnd);
    }

    DataTransferManager? sharing;
    StorageFile? sharedFile;
    async void ShareFile(string path)
    {
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            if (!IsVisible) return;
            var hwnd = new WindowInteropHelper(this).Handle;
            var interop = DataTransferManager.As<IShareInterop>();
            if (sharing == null)
            {
                var ptr = interop.GetForWindow(hwnd, new Guid("A5CAEE9B-8708-49D1-8D36-67D25A8DA00C"));
                try { sharing = MarshalInterface<DataTransferManager>.FromAbi(ptr); }
                finally { if (ptr != 0) Marshal.Release(ptr); }
                sharing.DataRequested += SupplyFile;
                Closed += (_, _) => { sharing.DataRequested -= SupplyFile; sharedFile = null; };
            }
            sharedFile = file;
            interop.ShowShareUIForWindow(hwnd);
        }
        catch(Exception ex) { Ui.Error(ex); }
    }
    void SupplyFile(DataTransferManager sender, DataRequestedEventArgs args)
    {
        if (sharedFile is not { } file) return;
        args.Request.Data.Properties.Title = file.Name;
        args.Request.Data.SetStorageItems([file], true);
    }
}

public sealed partial class ImageView
{
    void BuildContextMenu()
    {
        var menu = new ContextMenu();
        var copy = new MenuItem { Header = "复制图片", InputGestureText = "Ctrl+C" };
        copy.Click += (_, _) => CopySelection();
        var subject = new MenuItem { Header = "拷贝主体" };
        subject.Click += async (_, _) =>
        {
            if (!Ready) return;
            try
            {
                var pixels = VisiblePixels();
                if (!pixels.IsFrozen) { pixels = pixels.Clone(); pixels.Freeze(); }
                var token = lifetime.Token;
                var cut = await System.Threading.Tasks.Task.Run(() => ImageMask.Remove(pixels, null, false, 33, 1.5, token), token);
                if (disposed || !IsVisible) return;
                if (ReferenceEquals(cut, pixels)) { Status("未检测到清晰的主体边缘"); return; }
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(cut));
                using var stream = new MemoryStream();
                png.Save(stream);
                stream.Position = 0;
                var data = new DataObject();
                data.SetData("PNG", stream);
                data.SetImage(cut);
                System.Windows.Clipboard.SetDataObject(data, true);
                Status("已复制主体");
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!disposed) Status(ex.Message); }
        };
        var ocr = new MenuItem { Header = "识别文字", InputGestureText = "Ctrl+Shift+T" };
        ocr.Click += async (_, _) => { if (Window.GetWindow(this) is Workspace window) await window.RecognizeAsync(); };
        menu.Items.Add(copy);
        menu.Items.Add(subject);
        menu.Items.Add(ocr);
        menu.Opened += (_, _) =>
        {
            copy.Header = canvas.Selection.IsEmpty ? "复制图片" : "复制选区";
            ocr.IsEnabled = copy.IsEnabled = subject.IsEnabled = Ready;
        };
        canvas.ContextMenu = menu;
    }
}
