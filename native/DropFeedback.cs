using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace ViewEverything.Native;

internal sealed partial class Workspace
{
    Border? dropTarget;
    readonly DispatcherTimer dropTimeout=new(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(380)};
    void ClearDrop()
    {
        dropTimeout.Stop();
        if(dropTarget==null)return;
        overlay.Children.Remove(dropTarget);
        dropTarget=null;
    }
    Border DropTarget()
    {
        if(dropTarget==null)
        {
            dropTarget=new Border{IsHitTestVisible=false};
            overlay.Children.Add(dropTarget);
            dropTimeout.Tick-=DropExpired;
            dropTimeout.Tick+=DropExpired;
            if(Theme.Motion)dropTarget.BeginAnimation(OpacityProperty,new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(115)));
        }
        dropTimeout.Stop();
        dropTimeout.Start();
        return dropTarget;
    }
    void DropExpired(object? sender,EventArgs args)=>ClearDrop();
    void ShowFileDrop()
    {
        var border=DropTarget();
        if(border.BorderThickness.Left!=0)return;
        var color=((SolidColorBrush)Theme.Brush("Accent")).Color;
        border.BorderBrush=Theme.Brush("Accent");
        border.Background=new SolidColorBrush(Color.FromArgb(20,color.R,color.G,color.B));
        border.BorderThickness=new Thickness(2);
        border.Margin=new Thickness(9);
        border.CornerRadius=new CornerRadius(Theme.Glass?18:8);
        if(CurrentFile==null)return;
        var text=Ui.Label("松开以打开",15,FontWeights.SemiBold);
        text.Foreground=Brushes.White;
        border.Child=new Border{Child=text,Padding=new Thickness(20,9,20,9),Background=Theme.Brush("Accent"),
            CornerRadius=new CornerRadius(Theme.Glass?23:6),HorizontalAlignment=HorizontalAlignment.Center,
            VerticalAlignment=VerticalAlignment.Bottom,Margin=new Thickness(0,0,0,26)};
    }
    int LocateDrop(Point mouse,bool visual)
    {
        if(tabScroll==null||tabs==null){ClearDrop();return -1;}
        bool vertical=tabs.Orientation==Orientation.Vertical;
        var visible=new Rect(tabScroll.TranslatePoint(new Point(),root),tabScroll.RenderSize);
        if(!visible.Contains(mouse)){ClearDrop();return -1;}
        double position=vertical?mouse.Y:mouse.X;
        int index=0;
        double coordinate=vertical?visible.Top:visible.Left;
        foreach(var d in Documents){
            if(!tabBodies.TryGetValue(d,out var body))continue;
            var point=body.TranslatePoint(new Point(),root);
            double start=vertical?point.Y:point.X;
            double length=vertical?body.ActualHeight:body.ActualWidth;
            coordinate=start;
            if(position<start+length/2)break;
            index++;coordinate=start+length;
        }
        if(visual){
            var mark=DropTarget();
            mark.HorizontalAlignment=HorizontalAlignment.Left;
            mark.VerticalAlignment=VerticalAlignment.Top;
            mark.Background=Theme.Brush("Accent");
            mark.CornerRadius=new CornerRadius(2);
            mark.Width=vertical?visible.Width-4:3;
            mark.Height=vertical?3:visible.Height-4;
            mark.Margin=vertical?new Thickness(visible.Left+2,Math.Clamp(coordinate,visible.Top,visible.Bottom)-1,0,0)
                :new Thickness(Math.Clamp(coordinate,visible.Left,visible.Right)-1,visible.Top+2,0,0);
            if(vertical){
                if(mouse.Y<visible.Top+16)tabScroll.LineUp();
                else if(mouse.Y>visible.Bottom-16)tabScroll.LineDown();
            }else{
                if(mouse.X<visible.Left+16)tabScroll.LineLeft();
                else if(mouse.X>visible.Right-16)tabScroll.LineRight();
            }
        }
        return index;
    }
}
