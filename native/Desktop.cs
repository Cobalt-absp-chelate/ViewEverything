using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Forms=System.Windows.Forms;
using Drawing=System.Drawing;

namespace ViewEverything.Native;

internal record Preferences(string theme="liquid",int transparency=65,string shortcut="Space",bool enabled=true,
    bool separate=false,bool motion=true,bool remember=true,bool compact=false,bool sidebar=true,double fontSize=16);

internal sealed class Desktop : Application
{
    internal static string Home=>Bootstrap.Home;
    static string Pipe=>Bootstrap.Pipe;
    static readonly string Config=Path.Combine(Home,"settings.json");
    static readonly string RecentFile=Path.Combine(Home,"recent.json");
    internal static Desktop Instance=>(Desktop)Current;
    internal Preferences Settings {get;private set;}=new();
    internal List<string> Recent {get;}=new();
    internal List<Workspace> Editors {get;}=new();
    internal Workspace? ActiveEditor {get;set;}
    internal Workspace? Quick {get;private set;}
    (string[] Paths, Drawing.Rectangle Origin)? pendingPreview;
    readonly CancellationTokenSource stop=new();
    Forms.NotifyIcon? tray;
    Peek? peek;
    bool exiting,themeReady;
    DispatcherTimer? idleRelease;
    DispatcherTimer? standby;

    void PrepareWindow()
    {
        idleRelease?.Stop();
        standby?.Stop();
        if(themeReady)return;
        Theme.Apply(Settings);
        themeReady=true;
    }

    bool HasReaders=>Quick!=null || pendingPreview!=null || Editors.Any(window=>window.Documents.Count>0);

    internal void ReleaseWhenIdle()
    {
        if(exiting || HasReaders)return;
        if(idleRelease==null){
            idleRelease=new DispatcherTimer(DispatcherPriority.ApplicationIdle){Interval=TimeSpan.FromMilliseconds(1200)};
            idleRelease.Tick+=(_,_)=>{
                idleRelease.Stop();
                if(exiting || HasReaders)return;
                // After the last reader closes, return its large managed buffers
                // and allow WIC / Direct3D finalizers to release their resources.
                ModelView.ClearMeshCache();
                GC.Collect(GC.MaxGeneration,GCCollectionMode.Aggressive,true,true);
            };
        }
        idleRelease.Stop();
        idleRelease.Start();
        if(Editors.Count>1 || !Settings.enabled || peek==null)return;
        if(standby==null){
            standby=new DispatcherTimer(DispatcherPriority.ApplicationIdle){Interval=TimeSpan.FromSeconds(15)};
            standby.Tick+=(_,_)=>{
                standby.Stop();
                if(exiting||HasReaders||Editors.Count>1||!Settings.enabled||Dispatcher.HasShutdownStarted)return;
                string command="--tray --resume";
                if(Editors.Count==1){
                    var home=Editors[0];
                    if(!home.CanReturnToHome)return;
                    var rect=home.PixelBounds;
                    command=$"--home {rect.X} {rect.Y} {rect.Width} {rect.Height}";
                }
                // The graphics device lives for the lifetime of the WPF process.
                // Only retire after all readers close. Preserve a single blank home window.
                try{
                    using var next=Process.Start(new ProcessStartInfo(Environment.ProcessPath!,command){
                        UseShellExecute=false,CreateNoWindow=true
                    });
                    if(next==null)return;
                    exiting=true;
                    Shutdown();
                }catch(System.ComponentModel.Win32Exception){ /* keep the existing tray active */ }
            };
        }
        standby.Stop();
        standby.Start();
    }

