using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Win32;
using Drawing=System.Drawing;
using Forms=System.Windows.Forms;

namespace ViewEverything.Native;

internal enum ViewMode { Auto, Text, Hex }

internal sealed class Document : IDisposable
{
    internal string Path {get;}
    IDocumentView? primary;
    LargeTextView? raw;
    internal ViewMode Mode {get;private set;}
    internal IDocumentView? View=>raw??primary;
    internal IDocumentView? SaveTarget=>primary;
    internal string Format {get;set;}="";
    internal string Name=>System.IO.Path.GetFileName(Path);
    internal bool Dirty=>primary?.IsDirty==true;
    internal Workspace Owner;
    internal DateTime LastUse;
    internal Document(Workspace owner,string path){Path=path;Owner=owner;}
    internal FrameworkElement Activate()
    {
        LastUse=DateTime.UtcNow;
        if(Mode!=ViewMode.Auto)
            return raw??=new LargeTextView(Path,true,forceHex:Mode==ViewMode.Hex,forceText:Mode==ViewMode.Text);
        if(primary==null){
            try{
                if(Format.Length==0)Format=FileProbe.Detect(Path);
                primary=Readers.Create(Path,Owner.IsQuick&&!Owner.QuickEditing,Format);
            }
            catch(Exception e){primary=new FailureView(Path,e);}
            primary.DirtyChanged+=Update;
        }
        return (FrameworkElement)primary;
    }
    void Update(object? sender,EventArgs e)=>Owner.RefreshTabs();
    internal void SetMode(ViewMode mode){
        raw?.Dispose();raw=null;
        Mode=mode;
    }
    public void Dispose(){
        raw?.Dispose();raw=null;
        if(primary!=null){primary.DirtyChanged-=Update;primary.Dispose();primary=null;}
        Format="";
    }
}
internal sealed class FailureView:DocumentView
{
    internal FailureView(string path,Exception ex):base(path,true){
        Layout.Children.Add(new TextBlock{Text=ex.Message,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(36),HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center});
    }
}

internal sealed partial class Workspace : Window
{
    internal List<Document> Documents {get;}=new();
    internal Document? CurrentFile {get;private set;}
    internal readonly bool IsQuick;
    internal bool QuickEditing {get;private set;}
    Desktop App=>Desktop.Instance;
    readonly Grid root=new(){ClipToBounds=true};
    readonly Grid scene=new();
    readonly Grid shell=new();
    readonly Border host=new(){ClipToBounds=true};
    readonly List<GlassPanel> lenses=new();
    readonly DispatcherTimer slideTimer=new(){Interval=TimeSpan.FromSeconds(3.5)};
    readonly DispatcherTimer idle=new(){Interval=TimeSpan.FromSeconds(35)};
    readonly Dictionary<Document,Border> tabBodies=new();
    StackPanel? tabs;
    Border? settings;
    TextBlock? heading;
    ScrollViewer? tabScroll;
    bool forced,closing,closeStarted,fullscreen,gridVisible;
    internal bool IsClosing=>closing;
    internal bool CanReturnToHome=>!IsQuick && !closing && !fullscreen && settings==null && IsEnabled && IsActive &&
        WindowState==WindowState.Normal && CurrentFile==null && Documents.Count==0 && Mouse.Captured==null;
    Drawing.Rectangle origin;
    Rect normal;
    WindowState beforeFull;
    string[]? selectedFiles;
    string[]? directory;
    int sequence;
    const string DragId="ViewEverything.Native.Tab";
    static Document? dragging;
    [DllImport("user32.dll")]static extern bool SetForegroundWindow(nint handle);
    [DllImport("user32.dll")]static extern nint WindowFromPoint(Drawing.Point point);
    [DllImport("user32.dll")]static extern nint GetAncestor(nint window,uint flags);
    [DllImport("dwmapi.dll")]static extern int DwmSetWindowAttribute(nint h,int key,ref int value,int size);

