#if DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace ViewEverything.Native;

internal static partial class Smoke
{
    static IEnumerable<T> Visuals<T>(DependencyObject parent) where T:DependencyObject
    {
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
        {
            var child=VisualTreeHelper.GetChild(parent,i);
            if(child is T item)yield return item;
            foreach(var nested in Visuals<T>(child))yield return nested;
        }
    }
    static async Task WaitUntil(Func<bool> ready,string name)
    {
        for(int i=0;i<120;i++){if(ready())return;await Task.Delay(50);}
        throw new TimeoutException(name);
    }

    static IScrollInfo? ReaderScrollInfo(ScrollViewer viewer) => viewer.Content is IScrollInfo info &&
        ReferenceEquals(info.ScrollOwner, viewer) ? info : null;

    static double ReaderOffset(ScrollViewer viewer) => ReaderScrollInfo(viewer)?.VerticalOffset ?? viewer.VerticalOffset;

    static double ReaderScrollableHeight(ScrollViewer viewer) => ReaderScrollInfo(viewer) is { } info
        ? Math.Max(0, info.ExtentHeight - info.ViewportHeight) : viewer.ScrollableHeight;

    static async Task CheckReadingLayouts(Desktop app, Workspace editor, string folder,
        Action<bool,string> check, Func<Workspace,string,Task> shot)
    {
        string log=Path.Combine(folder,"continuous.log");
        string binary=Path.Combine(folder,"continuous.bin");
        string image=Path.Combine(folder,"continuous.tiff");
        await Task.Run(()=>{
            using(var writer=new StreamWriter(log))
                for(int i=0;i<110000;i++)writer.WriteLine($"{i:D6}  第一观测站  海面高度  {i%37:D2}  测量已完成");
            File.WriteAllBytes(binary,Enumerable.Range(0,65536).Select(i=>(byte)i).ToArray());
        });
        var encoder=new TiffBitmapEncoder{Compression=TiffCompressOption.Zip};
        for(int i=0;i<ReaderFixtures.PageCount;i++)
        {
            var visual=new DrawingVisual();
            using(var dc=visual.RenderOpen()){
                dc.DrawRectangle(Brushes.White,null,new Rect(0,0,480,660));
                dc.DrawRectangle(Theme.Brush("Accent"),null,new Rect(26,38,4,44));
                dc.DrawText(new FormattedText("海岸观测  /  "+(i+1),System.Globalization.CultureInfo.CurrentUICulture,
                    FlowDirection.LeftToRight,new Typeface("Microsoft YaHei UI"),24,Brushes.Black,1),new Point(45,42));
                for(int y=120;y<620;y+=26)
                    dc.DrawRectangle(Theme.Brush("Line"),null,new Rect(30,y,400-(y%80),2));
            }
            var bitmap=new RenderTargetBitmap(480,660,96,96,PixelFormats.Pbgra32);
            bitmap.Render(visual);encoder.Frames.Add(BitmapFrame.Create(bitmap));
        }
        using(var file=File.Create(image))encoder.Save(file);
        var documents=ReaderFixtures.Generate(folder,encoder);
        check(FileProbe.Detect(log)==".txt","numeric log stays text");
        check(FileProbe.Detect(binary)==".bin","binary detection");
        var sequence=new[]{log,binary}.Concat(documents).Append(image).ToArray();
        foreach(var original in documents.Append(image)){
            var disguised=Path.Combine(folder,"renamed.txt");
            File.Copy(original,disguised,true);
            check(FileProbe.Detect(disguised)==Path.GetExtension(original),"header "+Path.GetExtension(original));
        }
        var bounds=new System.Drawing.Rectangle(50,100,48,48);
        foreach(bool preview in new[]{false,true}){
            if(preview)app.Preview(sequence,bounds);
            var window=preview?app.Quick!:editor;
            foreach(string path in sequence){
                if(!preview)window.Add(path);
                else if(path!=log)window.Step(1);
                await WaitUntil(()=>window.CurrentFile?.Path==path,"preview selection");
                var reader=(FrameworkElement)window.CurrentFile!.View!;
                ScrollViewer? candidate=null;
                try
                {
                    await WaitUntil(()=> (candidate=Visuals<ScrollViewer>(reader)
                        .FirstOrDefault(s=>s.IsVisible&&ReaderScrollableHeight(s)>2500))!=null,"continuous layout "+path);
                }
                catch (TimeoutException failure)
                {
                    var viewers = Visuals<ScrollViewer>(reader).Where(viewer => viewer.IsVisible)
                        .Select(viewer => $"{viewer.Content?.GetType().Name} extent={viewer.ExtentHeight:F0}, viewport={viewer.ViewportHeight:F0}");
                    var panels = Visuals<ContinuousPagePanel>(reader)
                        .Select(panel => $"pages={panel.Count}, panel height={panel.ActualHeight:F0}");
                    throw new TimeoutException($"{failure.Message} ({string.Join("; ", viewers.Concat(panels))})", failure);
                }
                var scroll = candidate ?? throw new InvalidOperationException("Missing reader scroll view.");
                await Task.Delay(390);
                string ext=Path.GetExtension(path);
                if(!preview && reader is PdfView pdf)await CheckPdfSidebar(app,pdf,folder,check);
                if(ext==".log"&&!preview){
                    check(Visuals<CommandRail>(window).Any(r=>r.IsVisible && r.ActualWidth>100),"log toolbar has content");
                    await shot(window,"log-toolbar");
                }
                if (preview && ext is ".pdf" or ".docx" or ".pptx" or ".odt" or ".odp" or ".tiff"){
                    bool wide=ext is ".pptx" or ".odp";
                    check(window==app.Quick&&window.Topmost&&(wide?window.ActualWidth>window.ActualHeight:window.ActualHeight>window.ActualWidth),"same window auto-fit "+ext);
                }
                if (SystemParameters.WheelScrollLines != 0){
                    double before=ReaderOffset(scroll);
                    var args=new MouseWheelEventArgs(Mouse.PrimaryDevice,Environment.TickCount,-120){RoutedEvent=Mouse.PreviewMouseWheelEvent,Source=scroll};
                    scroll.RaiseEvent(args);
                    if(!args.Handled){
                        args.RoutedEvent=Mouse.MouseWheelEvent;
                        scroll.RaiseEvent(args);
                    }
                    await WaitUntil(()=>ReaderOffset(scroll)>before,"wheel without click "+path);
                    await Task.Delay(320);
                }
                double destination = ReaderScrollableHeight(scroll)*.72;
                if(ReaderScrollInfo(scroll) is { } info) info.SetVerticalOffset(destination);
                else scroll.ScrollToVerticalOffset(destination);
                await WaitUntil(()=>ReaderOffset(scroll)>1600,"scroll past first screen "+path);
                if(path==image){
                    var panel=Visuals<ContinuousPagePanel>(reader).Single();
                    await WaitUntil(()=>panel.RealizedContent.Any()&&panel.ContentAt(0)==null,"recycle TIFF pages");
                    check(panel.Count==ReaderFixtures.PageCount&&panel.RealizedContent.Count()<8,"bounded TIFF cache "+preview);
                }else if(path==log||path==binary)
                    check(path==log?reader is LargeTextView:Visuals<LargeTextView>(reader).Any(),"virtual reader "+ext+" "+preview);
                else if(reader is OfficeView)
                {
                    var panel=Visuals<ContinuousPagePanel>(reader).Single();
                    await WaitUntil(()=>panel.RealizedContent.Any()&&panel.ContentAt(0)==null,"realize later Office pages "+path);
                    check(panel.Count==ReaderFixtures.PageCount&&panel.RealizedContent.Count()<8,"bounded Office pages "+ext+" "+preview);
                    if(ext is ".docx" or ".odt")
                        check(panel.RealizedContent.OfType<DocumentPageView>().Any(page=>page.PageNumber>=4&&page.DocumentPaginator!=null),
                            "flow document paginated after scroll "+ext+" "+preview);
                }
                else if(reader is BookView)
                {
                    var strip=Visuals<BookStrip>(reader).Single();
                    await WaitUntil(()=>strip.Current>=4&&(ext==".cbz"
                        ? Visuals<Image>(strip).Any(page=>page.Source!=null) : strip.CurrentDocument!=null),
                        "realize later book pages "+path);
                    check(strip.Current<ReaderFixtures.PageCount,"active book page follows scroll "+ext+" "+preview);
                }
                else
                {
                    check(reader is PdfView,"document reader "+ext+" "+preview);
                    var panel=Visuals<PdfContinuousPanel>(reader).Single();
                    await WaitUntil(()=>panel.Children.Count>0&&panel.PageAt(ReaderOffset(scroll))>0,"realize later PDF pages");
                    check(panel.Count==ReaderFixtures.PageCount&&panel.Children.Count<8,"bounded PDF pages "+preview);
                }
                check(ReaderOffset(scroll)>0&&ReaderOffset(scroll)<ReaderScrollableHeight(scroll),"continuous position "+ext+" "+preview);
                if(!preview && ext==".docx")await CheckGlassRail(window,check);
                if(ext is ".pdf" or ".docx" or ".pptx")await shot(window,ext[1..]+(preview?"-preview":"-editor"));
            }
            if(preview){window.Dismiss();await WaitUntil(()=>app.Quick==null,"dismiss after scroll");}
        }

        double originalWidth=editor.Width;
        foreach(string key in new[]{"liquid","windows","minimal"}){
            app.Update(app.Settings with {theme=key});
            editor.Width=595;
            await Task.Delay(350);
            var rail=Visuals<CommandRail>(editor).First(r=>r.IsVisible);
            check(rail.ActualHeight is > 24 and < 64,"single command row "+key);
            check(editor.TestSelectedVisible(),"active tab visible "+key);
            if(rail.Overflow){
                rail.Shift(500);
                await WaitUntil(()=>rail.Offset>0,"reveal overflow "+key);
                rail.Shift(-500);
                await WaitUntil(()=>rail.Offset<1,"return to first tool "+key);
            }
            await shot(editor,key+"-compact");
            editor.TestMarkup();
            await Task.Delay(260);
            check(rail.ActualHeight<105,"bounded markup rows "+key);
            if(rail.Overflow){
                rail.Shift(760);
                await WaitUntil(()=>rail.Offset>1,"tools overflow "+key);
                await shot(editor,key+"-markup");
                rail.Shift(-760);
                await WaitUntil(()=>rail.Offset<1,"tools restore "+key);
            }
            editor.TestMarkup();
            editor.Width=originalWidth;
            await Task.Delay(230);
            await shot(editor,key+"-expanded");
            check(editor.TestSelectedVisible(),"expanded active tab visible "+key);
        }
        app.Update(app.Settings with {theme="liquid"});
    }
}
#endif