    internal static void RunReader(Launch request)
    {
        var app=new Desktop {ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Startup+=(_,_)=>app.Start(request);
        app.Run();
    }

    void Start(Launch request)
    {
        try {
            if(File.Exists(Config)) Settings=JsonSerializer.Deserialize<Preferences>(File.ReadAllText(Config))??new();
            if(Settings.remember&&File.Exists(RecentFile)) Recent.AddRange(JsonSerializer.Deserialize<string[]>(File.ReadAllText(RecentFile))??[]);
        } catch(Exception e) when(e is IOException or JsonException){ }
        if(request.FromTray && !Settings.enabled)Settings=Settings with {enabled=true};
        PrepareWindow();
#if DEBUG
        if(Environment.GetEnvironmentVariable("VE_NATIVE_TEST") is string folder){
            if(Environment.GetEnvironmentVariable("VE_MEMORY_TEST") is string samples)_=Smoke.Memory(this,folder,samples);
            else _=Smoke.Run(this,folder);
            return;
        }
#endif
        _=Listen();
        if(request.Bounds is {} bounds){
            var window=NewWindow(request.Files.Length>0 && request.PreviewOrigin==null);
            window.RestoreHome(bounds,request.Maximized,request.FullScreen);
            if(request.Files.Length==0||request.PreviewOrigin!=null)window.Raise();
        }
        if(request.PreviewOrigin is {} origin)Preview(request.Files,origin);
        else if(request.Files.Length>0 || request.Bounds==null)Open(request.Files,separate:request.Split?true:null);
        if(request.Settings)ActiveEditor?.ShowSettings();
        if(request.NewWindow)NewWindow().Raise();
        Dispatcher.BeginInvoke(DispatcherPriority.Background,StartTray);
    }

    void StartTray()
    {
        if(exiting||Dispatcher.HasShutdownStarted)return;
        peek=new Peek(Preview,TogglePreview,()=>pendingPreview!=null || Quick is {IsVisible:true, IsClosing:false}, hwnd=>Quick?.IsPreviewTarget(hwnd)==true);
        peek.Configure(Settings.enabled?Settings.shortcut:"");
        var menu=new Forms.ContextMenuStrip();
        menu.Items.Add("打开 ViewEverything",null,(_,_)=>Open([]));
        menu.Items.Add("新建窗口",null,(_,_)=>NewWindow().Show());
        menu.Items.Add("设置",null,(_,_)=>{Open([]);ActiveEditor?.ShowSettings();});
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("退出",null,(_,_)=>Quit());
        tray=new Forms.NotifyIcon {Visible=true,Icon=Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!),Text="ViewEverything",ContextMenuStrip=menu};
        tray.DoubleClick+=(_,_)=>Open([]);
    }

