using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace ViewEverything.Native;

internal sealed partial class ModelView
{
    readonly Grid projection=new(){ClipToBounds=true};
    readonly GroundGrid ground=new();
    readonly AxisCompass compass=new(){Width=112,Height=112,HorizontalAlignment=HorizontalAlignment.Left,
        VerticalAlignment=VerticalAlignment.Bottom,Margin=new Thickness(10,0,0,8)};
    Point3D floorCenter;
    bool guidesReady;
    readonly Button scaleLabel=new(){Padding=new Thickness(8,3,8,3),Height=32};
    string? declaredUnit;
    string chosenUnit="模型单位",dimensions="";
    double lastStep;
    string Unit=>declaredUnit??chosenUnit;

    void ShowDimensions()
    {
        lastStep=0;
        scaleLabel.IsHitTestVisible=scaleLabel.Focusable=declaredUnit==null;
        Notice($"{dimensions} {Unit}");
    }

    void ChooseUnit()
    {
        if(declaredUnit!=null)return;
        var menu=new ContextMenu{PlacementTarget=scaleLabel,Placement=System.Windows.Controls.Primitives.PlacementMode.Top};
        foreach(var name in new[]{"模型单位","mm","cm","m","in","ft"}){
            var item=new MenuItem{Header=name,IsChecked=name==chosenUnit};
            item.Click+=(_,_)=>{chosenUnit=name;ShowDimensions();UpdateGuides();};
            menu.Items.Add(item);
        }
        menu.IsOpen=true;
    }

    void AddGuides(Grid area)
    {
        area.Children.Add(projection);
        projection.Children.Add(ground);
        projection.Children.Add(viewport);
        projection.Children.Add(compass);
        compass.Selected=FaceAxis;
        var switches=new StackPanel{Orientation=Orientation.Horizontal};
        void Toggle(string label,FrameworkElement layer)
        {
            var button=Ui.Icon("",label,()=>{
                layer.Visibility=layer.Visibility==Visibility.Visible?Visibility.Collapsed:Visibility.Visible;
                UpdateGuides();
            });
            button.SetResourceReference(StyleProperty,"Plain");
            button.Padding=new Thickness(6);
            button.Width=34;button.Height=32;
            void Sync(){
                bool on=layer.Visibility==Visibility.Visible;
                button.SetResourceReference(ForegroundProperty,on?"Accent":"Muted");
                button.ToolTip=(on?"隐藏":"显示")+label;
                System.Windows.Automation.AutomationProperties.SetHelpText(button,button.ToolTip.ToString());
            }
            button.Click+=(_,_)=>Sync();
            Sync();
            switches.Children.Add(button);
        }
        Toggle("底面网格",ground);
        Toggle("坐标轴",compass);
        switches.Children.Insert(1,Commands.Split());
        scaleLabel.SetResourceReference(StyleProperty,"Plain");
        scaleLabel.ToolTip="指定模型单位";
        scaleLabel.Click+=(_,_)=>ChooseUnit();
        switches.Children.Insert(0,scaleLabel);
        var panel=new Border{Child=switches,Padding=new Thickness(4,2,4,2),Margin=new Thickness(12),
            HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Bottom,
            BorderThickness=new Thickness(1),Background=Theme.Paint("#E8FFFFFF")};
        panel.SetResourceReference(Border.CornerRadiusProperty,"Radius");
        panel.SetResourceReference(Border.BorderBrushProperty,"Line");
        projection.Children.Add(panel);
    }

    void UpdateGuides()
    {
        if(!guidesReady || showingPath || viewport.ActualWidth<=0 || viewport.ActualHeight<=0)return;
        var transform=model.Transform.Value;
        Vector3D x=transform.Transform(new Vector3D(radius,0,0));
        Vector3D y=transform.Transform(new Vector3D(0,radius,0));
        Vector3D z=transform.Transform(new Vector3D(0,0,radius));
        if(compass.Visibility==Visibility.Visible)compass.SetAxes(x,y,z);
        if(ground.Visibility!=Visibility.Visible){scaleLabel.Visibility=Visibility.Collapsed;return;}
        double pixels=viewport.ActualWidth/camera.Width;
        var center3D=transform.Transform(floorCenter);
        var middle=new Point(viewport.ActualWidth*.5+(center3D.X-camera.Position.X)*pixels,
            viewport.ActualHeight*.5-(center3D.Y-camera.Position.Y)*pixels);
        var depth=zUp?y:z;
        double step=ground.Project(middle,new Vector(x.X,-x.Y),new Vector(depth.X,-depth.Y),pixels,radius);
        scaleLabel.Visibility=step>0?Visibility.Visible:Visibility.Collapsed;
        if(step>0 && lastStep!=step){
            lastStep=step;
            scaleLabel.Content=$"每格 {step:G5} {Unit}"+(declaredUnit==null?" ▾":"");
        }
    }

