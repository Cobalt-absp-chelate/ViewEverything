using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ViewEverything.Native;

// The appearance picker previews the actual window structure at a fixed scale.
internal sealed class ThemeThumbnail(string theme) : FrameworkElement
{
    protected override void OnRender(DrawingContext dc)
    {
        if(ActualWidth<1||ActualHeight<1)return;
        bool glass=theme=="liquid", windows=theme=="windows";
        dc.PushTransform(new ScaleTransform(ActualWidth/144,ActualHeight/78));
        var ink=Theme.Paint("#53616C");
        var line=Theme.Paint("#D6DEE1");
        var accent=Theme.Paint(glass?"#277BD9":windows?"#0067C0":"#167762");
        void Box(double left,double top,double w,double h,Brush brush,double radius=1.5)
            =>dc.DrawRoundedRectangle(brush,null,new Rect(left,top,w,h),radius,radius);
        void Dot(double x,double y,Brush brush,double r=2)=>dc.DrawEllipse(brush,null,new Point(x,y),r,r);
        Box(0,0,144,78,Theme.Paint(glass?"#EDF0F4":windows?"#E4ECF6":"#DDEBE5"),6);
        Box(5,5,134,68,Brushes.White,glass?7:4);
        double left=glass?20:windows?18:52;
        if(glass){
            Dot(13,13,Theme.Paint("#FF5F57"));Dot(19,13,Theme.Paint("#FFBD2E"));Dot(25,13,Theme.Paint("#28C840"));
            Box(47,9,50,12,Theme.Paint("#E3E8ED"),6);
            Box(47,8,50,11,Theme.Paint("#F7F9FC"),5.5);
            for(int i=0;i<5;i++)Dot(56+8*i,13.5,i==2?accent:ink,1.5);
            Box(116,9,17,9,Theme.Paint("#EDF0F3"),4.5);
            Dot(121,13.5,ink,1.3);Dot(128,13.5,ink,1.3);
        }else if(windows){
            Box(5,5,134,14,Theme.Paint("#D5E0EF"),2);
            Box(10,8,37,12,Brushes.White,2);
            Box(14,12,15,2,ink);Box(52,12,16,2,ink);
            for(int i=0;i<3;i++)Box(108+i*11,12,5,1,ink);
            for(int i=0;i<6;i++)Box(13+i*10,22,5,4,i==0?accent:line);
            Box(5,29,134,1,line,0);
        }else{
            Box(5,5,39,68,Theme.Paint("#EBF3EF"),3);
            Box(9,11,30,10,Brushes.White,2);
            Box(9,11,2,10,accent);
            for(int i=0;i<4;i++)Box(15,15+i*11,18-i%2*5,2,i==0?accent:ink);
            for(int i=0;i<5;i++)Box(52+i*10,12,5,4,i==2?accent:line);
            Box(45,22,94,1,line,0);
        }
        double y=windows?36:29;
        Box(left,y,38,4,ink);
        for(int i=0;i<4;i++)Box(left,y+10+i*6,120-left-(i==3?25:0),2.2,line);
        Box(left,y+21,30,3,accent);
        dc.Pop();
    }
}