    async Task Listen()
    {
        while(!stop.IsCancellationRequested){
            try{
                await using var server=new NamedPipeServerStream(Pipe,PipeDirection.In,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(stop.Token).ConfigureAwait(false);
                var paths=await JsonSerializer.DeserializeAsync<string[]>(server,cancellationToken:stop.Token).ConfigureAwait(false);
                if(paths!=null)await Dispatcher.InvokeAsync(()=>Open(paths));
            }catch(OperationCanceledException){return;}
            catch(Exception e) when(e is IOException or JsonException){await Task.Delay(60);}
        }
    }

    internal Workspace NewWindow(bool openingFile=false)
    {
        PrepareWindow();
        var window=new Workspace(false,openingFile);
        Editors.Add(window);
        ActiveEditor=window;
        window.Activated+=(_,_)=>ActiveEditor=window;
        window.Closed+=(_,_)=>{
            Editors.Remove(window);
            if(ActiveEditor==window)ActiveEditor=Editors.LastOrDefault();
            if(!exiting&&Editors.Count==0&&!Settings.enabled)Shutdown();
            else ReleaseWhenIdle();
        };
        return window;
    }

    internal void Open(string[] files, Workspace? target=null, bool? separate=null)
    {
        pendingPreview=null;
        Quick?.Dismiss();
        var split=separate??Settings.separate;
        var current=target??ActiveEditor;
        if(files.Length==0){(current??NewWindow()).Raise();return;}
        // Build the tab list before activating the final file. A multi-select
        // must not decode every image, PDF and video on the way to that file.
        var known=new Dictionary<string,Document>(StringComparer.OrdinalIgnoreCase);
        foreach(var window in Editors)
            foreach(var document in window.Documents)known.TryAdd(document.Path,document);
        Document? last=null,queued=null;
        foreach(var path in files.Distinct(StringComparer.OrdinalIgnoreCase)){
            if(!File.Exists(path))continue;
            if(known.TryGetValue(path,out var found))last=found;
            else{
                if(current==null||split&&current.Documents.Count>0)current=NewWindow(openingFile:true);
                last=queued=current.QueueFile(path);
                Remember(path);
            }
            if(split){last.Owner.Select(last);last.Owner.Raise();}
        }
        if(!split&&last!=null){
            if(queued!=null&&queued.Owner!=last.Owner){
                queued.Owner.Select(queued);queued.Owner.Raise();
            }
            last.Owner.Select(last);last.Owner.Raise();
        }
        if(Editors.Count==0)NewWindow().Raise();
        PersistRecent();
    }

    internal void Remember(string path)
    {
        if(!Settings.remember)return;
        Recent.RemoveAll(p=>string.Equals(p,path,StringComparison.OrdinalIgnoreCase));
        Recent.Insert(0,path);
        if(Recent.Count>20)Recent.RemoveRange(20,Recent.Count-20);
    }
    internal void PersistRecent()
    {
        try{
            if(Recent.Count==0)File.Delete(RecentFile);
            else File.WriteAllText(RecentFile,JsonSerializer.Serialize(Recent));
        }catch(IOException){}
    }

    internal void CancelPendingPreview()=>pendingPreview=null;

    internal void TogglePreview()
    {
        if(pendingPreview!=null){pendingPreview=null;return;}
        if(Quick is {IsClosing:true} window)window.ReopenAfterClose();
        else Quick?.Dismiss();
    }

    internal void Preview(string[] paths,Drawing.Rectangle origin)
    {
        if(exiting || !Settings.enabled || Dispatcher.HasShutdownStarted || paths.Length==0 || !File.Exists(paths[0]))return;
        // Explorer can finish resolving a selection inside WPF's nested close loop.
        // Each preview owns its window until Closed, including the exit animation.
        if(Quick is {} previous){
            if(previous.IsClosing || !previous.IsVisible)pendingPreview=(paths,origin);
            return;
        }
        pendingPreview=null;
        PrepareWindow();
        var window=Quick=new Workspace(true);
        window.Closed+=(_,_)=>{
            if(Quick!=window)return;
            Quick=null;
            ReleaseWhenIdle();
            if(pendingPreview==null || exiting || Dispatcher.HasShutdownStarted)return;
            Dispatcher.BeginInvoke(DispatcherPriority.Background,()=>{
                if(Quick!=null || pendingPreview is not {} next)return;
                pendingPreview=null;
                Preview(next.Paths,next.Origin);
            });
        };
        window.ShowQuick(paths,origin);
    }

    internal void Update(Preferences next)
    {
        var redraw=next.theme!=Settings.theme||next.compact!=Settings.compact||next.sidebar!=Settings.sidebar;
        peek?.Configure(next.enabled?next.shortcut:"");
        Settings=next;
        if(!next.remember){Recent.Clear();PersistRecent();}
        if(!next.enabled){pendingPreview=null;Quick?.Dismiss();if(peek!=null&&Integration.Startup)Integration.SetStartup(false);}
        if(redraw && themeReady)Theme.Apply(next);
        foreach(var w in Editors.Append(Quick).OfType<Workspace>().ToArray())w.RefreshTheme(redraw);
        File.WriteAllText(Config,JsonSerializer.Serialize(next));
    }

    internal void Quit()
    {
        if(Editors.Any(w=>!w.CanClose())||Quick?.CanClose()==false)return;
        exiting=true;
        foreach(var w in Editors.ToArray())w.ForceClose();
        Quick?.ForceClose();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        idleRelease?.Stop();
        standby?.Stop();
        stop.Cancel();
        peek?.Dispose();
        if(tray!=null){tray.Visible=false;tray.Dispose();}
        base.OnExit(e);
    }
}
