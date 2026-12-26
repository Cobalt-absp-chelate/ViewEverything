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

internal static class Smoke
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool PrintWindow(nint hwnd,nint dc,int flags);
    internal static async Task Run(Desktop app,string folder)
    {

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
            using var bmp=new System.Drawing.Bitmap((int)(w.ActualWidth*dpi.DpiScaleX),(int)(w.ActualHeight*dpi.DpiScaleY));
            using(var surface=System.Drawing.Graphics.FromImage(bmp)){
                var dc=surface.GetHdc();
                try{if(!PrintWindow(new System.Windows.Interop.WindowInteropHelper(w).Handle,dc,2))throw new IOException("窗口捕获失败");}
                finally{surface.ReleaseHdc(dc);}
            }
            bmp.Save(Path.Combine(folder,name+".png"),System.Drawing.Imaging.ImageFormat.Png);
            Log(name+" "+Environment.WorkingSet/1048576+" MiB");
        }
        try{
            app.Update(app.Settings with {theme="minimal"});var w=app.NewWindow();w.Raise();
            await Shot(w,"home");
            app.Update(app.Settings with{theme="liquid"});await Shot(w,"home-glass");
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
            var second=w.Detach(d,false);
            Check(second.CurrentFile==d&&w.Documents.Count==1&&app.Editors.Count==2,"detach");
            w.MergeAll();
            Check(w.Documents.Count==2&&app.Editors.Count==1&&editor.Editor.Text=="草稿测试","merge with unsaved edits");
            foreach(var key in new[]{"minimal","windows","liquid"}){
                app.Update(app.Settings with{theme=key});
                await Shot(w,key);
                w.ShowSettings();await Shot(w,key+"-settings");
                w.TestHide();
                Check(editor.Editor.Text=="草稿测试"&&d.Dirty,"preserve editor "+key);
            }
            var sampleDir=Path.Combine(folder,"fixtures");
            if(Directory.Exists(sampleDir)){
                foreach(var sample in Directory.GetFiles(sampleDir).Order()){
                    w.Add(sample);await Task.Delay(450);await Shot(w,Path.GetFileName(sample));
                    Check(w.CurrentFile!.View is not FailureView,Path.GetFileName(sample));
                }
            }
            app.Preview([md,text],new System.Drawing.Rectangle(140,140,48,48));
            await Task.Delay(460);var quick=app.Quick!;await Shot(quick,"quick");
            quick.Step(1);await Task.Delay(280);
            Check(quick.CurrentFile?.Path==text&&app.Quick==quick,"single preview navigation");
            quick.Dismiss();await Task.Delay(440);Check(app.Quick==null,"close preview");
            Log("OK");
        }catch(Exception ex){Log(ex.ToString());}
        finally{foreach(var w in app.Editors.ToArray())w.ForceClose();app.Quick?.ForceClose();app.Shutdown();}
    }
}
internal sealed partial class Workspace {internal void TestHide()=>HideSettings();}
#endif