    internal Workspace(bool quick,bool openingFile=false)
    {
        IsQuick=quick;
        Title=quick?"快速预览":"ViewEverything";
        WindowStyle=WindowStyle.None;
        ResizeMode=ResizeMode.CanResize;
        SourceInitialized+=(_,_)=>SetupFrame();
        WindowChrome.SetWindowChrome(this,new WindowChrome{CaptionHeight=0,ResizeBorderThickness=new Thickness(7),GlassFrameThickness=new Thickness(0),CornerRadius=new CornerRadius(0),UseAeroCaptionButtons=false});
        ShowInTaskbar=!quick;
        FontFamily=new FontFamily("Segoe UI Variable Text, Microsoft YaHei UI, Segoe UI");
        FontSize=14;
        TextOptions.SetTextFormattingMode(this,TextFormattingMode.Display);
        UseLayoutRounding=true;SnapsToDevicePixels=true;
        var area=SystemParameters.WorkArea;
        Width=Math.Min(1130,area.Width*.89);Height=Math.Min(754,area.Height*.89);
        Left=area.Left+(area.Width-Width)/2+App.Editors.Count%6*16;
        Top=area.Top+(area.Height-Height)/2+App.Editors.Count%6*14;
        MinWidth=quick?90:580;MinHeight=quick?64:390;
        Content=root;
        SizeChanged+=(_,e)=>{
            if(e.WidthChanged){
                ArrangeCommands();
                if(VerticalTabs&&!fullscreen&&CurrentFile!=null&&(e.PreviousSize.Width<780)!=(e.NewSize.Width<780))
                    Dispatcher.BeginInvoke(DispatcherPriority.Loaded,()=>{if(IsVisible)RefreshTheme(true);});
                if(IsQuick && !closing && !fullscreen && (e.PreviousSize.Width<655)!=(e.NewSize.Width<655))
                    Dispatcher.BeginInvoke(DispatcherPriority.Loaded,RefreshQuickHeader);
            }
            if(settings!=null && settings.Child is FrameworkElement sheet){
                sheet.MaxWidth=Math.Max(200,ActualWidth-32);
                sheet.MaxHeight=Math.Max(150,ActualHeight-42);
            }
        };
        AllowDrop=true;
        PreviewDragOver+=OnDrag;
        PreviewDragLeave+=(_,e)=>{
            var p=e.GetPosition(root);
            if(!new Rect(root.RenderSize).Contains(p))ClearDrop();
        };
        Deactivated+=(_,_)=>ClearDrop();
        PreviewDrop+=OnDrop;
        PreviewKeyDown+=Keys;

        Closed+=(_,_)=>{
            dismissDeadline.Stop();StopGeometry();ReleaseCommands();recognition?.Cancel();idle.Stop();slideTimer.Stop();host.Child=null;
            foreach(var d in Documents)d.Dispose();Documents.Clear();
        };
        slideTimer.Tick+=(_,_)=>Step(1);
        idle.Tick+=(_,_)=>TrimIdle();
        if(quick)return;
        idle.Start();
        if(!openingFile)RefreshTheme(true);
    }

    internal void Raise()
    {
        if(closing)return;
        if(!IsVisible)Show();
        if(WindowState==WindowState.Minimized)WindowState=WindowState.Normal;
        Activate();SetForegroundWindow(new WindowInteropHelper(this).Handle);
    }

