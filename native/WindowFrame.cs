using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shell;
using System.Windows.Threading;
using Forms=System.Windows.Forms;
using Drawing=System.Drawing;

namespace ViewEverything.Native;

internal sealed partial class Workspace
{
    [DllImport("user32.dll")] static extern bool GetWindowRect(nint hwnd, out NativeBounds bounds);
    [DllImport("user32.dll")] static extern bool SetWindowPos(nint hwnd,nint insertAfter,int x,int y,int cx,int cy,uint flags);
    [DllImport("user32.dll")] static extern nint SendMessage(nint hwnd,int message,nint wParam,nint lParam);
    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(nint hwnd);
    [StructLayout(LayoutKind.Sequential)]
    struct NativeBounds {public int Left,Top,Right,Bottom;}
    const int DwmCloak=13;
    const int HitTest=0x84,EnterSizeMove=0x231,ExitSizeMove=0x232;
    nint hwnd;
    bool userSized,animating,waitingForSize,initialSizeFixed;
    readonly DispatcherTimer firstFrame=new(DispatcherPriority.Loaded){Interval=TimeSpan.FromMilliseconds(260)};
    Drawing.Rectangle work;
    Size? latestSize;
    IReadingSurface? activeReader;
    readonly System.Diagnostics.Stopwatch frameClock=new();
    Drawing.Rectangle animationStart,animationEnd;
    int duration;
    readonly DispatcherTimer dismissDeadline = new(DispatcherPriority.Send){Interval=TimeSpan.FromMilliseconds(165)};
    readonly DispatcherTimer frameDeadline = new(DispatcherPriority.Input);
    double MonitorScale=>hwnd==0?1:Math.Max(1,GetDpiForWindow(hwnd)/96d);
    internal Drawing.Rectangle PixelBounds
    {
        get{
            GetWindowRect(hwnd,out var r);
            return Drawing.Rectangle.FromLTRB(r.Left,r.Top,r.Right,r.Bottom);
        }
    }
    internal void RestoreHome(Drawing.Rectangle bounds,bool maximized,bool makeFull)
    {
        new WindowInteropHelper(this).EnsureHandle();
        SetPixels(bounds);
        if(maximized)WindowState=WindowState.Maximized;
        if(makeFull)Loaded+=EnterFull;
        void EnterFull(object sender,RoutedEventArgs e){Loaded-=EnterFull;if(!fullscreen)FullScreen();}
    }

