using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;

namespace ViewEverything.Native;

internal static class Theme
{
    internal static bool Glass=>Desktop.Instance.Settings.theme=="liquid";
    internal static bool Fluent=>Desktop.Instance.Settings.theme=="windows";
    internal static bool Motion=>Desktop.Instance.Settings.motion&&SystemParameters.ClientAreaAnimation;
    internal static Brush Brush(string key)=>(Brush)Application.Current.FindResource(key);
    internal static SolidColorBrush Paint(string value){
        var brush=new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));brush.Freeze();return brush;
    }
    internal static void Apply(Preferences prefs)
    {
        var r=Application.Current.Resources;
        r.MergedDictionaries.Clear();
        r.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("pack://application:,,,/Controls.xaml")});
        r["Radius"]=new CornerRadius(Glass?18:Fluent?4:5);
        r["FieldRadius"]=new CornerRadius(Glass?10:Fluent?4:5);
        string[] keys=["Ink","Muted","Panel","Canvas","Line","Accent","Hover","Selection"];
        string[] colors=prefs.theme switch{
            "windows"=>["#1B1B1B","#606060","#FFFFFF","#F3F3F3","#DDDDDD","#0067C0","#0D000000","#E5F1FB"],
            "liquid"=>["#1D2733","#52606F","#FFFFFF","#F0F4F8","#230D2038","#006BDF","#170D2542","#D9EAFD"],
            _=>["#203333","#596B6A","#FDFEFD","#EDF2F0","#DCE4E0","#146B5A","#12155245","#D9ECE5"]
        };
        for(int i=0;i<keys.Length;i++)r[keys[i]]=Paint(colors[i]);
        if(Fluent)r.MergedDictionaries.Add(new ResourceDictionary {Source=new Uri("pack://application:,,,/PresentationFramework.Fluent;component/Themes/Fluent.Light.xaml")});
    }
    internal static void Reveal(FrameworkElement element)
    {
        if(!Motion)return;
        var time=TimeSpan.FromMilliseconds(Glass?245:Fluent?140:175);
        var ease=new CubicEase{EasingMode=EasingMode.EaseOut};
        element.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(.25,1,time){FillBehavior=FillBehavior.Stop,EasingFunction=ease});
        if(Glass){
            var s=new ScaleTransform(1,1);element.RenderTransformOrigin=new Point(.5,.5);element.RenderTransform=s;
            var a=new DoubleAnimation(.971,1,time){EasingFunction=new BackEase{Amplitude=.43,EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop};
            s.BeginAnimation(ScaleTransform.ScaleXProperty,a);s.BeginAnimation(ScaleTransform.ScaleYProperty,a);
        }else{
            var t=new TranslateTransform();element.RenderTransform=t;
            t.BeginAnimation(Fluent?TranslateTransform.YProperty:TranslateTransform.XProperty,new DoubleAnimation(Fluent?6:9,0,time){FillBehavior=FillBehavior.Stop,EasingFunction=ease});
        }
    }
}

// Scalable ink-and-water landscape for the empty workspace. The glass samples
// this visual, never a screenshot of the user's desktop.
internal sealed class Landscape : FrameworkElement
{
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if(ActualWidth<1||ActualHeight<1)return;
        dc.PushTransform(new ScaleTransform(ActualWidth/1200,ActualHeight/780));
        var glass=Theme.Glass;
        void Fill(string color,string path)=>dc.DrawGeometry(Theme.Paint(color),null,Geometry.Parse(path));
        var sky=new LinearGradientBrush(Colors.White,Colors.White,90);
        sky.GradientStops.Clear();
        foreach(var stop in new[]{(0d,glass?"#8AC6E8":"#E5EFED"),(.54,glass?"#E6F4FA":"#FAFAF5"),(1d,glass?"#8ECADB":"#DCE9E5")})
            sky.GradientStops.Add(new GradientStop(((SolidColorBrush)Theme.Paint(stop.Item2)).Color,stop.Item1));
        dc.DrawRectangle(sky,null,new Rect(0,0,1200,780));
        dc.DrawEllipse(Theme.Paint(glass?"#EBFFFAE6":"#D8F3D8AF"),null,new Point(881,288),48,48);
        Fill(glass?"#61A0BBD0":"#899ABCB3","M0,367 L62,383 125,353 205,422 238,410 308,460 411,501 490,520 652,482 680,489 761,449 815,461 894,396 926,404 968,382 1014,399 1085,332 1118,343 1200,289 V620 H0Z");
        Fill(glass?"#8B5B99B0":"#92799E94","M0,416 L92,450 174,441 195,453 273,477 323,507 507,549 665,557 747,512 802,514 876,477 912,487 990,456 1059,422 1118,411 1200,369 V598 H0Z");
        Fill(glass?"#86E4F7FB":"#ADFCFCF8","M0,543 Q500,563 1200,535 V780 H0Z");
        Fill(glass?"#B3388098":"#AB5B8379","M0,486 L77,490 124,469 163,488 187,479 262,515 376,546 496,569 266,584 0,580Z");
        Fill(glass?"#A1236783":"#9C406F63","M1200,462 L1152,479 1095,488 1047,516 979,522 847,564 727,585 1043,592 1200,583Z");
        var random=new Random(122);
        for(int i=0;i<88;i++){
            double x=random.Next(1200),y=random.Next(587,770),w=random.Next(8,149);
            dc.DrawLine(new Pen(Theme.Paint(i%4==0?"#2C579189":"#85FFFFFF"),random.Next(1,3)),new Point(x,y),new Point(x+w,y));
        }
        Fill(glass?"#1A536D":"#30594F","M0,560 L64,574 148,614 210,626 278,673 360,698 448,747 572,780 H0Z");
        Fill(glass?"#1D5063":"#294E45","M1200,555 L1132,602 1004,654 962,661 922,682 843,695 690,761 594,780 H1200Z");
        for(int i=0;i<260;i++){
            double x=random.Next(0,395);bool right=i%2==0;
            double y=585+x*.46+random.Next(-12,25),h=random.Next(25,126)*(1-x/650);
            dc.PushTransform(new TranslateTransform(right?1200-x:x,y));
            dc.PushTransform(new ScaleTransform(h/95,h/95));
            Fill(glass?"#1C5067":"#2E554C","M0,-95 L-7,-69 -3,-70 -12,-51 -6,-55 -17,-29 -9,-34 -22,0 21,0 10,-34 16,-30 5,-55 12,-50 3,-70 7,-68Z");
            dc.Pop();dc.Pop();
        }
        dc.Pop();
    }
}
