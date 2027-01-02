#if DEBUG
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace ViewEverything.Native;

internal static partial class Smoke
{
    internal static async Task Memory(Desktop app,string folder,string samples)
    {
        Directory.CreateDirectory(folder);
        string log=Path.Combine(folder,"memory.txt");
        File.WriteAllText(log,"");
        using var process=Process.GetCurrentProcess();
        var windows=new List<WeakReference>();
        var readers=new List<WeakReference>();
        void Mark(string step){
            process.Refresh();
            File.AppendAllText(log,$"{step}   WS {process.WorkingSet64>>20}   private {process.PrivateMemorySize64>>20}   peak {process.PeakWorkingSet64>>20}   heap {GC.GetTotalMemory(false)>>20}   committed {GC.GetGCMemoryInfo().TotalCommittedBytes>>20}   live {windows.Count(r=>r.IsAlive)}/{readers.Count(r=>r.IsAlive)}\n");
        }
        static async Task TestTiff(string file)
        {
            var doc=await ImageRaster.ReadAsync(file,".tiff",default);
            using var input=File.OpenRead(file);
            var original=new System.Windows.Media.Imaging.TiffBitmapDecoder(input,System.Windows.Media.Imaging.BitmapCreateOptions.IgnoreColorProfile,System.Windows.Media.Imaging.BitmapCacheOption.None);
            foreach(int n in new[]{0,1,doc.Pictures.Count-1,doc.Pictures.Count/2}){
                var bitmap=doc.Pictures[n].Bitmap;
                var pixel=new byte[4];
                bitmap.CopyPixels(new System.Windows.Int32Rect(0,0,1,1),pixel,4,0);
                var reference=new System.Windows.Media.Imaging.FormatConvertedBitmap(original.Frames[n],System.Windows.Media.PixelFormats.Bgra32,null,0);
                var expected=new byte[4];
                reference.CopyPixels(new System.Windows.Int32Rect(0,0,1,1),expected,4,0);
                if(!bitmap.IsFrozen || !pixel.SequenceEqual(expected))throw new Exception("TIFF page mismatch "+n);
            }
        }

        static async Task VerifyPixels(string file)
        {
            var picture=(await ImageRaster.ReadAsync(file,".jpg",default)).Pictures[0];
            var full=picture.Bitmap;
            using var input=File.OpenRead(file);
            var source=System.Windows.Media.Imaging.BitmapDecoder.Create(input,System.Windows.Media.Imaging.BitmapCreateOptions.IgnoreColorProfile,
                System.Windows.Media.Imaging.BitmapCacheOption.None).Frames[0];
            var reference=new System.Windows.Media.Imaging.FormatConvertedBitmap(source,System.Windows.Media.PixelFormats.Bgra32,null,0);
            if(full.PixelWidth!=source.PixelWidth || full.PixelHeight!=source.PixelHeight)throw new Exception("JPEG resolution changed");
            foreach(int row in new[]{0,source.PixelHeight/2,source.PixelHeight-1}){
                var area=new System.Windows.Int32Rect(0,row,full.PixelWidth,1);
                var actual=new byte[full.PixelWidth*4];var expected=new byte[actual.Length];
                full.CopyPixels(area,actual,actual.Length,0);reference.CopyPixels(area,expected,expected.Length,0);
                if(!actual.SequenceEqual(expected))throw new Exception("JPEG pixels changed");
            }
        }
        async Task Cycle(string file,int count)
        {
            var watch=new Stopwatch();
            for(int i=0;i<count;i++){
                watch.Restart();
                app.Preview([file],new System.Drawing.Rectangle(100,100,48,48));
                var win=app.Quick!;
                var first=win.PixelBounds;
                var view=win.CurrentFile!.View!;
                windows.Add(new(win));readers.Add(new(view));
                await WaitUntil(()=>view switch{
                    ImageView photo=>photo.TestReady,ModelView model=>model.TestProjectMesh,
                    TextView text=>text.Editor.Text.Length>0,_=>false
                },"open "+file);
                await Dispatcher.Yield(DispatcherPriority.Loaded);
                watch.Stop();
                await Task.Delay(130);
                if(win.PixelBounds!=first)throw new Exception($"Resized after opening {first} to {win.PixelBounds}");
                if(i==0||i==count-1)Mark($"{Path.GetExtension(file)} {i+1} {watch.ElapsedMilliseconds}ms");
                win.Dismiss();
                await WaitUntil(()=>app.Quick==null,"dismiss");
                await Task.Delay(45);
            }
            await Task.Delay(2000);
            Mark("closed "+Path.GetExtension(file));
        }
        try{
            var theme=Environment.GetEnvironmentVariable("VE_MEMORY_THEME")??"liquid";
            app.Update(app.Settings with{theme=theme});
            await Task.Delay(350);Mark("start");
            if(Environment.GetEnvironmentVariable("VE_SWITCH_BENCH")!=null){
                string logFile=Path.Combine(folder,"sample.txt");
                File.WriteAllText(logFile,"文档切换测试");
                var paths=new[]{logFile,Path.Combine(samples,"photo.jpg"),Path.Combine(samples,"model.3mf")};
                bool tabs=Environment.GetEnvironmentVariable("VE_TABS_BENCH")!=null;
                bool different=Environment.GetEnvironmentVariable("VE_DIFFERENT")!=null;
                if(different)paths=Enumerable.Range(0,6).SelectMany(i=>{
                    string text=Path.Combine(folder,$"note-{i}.txt");
                    File.WriteAllText(text,"文档切换测试 "+i);
                    return new[]{text,Path.Combine(samples,$"photo{i}.jpg"),Path.Combine(samples,$"model{i}.3mf")};
                }).ToArray();
                if(!tabs)app.Preview(paths,new System.Drawing.Rectangle(100,100,48,48));
                var win=tabs?app.NewWindow():app.Quick!;
                if(tabs)win.Raise();
                for(int i=0;i<18;i++){
                    var watch=Stopwatch.StartNew();
                    string path=paths[i%paths.Length];
                    if(tabs){
                        if(win.FindFile(path) is {} document)win.Select(document);else win.Add(path);
                    }else if(i>0)win.Step(1);
                    await WaitUntil(()=>win.CurrentFile?.Path==path && win.CurrentFile.View switch{
                        ImageView photo=>photo.TestReady,ModelView model=>model.TestProjectMesh,
                        TextView text=>text.Editor.Text.Length>0,_=>false
                    },"switch");
                    watch.Stop();
                    await Task.Delay(180);
                    Mark($"switch {i} {watch.ElapsedMilliseconds}ms");
                }
                if(tabs)win.ForceClose();else win.Dismiss();
                await WaitUntil(()=>app.Quick==null,"close");
                await Task.Delay(2000);Mark("after switches");
                await VerifyPixels(Path.Combine(samples,"photo.jpg"));
                File.AppendAllText(log,"OK\n");return;
            }
            var w=app.NewWindow();w.Raise();await Task.Delay(600);Mark("home");
            w.ForceClose();w=null!;
            string txt=Path.Combine(folder,"note.txt");File.WriteAllText(txt,"Hello 世界");
            await Cycle(txt,12);
            await Cycle(Path.Combine(samples,"photo.jpg"),4);
            await Cycle(Path.Combine(samples,"model.3mf"),3);
            await Task.Delay(2000);Mark("idle");
            if(File.Exists(Path.Combine(samples,"pages.tiff"))){
                string tif=Path.Combine(samples,"pages.tiff");
                await Cycle(tif,2);
                await TestTiff(tif);
                Mark("page checks");
            }
            GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
            await Task.Delay(500);Mark("diagnostic GC");
            if(windows.Any(w=>w.IsAlive)||readers.Any(r=>r.IsAlive))throw new Exception("closed preview still rooted");
            await VerifyPixels(Path.Combine(samples,"photo.jpg"));
            File.AppendAllText(log,"OK\n");
        }catch(Exception e){File.AppendAllText(log,e.ToString());}
        finally{app.Shutdown();}
    }
}
#endif
