#if DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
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
        for(int i=0;i<12;i++)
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
        var bounds=new System.Drawing.Rectangle(50,100,48,48);
        foreach(bool preview in new[]{false,true}){
            if(preview)app.Preview([log,binary,image],bounds);
            var window=preview?app.Quick!:editor;
            foreach(string path in new[]{log,binary,image}){
                if(!preview)window.Add(path);
                else if(path!=log)window.Step(1);
                await WaitUntil(()=>window.CurrentFile?.Path==path,"preview selection");
                var reader=(FrameworkElement)window.CurrentFile!.View!;
                ScrollViewer? scroll=null;
                await WaitUntil(()=> (scroll=Visuals<ScrollViewer>(reader)
                    .FirstOrDefault(s=>s.IsVisible&&s.ScrollableHeight>2500))!=null,"continuous layout "+path);
                await Task.Delay(270);
                scroll!.ScrollToVerticalOffset(scroll.ScrollableHeight*.72);
                await WaitUntil(()=>scroll.VerticalOffset>1600,"scroll past first screen "+path);
                if(path==image){
                    var panel=Visuals<ContinuousPagePanel>(reader).Single();
                    await WaitUntil(()=>panel.RealizedContent.Any()&&panel.ContentAt(0)==null,"recycle TIFF pages");
                    check(panel.Count==12&&panel.RealizedContent.Count()<8,"bounded TIFF cache "+preview);
                }else check(path==log?reader is LargeTextView:Visuals<LargeTextView>(reader).Any(),"virtual reader "+Path.GetExtension(path)+" "+preview);
                check(scroll.VerticalOffset>0&&scroll.VerticalOffset<scroll.ScrollableHeight,"continuous position "+preview);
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