    void SetupFrame()
    {
        hwnd=new WindowInteropHelper(this).Handle;
        dismissDeadline.Tick+=(_,_)=>FinishDismiss();
        frameDeadline.Tick+=GeometryFrame;
        firstFrame.Tick+=(_,_)=>RevealFrame();
        Closed+=(_,_)=>firstFrame.Stop();
        HwndSource.FromHwnd(hwnd)?.AddHook(FrameMessages);
        SetRenderMode();
        int radius=2;
        DwmSetWindowAttribute(hwnd,33,ref radius,4);
    }
    // Reinitializing the graphics device between tabs allocates overlapping render targets.
    bool gpuActive;
    void SetRenderMode()
    {
        if(hwnd==0 || HwndSource.FromHwnd(hwnd)?.CompositionTarget is not HwndTarget target)return;
        bool useGpu=CurrentFile?.View is ModelView or MediaView;
        gpuActive|=useGpu;
        var mode=gpuActive?RenderMode.Default:RenderMode.SoftwareOnly;
        if(target.RenderMode!=mode)target.RenderMode=mode;
    }
    nint FrameMessages(nint handle,int message,nint w,nint l,ref bool handled)
    {
        if(closing)return 0;
        if(message==EnterSizeMove){
            StopGeometry();
            if(IsQuick)userSized=true;
        }
        if(message==ExitSizeMove&&IsQuick)work=Forms.Screen.FromHandle(handle).WorkingArea;
        if(message!=HitTest || fullscreen || WindowState!=WindowState.Normal)return 0;
        int x=unchecked((short)(long)l),y=unchecked((short)((long)l>>16));
        var r=PixelBounds;
        if(!r.Contains(x,y))return 0;
        double grip=7*MonitorScale,corner=15*MonitorScale;
        bool left=x-r.Left<grip,right=r.Right-x<=grip,top=y-r.Top<grip,bottom=r.Bottom-y<=grip;
        if(!(left||right||top||bottom))return 0;
        handled=true;
        if(y-r.Top<corner&&x-r.Left<corner)return 13;
        if(y-r.Top<corner&&r.Right-x<=corner)return 14;
        if(r.Bottom-y<=corner&&x-r.Left<corner)return 16;
        if(r.Bottom-y<=corner&&r.Right-x<=corner)return 17;
        return left?10:right?11:top?12:15;
    }
    // Also provide client-area handles for systems whose window manager
    // swallows custom non-client hit tests.
    void AddResizeHandles()
    {
        if(fullscreen||WindowState!=WindowState.Normal)return;
        for(int code=10;code<=17;code++){
            int hit=code;
            var edge=new Border{
                Background=Brushes.Transparent,
                HorizontalAlignment=hit switch{10 or 13 or 16=>HorizontalAlignment.Left,11 or 14 or 17=>HorizontalAlignment.Right,_=>HorizontalAlignment.Stretch},
                VerticalAlignment=hit switch{12 or 13 or 14=>VerticalAlignment.Top,15 or 16 or 17=>VerticalAlignment.Bottom,_=>VerticalAlignment.Stretch},
                Width=hit is 12 or 15?double.NaN:hit is 10 or 11?6:13,
                Height=hit is 10 or 11?double.NaN:hit is 12 or 15?6:13,
                Cursor=hit switch{10 or 11=>Cursors.SizeWE,12 or 15=>Cursors.SizeNS,13 or 17=>Cursors.SizeNWSE,_=>Cursors.SizeNESW}
            };
            edge.MouseLeftButtonDown+=(_,e)=>{
                e.Handled=true;
                StopGeometry();
                var point=Forms.Cursor.Position;
                ReleaseCapture();
                SendMessage(hwnd,0xA1,hit,(point.X&65535)|(point.Y<<16));
            };
            root.Children.Add(edge);
        }
    }
    void ShowPreviewWindow(string[] paths,Drawing.Rectangle source)
    {
        if(closing)return;
        sequence++;directory=null;
        selectedFiles=paths.Length>1?paths:null;
        work=Forms.Screen.FromRectangle(source).WorkingArea;
        Topmost=true;
        new WindowInteropHelper(this).EnsureHandle();
        origin=new Drawing.Rectangle(source.Left+source.Width/2-65,source.Top+source.Height/2-41,130,82);
        latestSize=null;userSized=false;
        ShowOne(paths[0]);
        if(closing)return;
        var known=InitialSize();
        SetPixels(DesiredFrame(known??GuessPage(CurrentFile?.View)));
        MinWidth=Math.Min(418,work.Width/MonitorScale*.85);
        MinHeight=Math.Min(235,work.Height/MonitorScale*.8);
        initialSizeFixed=true;
        if(known==null && NeedsSize()){
            int cloak=1;
            waitingForSize=DwmSetWindowAttribute(hwnd,DwmCloak,ref cloak,4)==0;
            if(waitingForSize)firstFrame.Start();
        }
        Raise();
        if(closing)return;
        SetWindowPos(hwnd,new nint(-1),0,0,0,0,0x0001|0x0002);
        SetForegroundWindow(hwnd);
    }

    Size? InitialSize()=>activeReader?.NaturalPageSize??CurrentFile?.View switch{
        ImageView=>ImageRaster.HeaderSize(CurrentFile.Path,CurrentFile.Format),
        ModelView or GCodeView=>new Size(860,680),
        _=>null
    };
    bool NeedsSize()=>CurrentFile?.View is ImageView or MediaView or OfficeView or PdfView or BookView or DrawioView;

    void RevealFrame()
    {
        firstFrame.Stop();
        if(!waitingForSize)return;
        waitingForSize=false;
        initialSizeFixed=true;
        if(closing || hwnd==0)return;
        int cloak=0;
        DwmSetWindowAttribute(hwnd,DwmCloak,ref cloak,4);
    }

