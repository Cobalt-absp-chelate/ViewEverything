#if DEBUG
using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace ViewEverything.Native;

internal static partial class Smoke
{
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
#endif
