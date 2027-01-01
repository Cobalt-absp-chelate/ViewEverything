using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ViewEverything.Native;

internal sealed class GCodeView : PrintDocument
{
    internal GCodeView(string path,bool preview):base(path,preview)
    {
        Notice("正在读取打印路径…");
        var token=Lifetime.Token;
        _=Run(async()=>{
            var data=await Task.Run(()=>{
                using var file=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                return Toolpath.Read(file,token);
            },token);
            if(!token.IsCancellationRequested)ShowToolpath(data);
        });
    }
}

internal abstract class PrintDocument(string path,bool preview):ToolbarDocument(path,preview)
{
    protected void ShowToolpath(Toolpath data)
    {
        Tools.Children.Clear();
        var canvas=new PathCanvas(data){ClipToBounds=true};
        var number=Ui.Label("",13);
        number.MinWidth=62;
        number.TextAlignment=TextAlignment.Center;
        var slider=new Slider{Minimum=1,Maximum=data.Layers.Count,Value=1,Width=155,TickFrequency=1,
            IsSnapToTickEnabled=true,IsMoveToPointEnabled=true,VerticalAlignment=VerticalAlignment.Center};
        System.Windows.Automation.AutomationProperties.SetName(slider,"打印层");
        void SelectLayer(){
            int n=(int)slider.Value;
            canvas.Show(n-1);
            number.Text=$"{n} / {data.Layers.Count}";
            Notice($"Z {data.Layers[n-1].Z:0.###} mm   ·   {data.MaxX-data.MinX:0.##} × {data.MaxY-data.MinY:0.##} mm   ·   {data.Layers[n-1].Lines.Count:N0} 段"+(data.Limited?"   ·   部分路径":""));
        }
        slider.ValueChanged+=(_,_)=>SelectLayer();
        if(data.Layers.Count>1){
            Tools.Children.Add(Ui.Icon("\uE70E","上一层",()=>slider.Value--));
            Tools.Children.Add(slider);
            Tools.Children.Add(Ui.Icon("\uE70D","下一层",()=>slider.Value++));
            Tools.Children.Add(number);
            Tools.Children.Add(Commands.Split());
        }
        Tool("缩小",()=>canvas.Zoom(.8));
        Tool("放大",()=>canvas.Zoom(1.25));
        Tool("复位",canvas.Reset);
        canvas.MouseWheel+=(_,e)=>{
            if(Keyboard.Modifiers==ModifierKeys.Control || data.Layers.Count==1)canvas.Zoom(e.Delta>0?1.15:1/1.15);
            else slider.Value+=Math.Sign(e.Delta);
            e.Handled=true;
        };
        Layout.Children.Add(canvas);
        SelectLayer();
        ReportSize(new Size(860,680));
    }

    private sealed class PathCanvas : FrameworkElement
    {
        readonly Toolpath data;
        StreamGeometry? drawing;
        double zoom=1;
        Vector pan;
        Point? drag;
        internal PathCanvas(Toolpath path)
        {
            data=path;
            SetResourceReference(InkProperty,"Accent");
            MouseLeftButtonDown+=(_,e)=>{
                if(e.ClickCount==2){Reset();return;}
                drag=e.GetPosition(this);CaptureMouse();
            };
            MouseMove+=(_,e)=>{
                if(drag is not {} old)return;
                Point next=e.GetPosition(this);
                pan+=next-old;drag=next;InvalidateVisual();
            };
            MouseLeftButtonUp+=(_,_)=>ReleaseMouseCapture();
            LostMouseCapture+=(_,_)=>drag=null;
        }
        static readonly DependencyProperty InkProperty=DependencyProperty.Register("Ink",typeof(Brush),typeof(PathCanvas),
            new FrameworkPropertyMetadata(Brushes.SteelBlue,FrameworkPropertyMetadataOptions.AffectsRender));

        internal void Show(int index)
        {
            var geometry=new StreamGeometry();
            using(var ctx=geometry.Open()){
                Point? prior=null;
                foreach(var line in data.Layers[index].Lines){
                    var from=new Point(line.X1,line.Y1);
                    var to=new Point(line.X2,line.Y2);
                    if(prior!=from)ctx.BeginFigure(from,false,false);
                    ctx.LineTo(to,true,false);
                    prior=to;
                }
            }
            geometry.Freeze();
            drawing=geometry;InvalidateVisual();
        }

        internal void Reset(){zoom=1;pan=default;InvalidateVisual();}
        internal void Zoom(double factor){zoom=Math.Clamp(zoom*factor,.05,100);InvalidateVisual();}
        protected override void OnRender(DrawingContext dc)
        {
            var size=RenderSize;
            dc.DrawRectangle(Theme.Brush("Canvas"),null,new Rect(size));
            if(drawing==null || size.Width<24 || size.Height<24)return;
            double scale=.85*zoom*Math.Min(size.Width/Math.Max(.1,data.MaxX-data.MinX),size.Height/Math.Max(.1,data.MaxY-data.MinY));
            double tx=size.Width*.5+pan.X-(data.MinX+data.MaxX)*.5*scale;
            double ty=size.Height*.5+pan.Y+(data.MinY+data.MaxY)*.5*scale;
            double grid=Math.Pow(10,Math.Ceiling(Math.Log10(25/scale)))*scale;
            var rule=new Pen(Theme.Brush("Line"),.6);
            for(double x=tx%grid;x<size.Width;x+=grid)dc.DrawLine(rule,new Point(x,0),new Point(x,size.Height));
            for(double y=ty%grid;y<size.Height;y+=grid)dc.DrawLine(rule,new Point(0,y),new Point(size.Width,y));
            dc.PushTransform(new MatrixTransform(scale,0,0,-scale,tx,ty));
            var stroke=new Pen((Brush)GetValue(InkProperty),Math.Clamp(scale*.28,1.2,5)/scale){LineJoin=PenLineJoin.Round};
            dc.DrawGeometry(null,stroke,drawing);
            dc.Pop();
        }
    }
}
