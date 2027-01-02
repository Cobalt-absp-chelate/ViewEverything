using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace ViewEverything.Native;

internal sealed partial class ModelView
{
    Point? drag;
    bool spinning,subscribed;
    long lastFrame;
    long turnStart;
    double fromYaw,fromPitch;
    double targetYaw=-28,targetPitch=22,targetZoom=1,zoom=1,fitWidth=3;
    Vector offset,targetOffset;

    void BindCamera(Grid area)
    {
        viewport.SizeChanged+=(_,_)=>FitCamera();
        area.MouseDown+=(_,e)=>{
            if(e.ChangedButton is not (MouseButton.Left or MouseButton.Right or MouseButton.Middle))return;
            if(e.ClickCount==2){ResetCamera();return;}
            CancelTurn();
            spinning=false;
            drag=e.GetPosition(area);
            area.CaptureMouse();
            e.Handled=true;
        };
        area.MouseMove+=(_,e)=>{
            if(drag is not Point previous)return;
            var point=e.GetPosition(area);
            drag=point;
            MoveCamera(point-previous,e.RightButton==MouseButtonState.Pressed ||
                e.MiddleButton==MouseButtonState.Pressed || (Keyboard.Modifiers&ModifierKeys.Shift)!=0);
        };
        area.MouseUp+=(_,_)=>area.ReleaseMouseCapture();
        area.LostMouseCapture+=(_,_)=>drag=null;
        area.MouseWheel+=(_,e)=>{
            Zoom(Math.Pow(.87,e.Delta/120d),e.GetPosition(viewport));
            e.Handled=true;
        };
        Unloaded+=(_,_)=>StopMotion();
    }

    void MoveCamera(Vector delta,bool pan)
    {
        if(pan){
            targetOffset+=new Vector(-delta.X,delta.Y)*(camera.Width/Math.Max(1,viewport.ActualWidth));
        }else{
            targetYaw+=delta.X*.42;
            targetPitch=Math.Clamp(targetPitch+delta.Y*.42,-90,90);
        }
        ScheduleCamera();
    }

    void ResetCamera()=>Orbit(-28,22);
    void FaceAxis(int axis)
    {
        if(axis==0)TurnTo(-90,0);
        else if(axis==(zUp?2:1))TurnTo(0,90);
        else TurnTo(zUp?180:0,0);
    }

    void TurnTo(double azimuth,double elevation)
    {
        spinning=false;
        fromYaw=yaw.Angle;fromPitch=pitch.Angle;
        targetYaw=fromYaw+Math.IEEERemainder(azimuth-fromYaw,360);
        targetPitch=elevation;
        turnStart=Stopwatch.GetTimestamp();
        ScheduleCamera();
    }

    void CancelTurn()
    {
        turnStart=0;
        targetYaw=yaw.Angle;targetPitch=pitch.Angle;
    }
    void Orbit(double azimuth,double elevation)
    {
        StopMotion();
        targetYaw=yaw.Angle=azimuth;
        targetPitch=pitch.Angle=elevation;
        zoom=targetZoom=1;
        offset=targetOffset=default;
        FitCamera();
    }

    void FitCamera()
    {
        double aspect=viewport.ActualWidth/Math.Max(1,viewport.ActualHeight);
        fitWidth=2.24*Math.Max(1,aspect);
        ApplyCamera();
    }

    void ApplyCamera()
    {
        camera.Width=fitWidth*zoom;
        camera.Position=new Point3D(offset.X,offset.Y,4);
        UpdateGuides();
    }

    void ToggleSpin()
    {
        CancelTurn();
        spinning=!spinning;
        if(spinning)ScheduleCamera();
    }

    void Zoom(double factor,Point? point=null)
    {
        double next=Math.Clamp(targetZoom*factor,.015,18);
        if(point is {} at && viewport.ActualWidth>0){
            var anchor=new Vector(at.X-viewport.ActualWidth*.5,viewport.ActualHeight*.5-at.Y)/viewport.ActualWidth;
            targetOffset+=anchor*(fitWidth*(targetZoom-next));
        }
        targetZoom=next;
        ScheduleCamera();
    }

    void ScheduleCamera()
    {
        if(subscribed||!IsLoaded)return;
        subscribed=true;
        lastFrame=Stopwatch.GetTimestamp();
        CompositionTarget.Rendering+=DrawFrame;
    }

    void DrawFrame(object? sender,EventArgs args)
    {
        long now=Stopwatch.GetTimestamp();
        double dt=Math.Clamp(Stopwatch.GetElapsedTime(lastFrame,now).TotalSeconds,.001,.05);
        lastFrame=now;
        if(spinning)targetYaw+=dt*26;
        // A captured pointer drives the next frame directly. Only the wheel settles over time.
        double blend=Theme.Motion && drag==null && !spinning ? 1-Math.Exp(-dt*38) : 1;
        double t=turnStart==0 || !Theme.Motion?1:Math.Min(1,Stopwatch.GetElapsedTime(turnStart,now).TotalSeconds/.26);
        double ease=t*t*(3-2*t);
        if(t>=1)turnStart=0;
        yaw.Angle=turnStart==0?targetYaw:fromYaw+(targetYaw-fromYaw)*ease;
        pitch.Angle=turnStart==0?targetPitch:fromPitch+(targetPitch-fromPitch)*ease;
        zoom+=(targetZoom-zoom)*blend;
        offset+=(targetOffset-offset)*blend;
        bool settled=Math.Abs(targetZoom-zoom)<.00015*zoom && (targetOffset-offset).LengthSquared<1e-9;
        if(settled){zoom=targetZoom;offset=targetOffset;}
        ApplyCamera();
        if(settled && !spinning && turnStart==0)Unsubscribe();
    }

    void Unsubscribe()
    {
        if(!subscribed)return;
        CompositionTarget.Rendering-=DrawFrame;
        subscribed=false;
    }

    void StopMotion()
    {
        spinning=false;
        drag=null;
        Unsubscribe();
        CancelTurn();
        targetOffset=offset;targetZoom=zoom;
    }
}
