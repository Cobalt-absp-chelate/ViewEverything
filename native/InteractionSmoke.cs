#if DEBUG
using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace ViewEverything.Native;

internal static partial class Smoke
{
    static async Task CheckPreviewBursts(Desktop app,string[] paths,Action<bool,string> check)
    {
        var bounds=new System.Drawing.Rectangle(140,140,48,48);
        app.Preview(paths,bounds);
        var first=app.Quick!;
        check(first.PixelBounds.Width>300 && first.PixelBounds.Height>200,"preview starts full size");
        for(int i=0;i<26;i++)first.Step(1);
        for(int i=0;i<9;i++)first.Step(-1);
        await WaitUntil(()=>first.CurrentFile?.Path==paths[17],"combined navigation");
        check(app.Quick==first,"rapid navigation keeps one window");

        // Re-enter from inside Window.Close, exactly when WPF forbids Show.
        first.Closing+=(_,_)=>{first.ForceClose();app.Preview([paths[1]],bounds);};
        first.Close();
        await WaitUntil(()=>app.Quick?.CurrentFile?.Path==paths[1],"reopen during closing");
        check(app.Quick!=first,"new window after nested close");
        for(int i=2;i<14;i++){
            var prior=app.Quick!;
            prior.Dismiss();
            app.Preview([paths[i]],bounds);
            await WaitUntil(()=>app.Quick?.CurrentFile?.Path==paths[i],"reopen during animation");
            check(!prior.IsVisible && app.Windows.OfType<Workspace>().Count(w=>w.IsQuick)==1,"single preview cycle "+i);
        }
        var interrupted=app.Quick!;
        interrupted.Dismiss();
        interrupted.InterruptAnimation();
        await WaitUntil(()=>app.Quick==null,"interrupted exit cleanup");
        check(!interrupted.IsVisible && !interrupted.NativeVisible,"no miniature after interrupted exit");
        app.Update(app.Settings with {motion=false});
        app.Preview([paths[0]],bounds);
        var instant=app.Quick!;
        instant.Dismiss();
        check(!instant.IsVisible && !instant.NativeVisible,"hidden synchronously without animation");
        await WaitUntil(()=>app.Quick==null,"instant close");
        app.Update(app.Settings with {motion=true});
        app.Preview([paths[0]],bounds);
        var current=app.Quick!;
        current.Dismiss();
        if(app.Quick!=null){
            app.TogglePreview();
            app.TogglePreview();
        }
        await WaitUntil(()=>app.Quick==null,"settled after repeated taps");
        await Task.Delay(100);
        check(app.Quick==null,"cancel queued preview");
        app.Preview([paths[0]],bounds);
        var single=app.Quick!;
        single.Step(1);
        single.Dismiss();
        await WaitUntil(()=>app.Quick==null,"close during folder scan");
        check(!single.IsVisible,"late navigation discarded");
    }

    static async Task CheckDroplet(Workspace window, Action<bool,string> check, Func<Workspace,string,Task> shot)
    {
        var visual=Visuals<LiquidSliderVisual>(window).First(v=>v.IsVisible);
        var slider=(Slider)visual.TemplatedParent;
        var thumb=((Track)slider.Template.FindName("PART_Track",slider)).Thumb;
        var original=slider.Value;
        check(visual.OpticalWidth==29,"resting slider");
        thumb.RaiseEvent(new DragStartedEventArgs(0,0){RoutedEvent=Thumb.DragStartedEvent});
        await WaitUntil(()=>visual.Pressure>.95,"glass press");
        slider.Value=47;
        await shot(window,"liquid-pressed");
        check(visual.OpticalWidth>42 && slider.Value==47,"expanded glass thumb");
        slider.Value=original;
        thumb.RaiseEvent(new DragCompletedEventArgs(0,0,false){RoutedEvent=Thumb.DragCompletedEvent});
        await WaitUntil(()=>visual.Pressure==0,"glass release");
        check(visual.OpticalWidth==29,"slider restored");
    }

    static async Task CheckGlassRail(Workspace window, Action<bool,string> check)
    {
        var rail=Visuals<CommandRail>(window).First(r=>r.IsVisible);
        var viewport=Visuals<ScrollViewer>(rail).First();
        var width=window.Width;
        foreach(double w in new[]{964,965,966,1080}){
            window.Width=w;
            await Task.Delay(180);
            int before=rail.Transitions;
            for(int i=0;i<12;i++){rail.InvalidateMeasure();await Task.Delay(18);}
            check(rail.Transitions==before && !rail.Overflow,"stable DOCX commands "+w);
        }
        rail.MaxWidth=330;
        await WaitUntil(()=>rail.Overflow && viewport.ScrollableWidth>0,"narrow commands");
        rail.Shift(5000);
        await WaitUntil(()=>rail.Offset>0 && rail.Offset>=viewport.ScrollableWidth-.5,"last command");
        check(Math.Abs(viewport.ViewportWidth+56-rail.ActualWidth)<2,"arrows inside toolbar");
        rail.MaxWidth=double.PositiveInfinity;
        window.Width=width;
        await WaitUntil(()=>!rail.Overflow && rail.Offset==0,"restore DOCX commands");
    }
}
internal sealed partial class Workspace
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool IsWindowVisible(nint handle);
    internal bool NativeVisible=>IsWindowVisible(hwnd);
    internal void InterruptAnimation()=>StopGeometry();
}
#endif
