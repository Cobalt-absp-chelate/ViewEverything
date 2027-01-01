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
    internal static bool Motion=>SystemParameters.ClientAreaAnimation && (Application.Current as Desktop)?.Settings.motion != false;
    internal static Brush Brush(string key)=>(Brush)Application.Current.FindResource(key);
    internal static SolidColorBrush Paint(string value){
        var brush=new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));brush.Freeze();return brush;
    }
    internal static void Apply(Preferences prefs)
    {
        var r=Application.Current.Resources;
        r.MergedDictionaries.Clear();
        r.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("pack://application:,,,/Controls.xaml")});
        if(!Fluent)r.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("pack://application:,,,/ControlThemes.xaml")});
        if(!Fluent)r.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("pack://application:,,,/ScrollChrome.xaml")});
        if(Glass)r.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("pack://application:,,,/ControlThemes.Liquid.xaml")});
        r["Radius"]=new CornerRadius(Glass?18:Fluent?4:5);
        r["FieldRadius"]=new CornerRadius(Glass?10:Fluent?4:5);
        string[] keys=["Ink","Muted","Panel","Canvas","Line","Accent","Hover","Selection"];
        string[] colors=prefs.theme switch{
            "windows"=>["#1B1B1B","#606060","#FFFFFF","#F3F3F3","#DDDDDD","#0067C0","#0D000000","#E5F1FB"],
            "liquid"=>["#202124","#686A70","#FFFFFF","#FFFFFF","#1F202124","#0072E8","#11000000","#EDEEF0"],
            _=>["#203333","#596B6A","#FDFEFD","#F0F4F3","#DCE4E0","#146B5A","#12155245","#D9ECE5"]
        };
        for(int i=0;i<keys.Length;i++)r[keys[i]]=Paint(colors[i]);
        if(Fluent)r.MergedDictionaries.Add(new ResourceDictionary {Source=new Uri("pack://application:,,,/PresentationFramework.Fluent;component/Themes/Fluent.Light.xaml")});
    }
    internal static void Reveal(FrameworkElement element)
    {
        if(!Motion)return;
        var time=TimeSpan.FromMilliseconds(Glass?150:Fluent?105:125);
        var ease=new CubicEase{EasingMode=EasingMode.EaseOut};
        element.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(.78,1,time){FillBehavior=FillBehavior.Stop,EasingFunction=ease});
        if(Glass){
            var s=new ScaleTransform(1,1);element.RenderTransformOrigin=new Point(.5,.5);element.RenderTransform=s;
            var a=new DoubleAnimation(.992,1,time){EasingFunction=new BackEase{Amplitude=.43,EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop};
            s.BeginAnimation(ScaleTransform.ScaleXProperty,a);s.BeginAnimation(ScaleTransform.ScaleYProperty,a);
        }else{
            var t=new TranslateTransform();element.RenderTransform=t;
            t.BeginAnimation(Fluent?TranslateTransform.YProperty:TranslateTransform.XProperty,new DoubleAnimation(Fluent?4:6,0,time){FillBehavior=FillBehavior.Stop,EasingFunction=ease});
        }
    }
}