    // Project the orthographic ground plane behind the mesh. No extra 3D
    // surfaces, z-fighting, scene hit tests or export geometry are needed.
    sealed class GroundGrid:FrameworkElement
    {
        static readonly Pen Fine=Stroke("#354C6476",.72),Major=Stroke("#58506B7F",1);
        static readonly Pen Center=Stroke("#78506B7F",1.15);
        Point origin;
        Vector u,v;
        double extent,spacing;
        internal GroundGrid(){IsHitTestVisible=false;SnapsToDevicePixels=false;}
        internal double Project(Point middle,Vector x,Vector depth,double pixels,double radius)
        {
            origin=middle;u=x;v=depth;
            extent=1.58*pixels;
            double slope=Math.Abs(Vector.CrossProduct(u,v));
            double ideal=Math.Max(28,5/Math.Max(.015,slope))*radius/pixels;
            double decade=Math.Pow(10,Math.Floor(Math.Log10(ideal)));
            double unit=ideal/decade;
            double step=decade*(unit<1.5?1:unit<3.5?2:unit<7.5?5:10);
            spacing=step*pixels/radius;
            InvalidateVisual();
            return slope<.015?0:step;
        }
        protected override void OnRender(DrawingContext dc)
        {
            if(!(spacing>0) || !double.IsFinite(spacing+extent))return;
            double slope=Math.Abs(Vector.CrossProduct(u,v));
            if(slope<.015){
                dc.DrawLine(Major,origin-new Vector(extent,0),origin+new Vector(extent,0));
                return;
            }
            int count=(int)Math.Ceiling(extent/spacing);
            double edge=count*spacing;
            dc.PushOpacity(Math.Min(1,slope*6));
            void Lines(Vector step,Vector along){
                // Cull offscreen lines before recording drawing commands at high zoom.
                double determinant=Vector.CrossProduct(step,along);
                double focus=Vector.CrossProduct(new Point(ActualWidth*.5,ActualHeight*.5)-origin,along)/determinant;
                double reach=(ActualWidth*Math.Abs(along.Y)+ActualHeight*Math.Abs(along.X))/(2*slope);
                int first=Math.Max(-count,(int)Math.Floor((focus-reach)/spacing));
                int last=Math.Min(count,(int)Math.Ceiling((focus+reach)/spacing));
                for(int i=first;i<=last;i++){
                    var p=origin+step*(i*spacing);
                    dc.DrawLine(i==0?Center:i%5==0?Major:Fine,p-along*edge,p+along*edge);
                }
            }
            Lines(u,v);Lines(v,u);
            dc.Pop();
        }
    }

    static Pen Stroke(string color,double width)
    {
        var pen=new Pen(Theme.Paint(color),width){StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round};
        pen.Freeze();return pen;
    }

    sealed class AxisCompass:FrameworkElement
    {
        static readonly Pen[] Axes=[Stroke("#CF374B",2.25),Stroke("#13845B",2.25),Stroke("#236CDF",2.25)];
        static readonly Brush Paper=Theme.Paint("#E6FFFFFF");
        readonly Vector3D[] directions=new Vector3D[3];
        readonly FormattedText?[] letters=new FormattedText?[3];
        readonly Point[] centers=new Point[3];
        int hover=-1;
        internal Action<int>? Selected;
#if DEBUG
        internal void ClickAxis(int index)=>SelectAt(centers[index]);
#endif
        internal AxisCompass(){Cursor=Cursors.Hand;}
        internal int AxisAt(Point p)
        {
            int hit=-1;
            double best=14*14;
            for(int i=0;i<3;i++){
                double distance=(p-centers[i]).LengthSquared;
                if(distance<best){best=distance;hit=i;}
            }
            return hit;
        }
        protected override HitTestResult? HitTestCore(PointHitTestParameters hit)=>
            AxisAt(hit.HitPoint)<0?null:new PointHitTestResult(this,hit.HitPoint);
        protected override void OnMouseMove(MouseEventArgs e)
        {
            int next=AxisAt(e.GetPosition(this));
            if(hover!=next){hover=next;InvalidateVisual();}
        }
        protected override void OnMouseLeave(MouseEventArgs e){hover=-1;InvalidateVisual();}
        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            e.Handled=true;
            SelectAt(e.GetPosition(this));
        }
        void SelectAt(Point point)
        {
            int index=AxisAt(point);
            if(index<0)return;
            Selected?.Invoke(index);
        }
        internal void SetAxes(Vector3D x,Vector3D y,Vector3D z)
        {
            directions[0]=x;directions[1]=y;directions[2]=z;
            InvalidateVisual();
        }
        protected override void OnRender(DrawingContext dc)
        {
            var center=new Point(ActualWidth*.5,ActualHeight*.5);
            double dpi=VisualTreeHelper.GetDpi(this).PixelsPerDip;
            Span<Vector> labels=stackalloc Vector[3];
            for(int i=0;i<3;i++){
                var d=directions[i];
                var vector=new Vector(d.X,-d.Y);
                labels[i]=vector.Length<.18?default:vector*40;
                var end=center+vector*33;
                var pen=Axes[i];
                if(vector.Length>.18){
                    dc.PushOpacity(.3);
                    dc.DrawLine(pen,center,center-vector*18);
                    dc.Pop();
                    dc.DrawLine(pen,center,end);
                }
            }
            // Separate nearly coincident projections without moving the axes.
            for(int i=0;i<3;i++)for(int j=0;j<i;j++){
                var axis=labels[i]+labels[j];
                if((labels[i]-labels[j]).LengthSquared>=22*22 || axis.LengthSquared<1)continue;
                axis.Normalize();
                var middle=axis*Math.Min(33,(labels[i]+labels[j]).Length*.5);
                var shift=axis*(directions[i].Z>directions[j].Z?11:-11);
                labels[i]=middle+shift;
                labels[j]=middle-shift;
            }
            dc.DrawEllipse(Brushes.White,null,center,3,3);
            for(int i=0;i<3;i++){
                var pt=centers[i]=center+labels[i];
                var pen=Axes[i];
                double size=hover==i?11:9;
                dc.DrawEllipse(hover==i?Brushes.White:Paper,pen,pt,size,size);
                var label=letters[i]??=new FormattedText("XYZ"[i].ToString(),CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,new Typeface(new FontFamily("Segoe UI"),FontStyles.Normal,FontWeights.Bold,FontStretches.Normal),
                    12,pen.Brush,dpi);
                label.PixelsPerDip=dpi;
                dc.DrawText(label,new Point(pt.X-label.Width*.5,pt.Y-label.Height*.5));
            }
        }
    }
}
