using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;

namespace ViewEverything.Native;

// Paths use one 24-unit grid. They inherit foreground, including selection,
// instead of relying on unrelated glyphs from a particular Windows font.
internal static class EditorSymbols
{
    static readonly Dictionary<string,string> Paths = new()
    {
        ["底面网格"]="M2,18 L6,6 H18 L22,18 Z M4.7,10 H19.3 M3.4,14 H20.6 M10,6 L8,18 M14,6 L16,18",
        ["坐标轴"]="M12,14 V3 M9,6 L12,3 L15,6 M12,14 L3,19 M3,15 V19 L7,20 M12,14 L21,19 M21,15 V19 L17,20",
        ["签名"]="M2,17 C8,15 16,1 11,3 C7,5 4,20 9,17 L13,12 Q15,11 14,15 Q13,17 17,14 Q18,16 22,14 M3,21 H21",
        ["遮盖"]="M3,5 H15 M3,19 H19 M3,9 H21 V15 H3 Z M6,11 L6,13 M9,11 L9,13 M12,11 L12,13 M15,11 L15,13 M18,11 L18,13",
        ["即时 Alpha"]="M3,18 L15,6 L18,9 L6,21 Z M12,9 L15,12 M6,3 V9 M3,6 H9 M19,14 V20 M16,17 H22 M20,2 V5 M18.5,3.5 H21.5",
        ["移除背景"]="M3,8 V4 Q3,3 4,3 H8 M16,3 H20 Q21,3 21,4 V8 M3,16 V20 Q3,21 4,21 H8 M16,21 H20 Q21,21 21,20 V16 M7,17 L10,9 L14,14 L16,12 L19,17 Z M17,6 A1.5,1.5 0 1 1 16.99,6 M3,13 L7,9 M10,3 L3,10",
        ["矩形"]="M3,5 H21 V19 H3 Z",
        ["椭圆"]="M21,12 A9,7 0 1 1 3,12 A9,7 0 1 1 21,12 Z",
        ["箭头"]="M4,20 L20,4 M9,4 H20 V15",
        ["画笔"]="M4,15 C6,15 7,16 8,18 Q8,21 2,21 Q4,19 4,15 Z M6,14 L17,3 Q19,1 21,4 Q22,5 20,7 L10,17 Z M15,5 L19,9",
        ["文字"]="M4,7 V4 H20 V7 M12,4 V20 M8,20 H16",
        ["显示标注工具"]="M5,17 L5,20 L9,19 L21,7 Q22,6 21,5 L19,3 Q18,2 17,3 Z M14,6 L18,10 M13,20 H21",
        ["选区"]="M3,8 V4 H7 M11,4 H13 M17,4 H21 V8 M21,11 V13 M21,16 V20 H17 M13,20 H11 M7,20 H3 V16 M3,13 V11",
        ["平移"]="M12,2 V22 M2,12 H22 M9,5 L12,2 L15,5 M9,19 L12,22 L15,19 M5,9 L2,12 L5,15 M19,9 L22,12 L19,15",
        ["裁剪区间"]="M10,12 L20,3 M10,12 L20,21 M8,10 L4,7 A3,3 0 1 1 8,10 M8,14 L4,17 A3,3 0 1 0 8,14 M8,10 L10,12 L8,14",
        ["字幕"]="M4,4 H20 Q22,4 22,6 V18 Q22,20 20,20 H4 Q2,20 2,18 V6 Q2,4 4,4 Z M5,12 H9 M12,12 H19 M5,16 H13 M16,16 H19",
        ["保存当前帧"]="M3,7 H7 L9,4 H15 L17,7 H21 V20 H3 Z M16,13 A4,4 0 1 1 8,13 A4,4 0 1 1 16,13 Z",
        ["识别文字"]="M3,8 V4 H8 M16,4 H21 V8 M3,16 V20 H8 M16,20 H21 V16 M8,9 V8 H16 V9 M12,8 V16 M10,16 H14",
        ["定位"]="M12,2 V6 M12,18 V22 M2,12 H6 M18,12 H22 M20,12 A8,8 0 1 1 4,12 A8,8 0 1 1 20,12 Z M14,12 A2,2 0 1 1 10,12 A2,2 0 1 1 14,12 Z",
        ["显示或隐藏文件列表"]="M3,4 H21 V20 H3 Z M9,4 V20 M5,8 H7 M5,11 H7",
        ["向左旋转"]="M4,4 V10 H10 M4,10 A9,9 0 1 1 6,18",
        ["向右旋转"]="M20,4 V10 H14 M20,10 A9,9 0 1 0 18,18",
        ["打开文件"]="M2,17 V5 H9 L12,8 H20 V11 M2,19 L5,11 H22 L19,19 Z",
        ["全屏"]="M3,9 V3 H9 M15,3 H21 V9 M3,15 V21 H9 M15,21 H21 V15"
    };
    internal static FrameworkElement Icon(string label,string fallback,double size=16)
    {
        var key=label.Split(["  ","　"," · "],StringSplitOptions.None)[0];
        if(!Paths.TryGetValue(key,out var path))return Ui.Glyph(fallback,size);
        var view=new Canvas{Width=24,Height=24};
        var stroke=new Path{Data=Geometry.Parse(path),StrokeThickness=1.75,StrokeStartLineCap=PenLineCap.Round,
            StrokeEndLineCap=PenLineCap.Round,StrokeLineJoin=PenLineJoin.Round};
        stroke.SetBinding(Shape.StrokeProperty,new Binding(nameof(Control.Foreground)){
            RelativeSource=new RelativeSource(RelativeSourceMode.FindAncestor,typeof(Control),1)});
        view.Children.Add(stroke);
        return new Viewbox{Width=size+1,Height=size+1,Child=view,IsHitTestVisible=false,VerticalAlignment=VerticalAlignment.Center};
    }
}
