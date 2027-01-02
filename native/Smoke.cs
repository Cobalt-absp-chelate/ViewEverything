#if DEBUG
using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Linq;
using System.Diagnostics;
namespace ViewEverything.Native;

internal static partial class Smoke
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool PrintWindow(nint hwnd,nint dc,int flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern nint SendMessage(nint window,int code,nint w,nint l);
    internal static async Task Run(Desktop app,string folder)
    {

        bool offscreen=Environment.GetEnvironmentVariable("VE_TEST_CAPTURE")!="hardware";
        if(offscreen)RenderOptions.ProcessRenderMode=System.Windows.Interop.RenderMode.SoftwareOnly;
        Directory.CreateDirectory(folder);
        var log=Path.Combine(folder,"run.txt");
        File.WriteAllText(log,"");
        void Log(string value)=>File.AppendAllText(log,value+"\n");
        void Check(bool condition,string name){if(!condition)throw new Exception(name);Log("PASS "+name);}
        async Task Shot(Workspace w,string name)
        {
            await Task.Delay(550);
            w.UpdateLayout();
            var dpi=VisualTreeHelper.GetDpi(w);
            var file=Path.Combine(folder,name+".png");
            int width=(int)Math.Ceiling(w.ActualWidth*dpi.DpiScaleX);
            int height=(int)Math.Ceiling(w.ActualHeight*dpi.DpiScaleY);
            if(offscreen){
                var target=new RenderTargetBitmap(width,height,dpi.PixelsPerInchX,dpi.PixelsPerInchY,PixelFormats.Pbgra32);
                target.Render((Visual)w.Content);
                var image=new PngBitmapEncoder();
                image.Frames.Add(BitmapFrame.Create(target));
                using var output=File.Create(file);
                image.Save(output);
            }else{
                using var bmp=new System.Drawing.Bitmap(width,height);
                using(var surface=System.Drawing.Graphics.FromImage(bmp)){
                    var dc=surface.GetHdc();
                    try{if(!PrintWindow(new System.Windows.Interop.WindowInteropHelper(w).Handle,dc,2))throw new IOException("窗口捕获失败");}
                    finally{surface.ReleaseHdc(dc);}
                }
                bmp.Save(file,System.Drawing.Imaging.ImageFormat.Png);
            }
            using(var capture=new System.Drawing.Bitmap(file)){
                var first=capture.GetPixel(0,0);
                var varied=false;
                for(int y=4;y<Math.Min(height,160)&&!varied;y+=3)
                    for(int x=4;x<width;x+=3){
                        var sample=capture.GetPixel(x,y);
                        if(Math.Abs(sample.R-first.R)+Math.Abs(sample.G-first.G)+Math.Abs(sample.B-first.B)>100){varied=true;break;}
                    }
                if(!varied)throw new InvalidOperationException("Blank capture: "+name);
            }
            Log(name+" "+Environment.WorkingSet/1048576+" MiB");
        }
        void VerifyResize(Workspace window){
            var bounds=window.PixelBounds;
            int left=bounds.Left+2, right=bounds.Right-2, top=bounds.Top+2, bottom=bounds.Bottom-2;
            int mx=(left+right)/2,my=(top+bottom)/2;
            var hwnd=new System.Windows.Interop.WindowInteropHelper(window).Handle;
            foreach(var (x,y,code) in new[]{(left,my,10),(right,my,11),(mx,top,12),(left,top,13),(right,top,14),(mx,bottom,15),(left,bottom,16),(right,bottom,17)}){
                var hit=SendMessage(hwnd,0x84,0,(x&65535)|(y<<16));
                if(hit!=code)throw new InvalidOperationException($"edge {code} returned {hit}");
            }
            Log("PASS eight edge hit tests "+window.IsQuick);
        }
        async Task VerifySizing(Workspace window)
        {
            VerifyResize(window);
            var prior=window.PixelBounds;
            var requested=new System.Drawing.Rectangle(prior.X,prior.Y,prior.Width-87,prior.Height-47);
            window.TestManualResize(requested);
            await Task.Delay(200);
            Check(window.PixelBounds==requested,"native resized bounds "+window.IsQuick);
            window.TestManualResize(prior);
            await Task.Delay(160);
        }
        try{
            app.Update(app.Settings with {theme="minimal"});var w=app.NewWindow();w.Raise();
            await Shot(w,"home");
            ModelView.CheckMeshNormals(Check);
            await PhotoColorSmoke.Check(folder,Check);
            await CheckMedia(app,folder,Check);
            await CheckArchives(app,folder,Check,Shot);
            CheckPrinting(folder,Check);
            await CheckPlateSwitching(app,folder,Check);
            await CheckModelGuides(app,folder,Check,Shot);
            CheckExtraModels(folder,Check);
            SheetSmoke.Run(folder,Check);
            var diagram=DrawioSmoke.Check(folder,Check);
            await CheckFormats(app,folder,diagram,Check,Shot);
            app.Update(app.Settings with{theme="liquid"});await Shot(w,"home-glass");
            await CheckFullscreen(w,Check,Shot);
            app.Update(app.Settings with{theme="minimal"});
            var md=Path.Combine(folder,"向海而行.md");
            var text=Path.Combine(folder,"项目记录.txt");
            File.WriteAllText(md,"# 潮汐手记\n\n清晨六点，第一艘渔船离港。港口的灯还没熄，山的轮廓渐渐清晰。\n\n## 观测记录\n\n| 时间 | 水位 | 天气 |\n|---|---|---|\n| 06:30 | 1.2 米 | 晴 |\n| 08:00 | 1.6 米 | 多云 |\n\n> 沿着栈道往东，可以看到成群的白鹭。\n\n- 备用电池\n- 记录本\n- 测量尺");
            File.WriteAllText(text,"草稿");
            w.Add(md);w.Add(text);
            await Task.Delay(220);
            var d=w.CurrentFile!;
            var editor=(TextView)d.View!;
            editor.Editor.AppendText("测试");
            Check(d.Dirty,"edit notification");
            w.SwitchView(ViewMode.Hex);
            await WaitUntil(()=>d.View is LargeTextView {HexMode:true},"editor hex");
            w.SwitchView(ViewMode.Text);
            await WaitUntil(()=>d.View is LargeTextView {HexMode:false},"editor plain");
            w.SwitchView(ViewMode.Auto);
            Check(d.Dirty && d.View==editor && editor.Editor.Text=="草稿测试","restore unsaved editor after hex");
            var second=w.Detach(d,false);
            Check(second.CurrentFile==d&&w.Documents.Count==1&&app.Editors.Count==2,"detach");
            w.MergeAll();
            Check(w.Documents.Count==2&&app.Editors.Count==1&&editor.Editor.Text=="草稿测试","merge with unsaved edits");
            foreach(var key in new[]{"minimal","windows","liquid"}){
                app.Update(app.Settings with{theme=key});
                await Shot(w,key);
                w.ShowSettings();await Shot(w,key+"-settings");
                if(key=="liquid")await CheckDroplet(w,Check,Shot);
                w.TestHide();
                Check(editor.Editor.Text=="草稿测试"&&d.Dirty,"preserve editor "+key);
            }
            await CheckReadingLayouts(app,w,folder,Check,Shot);
            var batch=Enumerable.Range(0,60).Select(i=>Path.Combine(folder,$"batch-{i:D2}.txt")).ToArray();
            foreach(var path in batch)File.WriteAllText(path,"批量打开");
            var group=app.NewWindow();
            app.Open(batch,group,false);
            Check(group.Documents.Count==60&&group.Documents.Count(f=>f.View!=null)==1,"batch opens only visible reader");
            var first=group.Documents[0];
            group.MoveHere(first,group.Documents.Count);
            Check(group.Documents[^1]==first&&group.CurrentFile==first,"reorder tabs");
            group.ForceClose();w.Raise();
            await CheckPreviewBursts(app,batch,Check);
            var sampleDir=Path.Combine(folder,"fixtures");
            if(Directory.Exists(sampleDir)){
                foreach(var sample in Directory.GetFiles(sampleDir).Order()){
                    w.Add(sample);await Task.Delay(450);await Shot(w,Path.GetFileName(sample));
                    Check(w.CurrentFile!.View is not FailureView,Path.GetFileName(sample));
                    if(PhotoFormats.Contains(FileProbe.Detect(sample))){
                        await WaitUntil(()=>w.CurrentFile.View is ImageView {TestReady:true},"editor photo "+sample);
                        app.Preview([sample],new System.Drawing.Rectangle(140,140,48,48));
                        await WaitUntil(()=>app.Quick?.CurrentFile?.View is ImageView {TestReady:true},"preview photo "+sample);
                        var pixels=((ImageView)app.Quick!.CurrentFile!.View!).VisiblePixels();
                        Check(pixels.PixelWidth>0 && pixels.PixelHeight>0,$"photo {Path.GetExtension(sample)} {pixels.PixelWidth}×{pixels.PixelHeight}");
                        app.Quick.Dismiss();
                        await WaitUntil(()=>app.Quick==null,"close photo");
                    }
                }
            }
            app.Preview([md,text],new System.Drawing.Rectangle(140,140,48,48));
            await Task.Delay(460);var quick=app.Quick!;await Shot(quick,"quick");
            Check(quick.Topmost,"preview is topmost");
            await VerifySizing(w);await VerifySizing(quick);
            quick.Step(1);await Task.Delay(280);
            Check(quick.CurrentFile?.Path==text&&app.Quick==quick,"single preview navigation");
            quick.Dismiss();await WaitUntil(()=>app.Quick==null,"close preview");Check(!quick.IsVisible,"close preview");
            var scan=Path.Combine(folder,"scan.png");
            using(var bitmap=new System.Drawing.Bitmap(940,240)){
                using var g=System.Drawing.Graphics.FromImage(bitmap);
                g.Clear(System.Drawing.Color.White);
                using var font=new System.Drawing.Font("Microsoft YaHei UI",32);
                g.DrawString("潮汐记录 2026",font,System.Drawing.Brushes.Black,40,36);
                g.DrawString("Station 128   08:30",font,System.Drawing.Brushes.Black,40,123);
                bitmap.Save(scan,System.Drawing.Imaging.ImageFormat.Png);
            }
            var bounds=new System.Drawing.Rectangle(140,140,48,48);
            app.Preview([scan],bounds);
            quick=app.Quick!;
            var firstPhotoBounds=quick.PixelBounds;
            await Task.Delay(620);
            Log("Landscape: "+quick.PixelBounds);
            Check(firstPhotoBounds==quick.PixelBounds,"no second resize after image load");
            Check(quick.ActualWidth>quick.ActualHeight*1.5,"landscape frame");
            await quick.RecognizeAsync();
            Log("OCR "+quick.RecognizedText?.Text);
            Check(quick.RecognizedText?.Text.Contains("2026")==true&&quick.RecognizedText.Text.Contains("128"),"image OCR panel");
            await Shot(quick,"recognized");
            quick.TestHide();quick.QuickEdit();await Task.Delay(550);
            Check(quick.CurrentFile?.View is ImageView {HasMarkupTools:true},"quick image markup");
            quick.QuickEdit();quick.QuickAction(false);await Task.Delay(550);
            Check(quick.CurrentFile?.View is ImageView iv&&iv.IsDirty&&iv.VisiblePixels().PixelWidth==240,"quick rotation");
            Check(quick.ActualHeight>quick.ActualWidth,"rotation refits window");
            var rotated=quick.CurrentFile;
            quick.TestPromote();
            Check(app.Quick==null&&w.CurrentFile==rotated&&rotated?.Dirty==true,"promote preserves edits");
            var clip=Path.Combine(sampleDir,"04.mp4");
            if(File.Exists(clip)){
                app.Preview([clip],bounds);quick=app.Quick!;
                await Task.Delay(500);quick.QuickEdit();
                for(int i=0;i<40 && quick.CurrentFile?.View is not MediaView{IsTrimming:true};i++)await Task.Delay(100);
                Check(quick.CurrentFile?.View is MediaView {IsTrimming:true,IsDirty:false},"quick media trim");
                await Shot(quick,"trim");quick.Dismiss();await WaitUntil(()=>app.Quick==null,"close preview");
            }
            var pdf=Path.Combine(sampleDir,"02.pdf");
            if(File.Exists(pdf)){
                app.Preview([pdf],bounds);quick=app.Quick!;await Task.Delay(860);
                Log("Portrait: "+quick.PixelBounds);
                Check(quick.ActualHeight>quick.ActualWidth,"portrait frame");
                await Shot(quick,"portrait-pdf");
                await VerifySizing(quick);
                await quick.RecognizeAsync();Log("PDF OCR "+quick.RecognizedText?.Text);
                Check(quick.RecognizedText?.Text.Contains("First",StringComparison.OrdinalIgnoreCase)==true,"PDF OCR panel");
                quick.TestHide();quick.Dismiss();await WaitUntil(()=>app.Quick==null,"close preview");
            }
            Log("OK");
        }catch(Exception ex){Log(ex.ToString());}
        finally{
            try { app.Quick?.ForceClose();foreach(var w in app.Editors.ToArray())w.ForceClose(); }
            catch(Exception error){ Log(error.ToString()); }
            finally{ app.Shutdown(); }
        }
    }
}
internal sealed partial class Workspace
{
    internal bool TestSelectedVisible()
    {
        if (tabScroll==null||CurrentFile==null||!tabBodies.TryGetValue(CurrentFile,out var active)) return false;
        var x=active.TranslatePoint(new Point(),tabScroll).X;
        return x>=-1&&x+active.ActualWidth<=tabScroll.ActualWidth+1;
    }
    internal void TestMarkup(){
        if(CurrentFile?.View is ImageView view)view.TestToggleTools();
    }
    internal void TestHide()=>HideSettings();
    internal void TestPromote()=>Promote();
    internal void TestManualResize(System.Drawing.Rectangle bounds)
    {
        SendMessage(hwnd,EnterSizeMove,0,0);
        SetPixels(bounds);
        SendMessage(hwnd,ExitSizeMove,0,0);
    }
}
public sealed partial class ImageView
{
    internal bool TestReady=>Ready;
    internal void TestToggleTools()=>ToggleMarkup();
}
#endif
