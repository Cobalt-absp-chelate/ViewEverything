using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ViewEverything.Native;

internal sealed partial class Workspace
{
    internal FrameworkElement MenuSource=>scene;
}

// Popups have their own HWND. Map the underlying reader into the popup's
// coordinates once per opening and let the shared glass material sample it.
public sealed class MenuGlass : Grid
{
    readonly Border sample=new(){Background=Brushes.White};
    readonly GlassPanel lens=new(){Radius=17};
    readonly VisualBrush brush=new(){AutoLayoutContent=false,Stretch=Stretch.Fill,ViewboxUnits=BrushMappingMode.Absolute};

    public MenuGlass()
    {
        var clip=new Grid{ClipToBounds=true,Background=Theme.Paint("#FFF9F9FA")};
        clip.Children.Add(sample);
        lens.Source=clip;
        Children.Add(clip);
        Children.Add(lens);
        Children.Add(new Border{Background=Theme.Paint("#91FAFAFC"),BorderThickness=new Thickness(1),BorderBrush=Theme.Paint("#D9FFFFFF"),CornerRadius=new CornerRadius(17)});
        Loaded+=(_,_)=>{
            Map();
            if(Theme.Motion && Parent is Grid host){
                host.RenderTransformOrigin=new Point(.5,0);
                var scale=new ScaleTransform();
                host.RenderTransform=scale;
                var ease=new CubicEase{EasingMode=EasingMode.EaseOut};
                var zoom=new DoubleAnimation(.966,1,TimeSpan.FromMilliseconds(115)){EasingFunction=ease,FillBehavior=FillBehavior.Stop};
                scale.BeginAnimation(ScaleTransform.ScaleXProperty,zoom);
                scale.BeginAnimation(ScaleTransform.ScaleYProperty,zoom);
                host.BeginAnimation(OpacityProperty,new DoubleAnimation(.65,1,TimeSpan.FromMilliseconds(85)){FillBehavior=FillBehavior.Stop});
            }
        };
        SizeChanged+=(_,_)=>Map();
        Unloaded+=(_,_)=>{brush.Visual=null;sample.Background=Brushes.White;};
    }

    void Map()
    {
        if(ActualWidth<=0 || ActualHeight<=0)return;
        Clip=new RectangleGeometry(new Rect(RenderSize),17,17);
        if(!IsLoaded || TemplatedParent is not ContextMenu {PlacementTarget:{} target} || Window.GetWindow(target) is not Workspace window)return;
        var source=window.MenuSource;
        if(PresentationSource.FromVisual(source)==null || PresentationSource.FromVisual(this)==null)return;
        var start=source.PointFromScreen(PointToScreen(new Point()));
        var end=source.PointFromScreen(PointToScreen(new Point(ActualWidth,ActualHeight)));
        brush.Viewbox=new Rect(start,end);
        brush.Visual=source;
        sample.Background=brush;
        lens.Clarity=Desktop.Instance.Settings.transparency/100d*.68;
    }
}
