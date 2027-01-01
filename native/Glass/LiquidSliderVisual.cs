using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace ViewEverything.Native;

// The WPF Track owns keyboard, pointer capture and accessibility. Its visual
// layer can expand freely without moving the hit area or changing the value.
public sealed class LiquidSliderVisual : Grid
{
    readonly Grid sample = new() { Background = Brushes.Transparent, IsHitTestVisible = false };
    readonly Border fill = new() { HorizontalAlignment = HorizontalAlignment.Left };
    readonly Border rest = new()
    {
        Background = Brushes.White, BorderBrush = Theme.Paint("#21000000"),
        BorderThickness = new Thickness(.8), CornerRadius = new CornerRadius(14),
        Effect = new DropShadowEffect { BlurRadius = 5, ShadowDepth = 1.4, Direction = 270, Opacity = .29 }
    };
    readonly GlassPanel droplet = new() { Radius = 24, Clarity = .94, IsDroplet = true, Opacity = 0 };
    readonly Grid handle = new() { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
    readonly TranslateTransform shift = new();
    readonly ScaleTransform stretch = new();
    readonly Stopwatch clock = new();
    readonly DispatcherTimer settle = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
    Slider? slider;
    double pressure, velocity, drift, impulse, lastX, previousTime;
    bool pressed;
    internal double Pressure => pressure;
    internal double OpticalWidth => handle.Width * stretch.ScaleX;

    public LiquidSliderVisual()
    {
        IsHitTestVisible = false;
        UseLayoutRounding = false;
        var track = new Grid { Height = 5, Margin = new Thickness(12,0,12,0), VerticalAlignment = VerticalAlignment.Center };
        track.Children.Add(new Border { Background = Theme.Paint("#350D1622"), CornerRadius = new CornerRadius(3) });
        fill.SetResourceReference(Border.BackgroundProperty, "Accent");
        fill.CornerRadius = new CornerRadius(3);
        track.Children.Add(fill);
        sample.Children.Add(track);
        Children.Add(sample);
        handle.RenderTransformOrigin = new Point(.5,.5);
        handle.RenderTransform = new TransformGroup { Children = { stretch, shift } };
        handle.Children.Add(rest);
        handle.Children.Add(droplet);
        Children.Add(handle);
        droplet.Source = sample;
        Loaded += Attach;
        Unloaded += Detach;
        SizeChanged += (_,_) => Draw();
        settle.Tick += (_,_) => Tick();
    }

    void Attach(object sender,RoutedEventArgs args)
    {
        if (TemplatedParent is not Slider owner || slider!=null) return;
        slider = owner;
        owner.ValueChanged += Change;
        owner.AddHandler(Thumb.DragStartedEvent,new DragStartedEventHandler(Grab),true);
        owner.AddHandler(Thumb.DragCompletedEvent,new DragCompletedEventHandler(Release),true);
        owner.PreviewMouseLeftButtonDown += Press;
        owner.PreviewMouseLeftButtonUp += Lift;
        owner.LostMouseCapture += Lost;
        owner.IsEnabledChanged += EnabledChanged;
        Draw();
    }
    void Detach(object sender,RoutedEventArgs args)
    {
        settle.Stop();
        if (slider is not {} owner) return;
        owner.ValueChanged -= Change;
        owner.RemoveHandler(Thumb.DragStartedEvent,new DragStartedEventHandler(Grab));
        owner.RemoveHandler(Thumb.DragCompletedEvent,new DragCompletedEventHandler(Release));
        owner.PreviewMouseLeftButtonDown -= Press;
        owner.PreviewMouseLeftButtonUp -= Lift;
        owner.LostMouseCapture -= Lost;
        owner.IsEnabledChanged -= EnabledChanged;
        slider=null;
        pressed=false;
        pressure=velocity=drift=impulse=0;
    }
    void EnabledChanged(object sender,DependencyPropertyChangedEventArgs args){ if(slider?.IsEnabled!=true)SetPressed(false); }
    void Grab(object sender,DragStartedEventArgs args)=>SetPressed(true);
    void Release(object sender,DragCompletedEventArgs args)=>SetPressed(false);
    void Press(object sender,MouseButtonEventArgs args)=>SetPressed(true);
    void Lift(object sender,MouseButtonEventArgs args)=>SetPressed(false);
    void Lost(object sender,MouseEventArgs args){ if(slider?.IsMouseCaptureWithin!=true)SetPressed(false); }
    double X {
        get {
            if(slider==null)return 0;
            var amount=(slider.Value-slider.Minimum)/Math.Max(.00001,slider.Maximum-slider.Minimum);
            return Math.Max(0,ActualWidth-24)*(slider.IsDirectionReversed?1-amount:amount);
        }
    }
    void Change(object sender,RoutedPropertyChangedEventArgs<double> args)
    {
        if(pressed && Theme.Motion){
            impulse=Math.Clamp(impulse+(X-lastX)*6,-125,125);
            Wake();
        }
        Draw();
    }
    void SetPressed(bool down)
    {
        if(pressed==down)return;
        pressed=down;
        if(!Theme.Motion){
            pressure=down?1:0;velocity=drift=impulse=0;settle.Stop();Draw();return;
        }
        Wake();
    }
    void Wake()
    {
        if(settle.IsEnabled)return;
        previousTime=0;
        clock.Restart();
        settle.Start();
    }
    void Tick()
    {
        double now=clock.Elapsed.TotalSeconds;
        var dt=Math.Min(.05,now-previousTime);
        previousTime=now;
        var target=pressed?1d:0;
        // Integrate in small steps so the spring is consistent on 60/120 Hz screens.
        while(dt>0){
            var step=Math.Min(1d/180,dt);
            velocity+=((target-pressure)*(pressed?740:910)-velocity*(pressed?28:39))*step;
            pressure+=velocity*step;
            impulse+=(-drift*670-impulse*32)*step;
            drift+=impulse*step;
            dt-=step;
        }
        if(Math.Abs(target-pressure)<.001 && Math.Abs(velocity)<.025 && Math.Abs(drift)<.01 && Math.Abs(impulse)<.1){
            pressure=target;velocity=drift=impulse=0;settle.Stop();
        }
        Draw();
    }
    void Draw()
    {
        double p=Math.Clamp(pressure,0,1.24);
        double t=Math.Clamp(p*1.65,0,1);
        lastX=X;
        fill.Width=lastX;
        handle.Width=29+14*p;
        handle.Height=18+10*p;
        stretch.ScaleX=1+Math.Abs(drift)*.025;
        stretch.ScaleY=1-Math.Abs(drift)*.014;
        shift.X=12+lastX-handle.Width/2+drift*.45;
        shift.Y=-2.5*p;
        if(t>0)droplet.UpdateScene();
        rest.Opacity=1-t;
        droplet.Opacity=t;
        droplet.Visibility=t<.001?Visibility.Hidden:Visibility.Visible;
    }
}