    static Size? GuessPage(IDocumentView? view)=>view switch{
        PdfView or OfficeView or BookView=>new Size(620,860),
        MediaView=>new Size(1280,720),
        _=>null
    };
    Drawing.Rectangle DesiredFrame(Size? page)
    {
        double scale=MonitorScale;
        double maxW=Math.Max(1,work.Width*.9/scale),maxH=Math.Max(1,work.Height*.9/scale);
        double w=Math.Min(930,maxW),h=Math.Min(680,maxH);
        if(page is {Width:>0,Height:>0} size && double.IsFinite(size.Width+size.Height)){
            double ratio=Math.Clamp(size.Width/size.Height,.22,5);
            double inset=CurrentFile?.View is MediaView?115:CurrentFile?.View is ImageView?90:82;
            double fit=Math.Min(maxW-24,Math.Max(1,maxH-inset)*ratio);
            double preferred=Math.Clamp(size.Width,Math.Min(735,650*ratio),Math.Max(1060,920*ratio));
            double contentWidth=Math.Min(fit,preferred);
            w=Math.Clamp(contentWidth+24,Math.Min(442,maxW),maxW);
            h=Math.Clamp(contentWidth/ratio+inset,Math.Min(300,maxH),maxH);
        }
        var width=(int)Math.Round(w*scale);var height=(int)Math.Round(h*scale);
        return new Drawing.Rectangle(work.Left+(work.Width-width)/2,work.Top+(work.Height-height)/2,width,height);
    }
    void PageSizeChanged(Size size)
    {
        if(!IsQuick||closing||!IsVisible||fullscreen||userSized||WindowState!=WindowState.Normal||latestSize==size)return;
        latestSize=size;
        var bounds=DesiredFrame(size);
        if(waitingForSize){
            SetPixels(bounds);
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded,RevealFrame);
            return;
        }
        if(initialSizeFixed && !QuickEditing)return;
        if(animating&&animationEnd==bounds||!animating&&PixelBounds==bounds)return;
        AnimateBounds(bounds,animating?Math.Max(105,duration-(int)frameClock.ElapsedMilliseconds):170);
    }
    void SetPixels(Drawing.Rectangle target)
    {
        SetWindowPos(hwnd,0,target.Left,target.Top,Math.Max(1,target.Width),Math.Max(1,target.Height),0x0004|0x0010);
    }
    void AnimateBounds(Drawing.Rectangle target,int ms)
    {
        StopGeometry();
        animationStart=PixelBounds;
        if(!closing && animationStart==target)return;
        if(!closing && gpuActive){
            SetPixels(target);
            return;
        }
        animationEnd=target;duration=Theme.Motion?ms:0;
        frameClock.Restart();
        animating=true;
        // Occluded windows may stop receiving compositor callbacks entirely.
        frameDeadline.Interval=TimeSpan.FromMilliseconds(duration+45);
        frameDeadline.Start();
        CompositionTarget.Rendering+=GeometryFrame;
        GeometryFrame(null,EventArgs.Empty);
    }
    void GeometryFrame(object? sender,EventArgs args)
    {
        if(!animating)return;
        double t=duration>0?Math.Min(1,frameClock.Elapsed.TotalMilliseconds/duration):1;
        if(closing && t>=1){FinishDismiss();return;}
        double k=closing?t*t:1-Math.Pow(1-t,Theme.Glass?4:3);
        int Blend(int a,int b)=>(int)Math.Round(a+(b-a)*k);
        var a=animationStart;var b=animationEnd;
        SetPixels(new Drawing.Rectangle(Blend(a.X,b.X),Blend(a.Y,b.Y),Blend(a.Width,b.Width),Blend(a.Height,b.Height)));
        if(t<1)return;
        StopGeometry();
        MinWidth=Math.Min(418,work.Width/MonitorScale*.85);
        MinHeight=Math.Min(235,work.Height/MonitorScale*.8);
    }
    void FinishDismiss()
    {
        dismissDeadline.Stop();
        if(closeStarted || !closing)return;
        StopGeometry();
        // Hide before releasing the document. A slow decoder must never leave a miniature window on screen.
        if(IsVisible)Hide();
        Dispatcher.BeginInvoke(DispatcherPriority.Normal,ForceClose);
    }

    void StopGeometry()
    {
        if(!animating)return;
        frameDeadline.Stop();
        animating=false;CompositionTarget.Rendering-=GeometryFrame;frameClock.Stop();
    }
}