    internal Document? FindFile(string path)=>Documents.FirstOrDefault(f=>string.Equals(f.Path,path,StringComparison.OrdinalIgnoreCase));
    internal void Add(string path) => Select(QueueFile(path));
    internal Document QueueFile(string path)
    {
        var d=new Document(this,path);
        Documents.Add(d);
        return d;
    }
    internal void Select(Document d)
    {
        if(!Documents.Contains(d))return;
        if(settings!=null&&CurrentFile!=d)HideSettings();
        if(CurrentFile==d&&host.Child!=null){RefreshTabs();return;}
        ReleaseCommands();
        var previous=CurrentFile;
        CurrentFile=d;
        host.Child=d.Activate();
        SetRenderMode();
        if(previous!=d){
            RefreshTheme(true);
            if(IsVisible && !gpuActive)Theme.Reveal(host);
            TrimIdle();
        }
        else RefreshTabs();
    }
    void TrimIdle()
    {
        if(IsQuick)return;
        var total=GC.GetGCMemoryInfo();
        var low=total.MemoryLoadBytes>total.HighMemoryLoadThresholdBytes*.8;
        int warm=low?0:2;
        long remaining=48L*1024*1024;
        foreach(var d in Documents.Where(x=>x!=CurrentFile&&x.View!=null&&!x.Dirty).OrderByDescending(x=>x.LastUse)){
            long bytes=d.View switch{
                ImageView image=>image.CacheBytes,
                ModelView model=>model.CacheBytes,
                _=>0
            };
            if(warm--<=0||bytes>remaining||DateTime.UtcNow-d.LastUse>TimeSpan.FromMinutes(2)||new FileInfo(d.Path) is {Exists:true,Length:>16777216})d.Dispose();
            else remaining-=bytes;
        }
    }
    internal bool CanClose()=>Documents.All(Confirm);
    bool Confirm(Document d)
    {
        if(!d.Dirty)return true;
        Select(d);
        return MessageBox.Show(this,$"放弃对“{d.Name}”的更改？","未保存的更改",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes;
    }
    protected override void OnClosing(CancelEventArgs e)
    {
        closeStarted=closing=true;
        if(!forced&&!CanClose())e.Cancel=true;
        base.OnClosing(e);
        dismissDeadline.Stop();
        if(e.Cancel){closeStarted=closing=forced=false;root.IsHitTestVisible=true;return;}
        StopGeometry();
        sequence++;
        slideTimer.Stop();
    }
    internal void ForceClose()
    {
        if(closeStarted)return;
        closeStarted=closing=forced=true;
        Close();
    }
    internal void CloseFile(Document d)
    {
        if(!Confirm(d))return;
        Remove(d,false);d.Dispose();
        if(Documents.Count==0)App.ReleaseWhenIdle();
    }
    void Remove(Document d,bool transfer)
    {
        int index=Documents.IndexOf(d);if(index<0)return;
        Documents.RemoveAt(index);
        if(d==CurrentFile){
            ReleaseCommands();host.Child=null;CurrentFile=null;
            if(Documents.Count>0)Select(Documents[Math.Min(index,Documents.Count-1)]);
            else if(transfer){ForceClose();return;}
            else RefreshTheme(true);
        }
        else if(Documents.Count==1 && !Theme.Fluent && tabs?.Orientation==Orientation.Horizontal)RefreshTheme(true);
        else RefreshTabs();
    }
    internal void MoveHere(Document d,int index=-1)
    {
        var old=d.Owner;
        if(old==this){
            if(index<0)index=Documents.Count;
            if(Documents.IndexOf(d)<index)index--;
            Documents.Remove(d);
        }else{
            old.Remove(d,true);
            d.Owner=this;
        }
        Documents.Insert(index<0?Documents.Count:Math.Clamp(index,0,Documents.Count),d);
        Select(d);Raise();
    }
    internal void MergeAll()
    {
        var chosen=CurrentFile;
        foreach(var d in App.Editors.Where(w=>w!=this).SelectMany(w=>w.Documents).ToArray())MoveHere(d);
        if(chosen!=null)Select(chosen);
    }
    internal Workspace Detach(Document d,bool pointer)
    {
        var w=App.NewWindow();
        if(pointer){
            var p=Forms.Cursor.Position;
            var area=Forms.Screen.FromPoint(p).WorkingArea;
            var scale=VisualTreeHelper.GetDpi(this);
            w.Left=Math.Clamp((double)p.X-135,area.Left,Math.Max(area.Left,area.Right-360))/scale.DpiScaleX;
            w.Top=Math.Clamp((double)p.Y-25,area.Top,Math.Max(area.Top,area.Bottom-200))/scale.DpiScaleY;
        }
        w.MoveHere(d);return w;
    }
    void OnDrag(object sender,DragEventArgs e)
    {
        if(IsQuick||settings!=null)return;
        if(dragging!=null&&e.Data.GetDataPresent(DragId)){
            e.Effects=DragDropEffects.Move;
            LocateDrop(e.GetPosition(root),true);
        }else if(e.Data.GetDataPresent(DataFormats.FileDrop)){
            e.Effects=DragDropEffects.Copy;
            ShowFileDrop();
        }
        else return;
        e.Handled=true;
    }
    void OnDrop(object sender,DragEventArgs e)
    {
        if(IsQuick||settings!=null)return;
        if(dragging is {} d&&e.Data.GetDataPresent(DragId)){
            int index=LocateDrop(e.GetPosition(root),false);
            ClearDrop();
            e.Effects=DragDropEffects.Move;e.Handled=true;
            Dispatcher.BeginInvoke(()=>MoveHere(d,index));
        }else if(e.Data.GetData(DataFormats.FileDrop) is string[] paths){
            ClearDrop();e.Handled=true;App.Open(paths,this);
        }
    }

    void TrackDrag(Border tab,Document d)
    {
        Point? start=null;
        tab.PreviewMouseLeftButtonDown+=(_,e)=>{start=e.GetPosition(tab);};
        tab.MouseLeftButtonDown+=(_,e)=>e.Handled=true;
        tab.MouseLeftButtonUp+=(_,_)=>{if(start!=null)Select(d);start=null;};
        tab.MouseDown+=(_,e)=>{if(e.ChangedButton==MouseButton.Middle){e.Handled=true;CloseFile(d);}};
        tab.MouseMove+=(_,e)=>{
            if(start==null||e.LeftButton!=MouseButtonState.Pressed||dragging!=null)return;
            if((e.GetPosition(tab)-start.Value).Length<7)return;
            start=null;dragging=d;
            var cancel=false;
            void Continue(object sender,QueryContinueDragEventArgs args){if(args.EscapePressed)cancel=true;}
            tab.QueryContinueDrag+=Continue;
            try{
                var result=DragDrop.DoDragDrop(tab,new DataObject(DragId,d.Path),DragDropEffects.Move);
                if(result==DragDropEffects.None&&!cancel&&d.Owner==this){
                    nint window=GetAncestor(WindowFromPoint(Forms.Cursor.Position),2);
                    var target=App.Editors.FirstOrDefault(w=>new WindowInteropHelper(w).Handle==window);
                    if(target!=null)target.MoveHere(d);
                    else Detach(d,true);
                }
            }finally{
                dragging=null;tab.QueryContinueDrag-=Continue;
                foreach(var window in App.Editors)window.ClearDrop();
            }
        };
    }

    internal void ShowQuick(string[] paths,Drawing.Rectangle source)=>ShowPreviewWindow(paths,source);
    internal void SwitchView(ViewMode mode)
    {
        if(closing || CurrentFile is not {} doc || doc.Mode==mode)return;
        slideTimer.Stop();sequence++;
        ReleaseCommands();host.Child=null;
        doc.SetMode(mode);
        host.Child=doc.Activate();
        SetRenderMode();
        RefreshTheme(true);
        if(Theme.Motion)Theme.Reveal(host);
    }
    internal void QuickEdit()=>QuickAction(null);
    internal void QuickAction(bool? rotateRight)
    {
        if(CurrentFile is not {} doc || !IsQuick || !Confirm(doc))return;
        slideTimer.Stop();
        sequence++;
        QuickEditing=!QuickEditing;
        initialSizeFixed=false;latestSize=null;
        ReleaseCommands();host.Child=null;doc.Dispose();
        host.Child=doc.Activate();
        SetRenderMode();
        if(QuickEditing){
            if(doc.View is ImageView image)image.StartQuickAction(rotateRight);
            if(doc.View is MediaView media)media.BeginTrimming();
        }
        RefreshTheme(true);
    }
    void Promote()
    {
        if(!IsQuick || closing || CurrentFile is not {} doc)return;
        if(!File.Exists(doc.Path) && !QuickEditing)return;
        slideTimer.Stop();sequence++;
        App.CancelPendingPreview();
        if(QuickEditing){
            var editor=App.ActiveEditor??App.NewWindow();
            if(editor.FindFile(doc.Path)!=null)editor=App.NewWindow();
            editor.MoveHere(doc);
            App.Remember(doc.Path);App.PersistRecent();
            return;
        }
        string? folder=(doc.SaveTarget as ArchiveView)?.CurrentFolder;
        var mode=doc.Mode;
        ForceClose();
        App.Open([doc.Path]);
        if(App.ActiveEditor is {} target && target.CurrentFile?.Path==doc.Path){
            if(folder!=null && target.CurrentFile.SaveTarget is ArchiveView archive)archive.Navigate(folder);
            if(mode!=ViewMode.Auto)target.SwitchView(mode);
        }
    }

    void ShowOne(string path,string format="")
    {
        if(closing || !File.Exists(path))return;
        sequence++;
        if(CurrentFile is {} old&&!Confirm(old)){slideTimer.Stop();return;}
        QuickEditing=false;
        ReleaseCommands();
        latestSize=null;userSized=false;initialSizeFixed=false;
        host.Child=null;CurrentFile=null;
        foreach(var d in Documents)d.Dispose();
        Documents.Clear();
        var next=QueueFile(path);
        next.Format=format;
        Select(next);
        if(IsVisible&&!fullscreen&&WindowState==WindowState.Normal){
            var known=InitialSize();
            if(known!=null || !NeedsSize()){
                AnimateBounds(DesiredFrame(known),125);
                if(waitingForSize)RevealFrame();
            }
        }
    }
    int pendingSteps;
    bool navigating;
    internal void Step(int direction)
    {
        if(!IsQuick || CurrentFile==null || closing)return;
        pendingSteps+=direction;
        if(!navigating)_=Navigate();
    }

    async Task Navigate()
    {
        navigating=true;
        var seq=sequence;
        var path=CurrentFile!.Path;
        try{
            // One directory scan and one reader activation for a burst of key presses.
            if(selectedFiles==null && directory==null){
                var folder=Path.GetDirectoryName(path)!;
                directory=await Task.Run(()=>Directory.EnumerateFiles(folder, "*",
                    new EnumerationOptions{IgnoreInaccessible=true,AttributesToSkip=FileAttributes.Hidden|FileAttributes.System})
                    .Order(StringComparer.Create(System.Globalization.CultureInfo.CurrentCulture,
                        System.Globalization.CompareOptions.NumericOrdering|System.Globalization.CompareOptions.IgnoreCase)).ToArray());
            }
            await Dispatcher.Yield(DispatcherPriority.Background);
            var ordered=selectedFiles??directory!;
            if(closing || seq!=sequence || ordered.Length==0 || pendingSteps==0)return;
            int index=Array.FindIndex(ordered,p=>string.Equals(path,p,StringComparison.OrdinalIgnoreCase));
            while(!closing && seq==sequence && pendingSteps!=0){
                int steps=pendingSteps;
                var found=await Task.Run(()=>{
                    int stride=Math.Sign(steps);
                    int start=(index+steps%ordered.Length+2*ordered.Length)%ordered.Length;
                    for(int j=0;j<ordered.Length;j++){
                        var next=ordered[(start+stride*j+ordered.Length)%ordered.Length];
                        if(!File.Exists(next))continue;
                        if(string.Equals(path,next,StringComparison.OrdinalIgnoreCase))break;
                        try{return (Path:next,Format:FileProbe.Detect(next));}
                        catch(Exception e) when(e is not OutOfMemoryException){return (Path:next,Format:"");}
                    }
                    return (Path:"",Format:"");
                });
                if(steps!=pendingSteps)continue;
                if(!closing && seq==sequence && found.Path.Length>0)ShowOne(found.Path,found.Format);
                return;
            }
        }catch(Exception error) when(error is IOException or UnauthorizedAccessException or ArgumentException){
            slideTimer.Stop();
        }finally{navigating=false;pendingSteps=0;}
    }

    internal void ReopenAfterClose()
    {
        if(CurrentFile is not {} doc)return;
        var paths=selectedFiles==null ? [doc.Path] :
            new[]{doc.Path}.Concat(selectedFiles.Where(p=>p!=doc.Path)).ToArray();
        App.Preview(paths,origin);
    }

    internal void Dismiss()
    {
        if(closing)return;
        if(!IsQuick){Close();return;}
        if(!CanClose())return;
        closing=true;sequence++;slideTimer.Stop();
        root.IsHitTestVisible=false;
        dismissDeadline.Start();
        if(waitingForSize || !Theme.Motion || WindowState==WindowState.Minimized){FinishDismiss();return;}
        if(fullscreen)FullScreen();
        if(WindowState!=WindowState.Normal)WindowState=WindowState.Normal;
        MinWidth=90;MinHeight=64;
        if(!closeStarted && IsVisible)AnimateBounds(origin,108);
    }
    internal void ToggleMediaFullscreen()=>FullScreen();
    void FullScreen()
    {
        StopGeometry();
        if(!fullscreen){
            beforeFull=WindowState;WindowState=WindowState.Normal;
            normal=new Rect(Left,Top,Width,Height);
            var r=Forms.Screen.FromHandle(new WindowInteropHelper(this).Handle).Bounds;
            var dpi=VisualTreeHelper.GetDpi(this);
            Left=r.X/dpi.DpiScaleX;Top=r.Y/dpi.DpiScaleY;Width=r.Width/dpi.DpiScaleX;Height=r.Height/dpi.DpiScaleY;
            fullscreen=true;
        }else{
            Left=normal.X;Top=normal.Y;Width=normal.Width;Height=normal.Height;
            WindowState=beforeFull;fullscreen=false;
        }
        RefreshTheme(true);
    }
    void Pick(bool split=false)
    {
        var dlg=new OpenFileDialog{Multiselect=true,Title="打开文件"};
        if(dlg.ShowDialog(this)==true)App.Open(dlg.FileNames,this,split?true:null);
    }
    void Keys(object sender,KeyEventArgs e)
    {
        if(closing){e.Handled=true;return;}
        if(e.Key==Key.Escape){
            if(settings!=null)HideSettings();
            else if(gridVisible)ToggleGallery();
            else if(fullscreen)FullScreen();
            else if(IsQuick)Dismiss();
            else return;
            e.Handled=true;return;
        }
        if(settings!=null)return;
        if(Keyboard.Modifiers==ModifierKeys.Control && e.Key==Key.Enter && CurrentFile!=null){
            ToggleGallery();e.Handled=true;return;
        }
        if(Keyboard.Modifiers==(ModifierKeys.Control|ModifierKeys.Shift)&&e.Key==Key.T && CurrentFile?.View is ImageView or PdfView){
            _=RecognizeAsync();e.Handled=true;return;
        }
        if(e.Key==Key.F11){FullScreen();e.Handled=true;return;}
        if(IsQuick){
            if(e.Key is Key.Left or Key.Right&&!QuickEditing&&Keyboard.FocusedElement is not TextBox {IsReadOnly:false}){Step(e.Key==Key.Left?-1:1);e.Handled=true;}
            if(e.Key==Key.Enter&&CurrentFile!=null&&!QuickEditing&&Keyboard.FocusedElement is not TextBoxBase){Promote();e.Handled=true;}
            return;
        }
        if(!Keyboard.Modifiers.HasFlag(ModifierKeys.Control))return;
        var shift=Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        switch(e.Key){
            case Key.O:Pick(shift);break;
            case Key.N:App.NewWindow().Raise();break;
            case Key.W:if(CurrentFile!=null)CloseFile(CurrentFile);else Close();break;
            case Key.S:if(CurrentFile?.SaveTarget is {} v)_=v.SaveAsAsync();break;
            case Key.I:FileInfoPanel();break;
            case Key.OemComma:ShowSettings();break;
            case Key.Tab:if(CurrentFile!=null)Select(Documents[(Documents.IndexOf(CurrentFile)+(shift?-1:1)+Documents.Count)%Documents.Count]);break;
            default:return;
        }
        e.Handled=true;
    }
}
