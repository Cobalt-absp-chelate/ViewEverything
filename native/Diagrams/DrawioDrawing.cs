using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;

namespace ViewEverything.Native;

internal static class DrawioDrawing
{
    static readonly Regex Breaks=new(@"<(?:br\b[^>]*|/(?:div|p|li)\s*)>",RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);
    static readonly Regex Tags=new(@"</?[a-zA-Z][^>]*>",RegexOptions.NonBacktracking);
    static double Number(string? s,double fallback=0) =>
        double.TryParse(s,NumberStyles.Float,CultureInfo.InvariantCulture,out double n) && double.IsFinite(n)
            ? Math.Clamp(n,-1_000_000,1_000_000) : fallback;
    static Point Position(XElement? node)=>new(Number((string?)node?.Attribute("x")),Number((string?)node?.Attribute("y")));
    static Point Center(Rect rect)=>new(rect.X+rect.Width/2,rect.Y+rect.Height/2);
    static Brush? Paint(string value,Brush? fallback)
    {
        if(value is "none" or "transparent")return null;
        if(value.Length is >0 and <=24 && value.All(c=>char.IsAsciiLetterOrDigit(c)||c=='#')){
            try{return Theme.Paint(value);}catch(FormatException){}
        }
        return fallback;
    }

    sealed class Cell
    {
        internal readonly XElement Node, Geometry;
        internal readonly string Id, Parent, Label, Shape;
        readonly Dictionary<string,string> styles=new(StringComparer.OrdinalIgnoreCase);
        internal string Style(string key,string fallback="")=>styles.GetValueOrDefault(key,fallback);
        internal double Value(string key,double fallback=0)=>Number(Style(key),fallback);
        internal bool Edge=> (string?)Node.Attribute("edge")=="1";
        internal bool Vertex=> (string?)Node.Attribute("vertex")=="1";
        internal Rect Bounds;
        internal bool Hidden;
        int state;

        internal Cell(XElement node)
        {
            Node=node;
            Geometry=node.Element("mxGeometry")??new XElement("mxGeometry");
            var wrapper=node.Parent?.Name.LocalName is "object" or "UserObject" ? node.Parent : null;
            Id=(string?)wrapper?.Attribute("id")??(string?)node.Attribute("id")??"";
            Parent=(string?)node.Attribute("parent")??"";
            Hidden=(string?)node.Attribute("visible")=="0";
            foreach(string part in ((string?)node.Attribute("style")??"").Split(';',StringSplitOptions.RemoveEmptyEntries)){
                int equals=part.IndexOf('=');
                if(equals>=0)styles[part[..equals]]=part[(equals+1)..];
                else styles.TryAdd("shape",part);
            }
            Shape=Style("shape").Split('.').Last();
            string label=(string?)wrapper?.Attribute("label")??(string?)node.Attribute("value")??"";
            if(label.Length>8192)label=label[..8192];
            if(Style("html")=="1" || label.StartsWith('<'))
                label=WebUtility.HtmlDecode(Tags.Replace(Breaks.Replace(label,"\n"),""));
            Label=label.Trim();
        }

        internal void Resolve(Dictionary<string,Cell> cells,int depth=0)
        {
            if(state==2)return;
            if(depth>64 || state==1)throw new InvalidDataException("图表分组层级异常。");
            state=1;
            Point p=Position(Geometry);
            if(cells.TryGetValue(Parent,out var parent)){
                parent.Resolve(cells,depth+1);
                Hidden|=parent.Hidden || (string?)parent.Node.Attribute("collapsed")=="1";
                if((string?)Geometry.Attribute("relative")=="1" && !Edge)
                    p=new Point(p.X*parent.Bounds.Width,p.Y*parent.Bounds.Height);
                p+= (Vector)parent.Bounds.Location;
            }
            if(!Edge)p+=(Vector)Position(Geometry.Elements("mxPoint").FirstOrDefault(n=>(string?)n.Attribute("as")=="offset"));
            Bounds=new Rect(p,new Size(Math.Max(0,Number((string?)Geometry.Attribute("width"))),
                                       Math.Max(0,Number((string?)Geometry.Attribute("height")))));
            state=2;
        }

        internal Pen? Stroke()
        {
            var line=Paint(Style("strokeColor"),Shape is "text" or "edgeLabel" or "group" ? null : Brushes.Black);
            if(line==null)return null;
            var pen=new Pen(line,Math.Clamp(Value("strokeWidth",1),.1,40)){LineJoin=PenLineJoin.Round};
            if(Style("dashed")=="1")pen.DashStyle=DashStyles.Dash;
            return pen;
        }
    }

    internal static DrawingImage Render(DrawioPage page,CancellationToken token)
    {
        var model=page.Model(token);
        var root=model.Element("root")??throw new InvalidDataException("无法读取图表对象。");
        var ordered=new List<Cell>();
        var cells=new Dictionary<string,Cell>(StringComparer.Ordinal);
        int labels=0;
        foreach(var node in root.Descendants("mxCell")){
            token.ThrowIfCancellationRequested();
            var cell=new Cell(node);
            if(ordered.Count>=20_000 || (labels+=cell.Label.Length)>1_000_000)
                throw new InvalidDataException("单页图表对象或文字过多。");
            ordered.Add(cell);
            if(cell.Id.Length>0)cells[cell.Id]=cell;
        }
        foreach(var cell in ordered)cell.Resolve(cells);

        var content=new DrawingGroup();
        using(var dc=content.Open()){
            var edgeLabels=new List<(Cell Label,Cell Edge)>();
            foreach(var cell in ordered){
                token.ThrowIfCancellationRequested();
                if(cell.Hidden || !cell.Vertex && !cell.Edge)continue;
                if(cell.Vertex && cells.TryGetValue(cell.Parent,out var link) && link.Edge){
                    edgeLabels.Add((cell,link));
                    continue;
                }
                double opacity=Math.Clamp(cell.Value("opacity",100)/100,0,1);
                if(opacity<1)dc.PushOpacity(opacity);
                if(cell.Edge)DrawEdge(dc,cell,cells);
                else if(cell.Shape!="group")DrawVertex(dc,cell);
                if(opacity<1)dc.Pop();
            }
            foreach(var (label,edge) in edgeLabels){
                var offset=Position(label.Geometry.Elements("mxPoint").FirstOrDefault(n=>(string?)n.Attribute("as")=="offset"));
                DrawLabel(dc,label,new Rect(Center(edge.Bounds)+(Vector)offset,new Size()),true);
            }
        }
        var area=content.Bounds;
        if(area.IsEmpty)area=new Rect(0,0,640,400);
        area.Inflate(24,24);
        if(area.Width>2_000_000 || area.Height>2_000_000)throw new InvalidDataException("图表画布过大。");
        var result=new DrawingGroup();
        using(var dc=result.Open()){
            dc.DrawRectangle(Paint((string?)model.Attribute("background")??"",Brushes.White)??Brushes.White,null,area);
            dc.DrawDrawing(content);
        }
        var image=new DrawingImage(result);
        image.Freeze();
        return image;
    }

    static void DrawVertex(DrawingContext dc,Cell c)
    {
        var r=c.Bounds;
        var mid=Center(r);
        double angle=c.Value("rotation");
        if(angle!=0)dc.PushTransform(new RotateTransform(angle,mid.X,mid.Y));
        var fill=Paint(c.Style("fillColor"),c.Shape is "text" or "edgeLabel" or "line"?null:Brushes.White);
        var pen=c.Stroke();
        var label=r;
        void Polygon(params Point[] points)=>dc.DrawGeometry(fill,pen,Path(points,true));
        switch(c.Shape){
            case "ellipse": case "doubleEllipse":
                dc.DrawEllipse(fill,pen,mid,r.Width/2,r.Height/2);
                if(c.Shape=="doubleEllipse")dc.DrawEllipse(null,pen,mid,Math.Max(0,r.Width/2-4),Math.Max(0,r.Height/2-4));
                break;
            case "rhombus":case "diamond":
                Polygon(new(mid.X,r.Top),new(r.Right,mid.Y),new(mid.X,r.Bottom),new(r.Left,mid.Y));break;
            case "triangle":
                Polygon(r.TopLeft,new(r.Right,mid.Y),r.BottomLeft);break;
            case "hexagon":
                double inset=r.Width*.2;
                Polygon(new(r.Left+inset,r.Top),new(r.Right-inset,r.Top),new(r.Right,mid.Y),new(r.Right-inset,r.Bottom),new(r.Left+inset,r.Bottom),new(r.Left,mid.Y));break;
            case "parallelogram":
                Polygon(new(r.Left+r.Width*.18,r.Top),r.TopRight,new(r.Right-r.Width*.18,r.Bottom),r.BottomLeft);break;
            case "cylinder":case "cylinder3":
                double h=Math.Min(10,r.Height/5);
                dc.DrawEllipse(fill,pen,new Point(mid.X,r.Bottom-h),r.Width/2,h);
                dc.DrawRectangle(fill,null,new Rect(r.Left,r.Top+h,r.Width,r.Height-2*h));
                if(pen!=null)foreach(var x in new[]{r.Left,r.Right})dc.DrawLine(pen,new Point(x,r.Top+h),new Point(x,r.Bottom-h));
                dc.DrawEllipse(fill,pen,new Point(mid.X,r.Top+h),r.Width/2,h);break;
            case "line":
                if(pen!=null)dc.DrawLine(pen,new Point(r.Left,mid.Y),new Point(r.Right,mid.Y));break;
            case "swimlane":
                dc.DrawRectangle(Paint(c.Style("swimlaneFillColor"),null),pen,r);
                label.Height=Math.Clamp(c.Value("startSize",30),0,r.Height);
                dc.DrawRectangle(fill,pen,label);break;
            default:
                double radius=c.Style("rounded")=="1"?Math.Min(r.Width,r.Height)*Math.Clamp(c.Value("arcSize",15)/100,0,.5):0;
                dc.DrawRoundedRectangle(fill,pen,r,radius,radius);break;
        }
        DrawLabel(dc,c,label,false);
        if(angle!=0)dc.Pop();
    }

    static StreamGeometry Path(IReadOnlyList<Point> points,bool closed)
    {
        var path=new StreamGeometry();
        using var data=path.Open();
        data.BeginFigure(points[0],closed,closed);
        for(int i=1;i<points.Count;i++)data.LineTo(points[i],true,false);
        return path;
    }

    static Point Anchor(Cell? shape,Point toward,Point fallback,Cell edge,string prefix)
    {
        if(shape==null)return fallback;
        var r=shape.Bounds;
        var center=Center(r);
        if(edge.Style(prefix+"X")!="" || edge.Style(prefix+"Y")!="")
            return new Point(r.Left+r.Width*edge.Value(prefix+"X",.5),r.Top+r.Height*edge.Value(prefix+"Y",.5));
        Vector v=toward-center;
        if(v.Length<.001 || r.Width<.001 || r.Height<.001)return center;
        double x=Math.Abs(2*v.X/r.Width),y=Math.Abs(2*v.Y/r.Height);
        double denom=shape.Shape switch{"ellipse"=>Math.Sqrt(x*x+y*y),"rhombus"=>x+y,_=>Math.Max(x,y)};
        return center+v/denom;
    }

    static void DrawEdge(DrawingContext dc,Cell c,Dictionary<string,Cell> cells)
    {
        Cell? Lookup(string key)=>cells.GetValueOrDefault((string?)c.Node.Attribute(key)??"");
        var from=Lookup("source");var to=Lookup("target");
        Vector origin=cells.TryGetValue(c.Parent,out var parent)?(Vector)parent.Bounds.Location:new Vector();
        Point End(Cell? node,string kind)=>node!=null?Center(node.Bounds):
            Position(c.Geometry.Elements("mxPoint").FirstOrDefault(p=>(string?)p.Attribute("as")==kind))+origin;
        Point start=End(from,"sourcePoint"),end=End(to,"targetPoint");
        var points=new List<Point>{start};
        foreach(var p in c.Geometry.Elements("Array").Elements("mxPoint"))points.Add(Position(p)+origin);
        if(points.Count==1 && c.Style("edgeStyle") is "orthogonalEdgeStyle" or "elbowEdgeStyle" or "entityRelationEdgeStyle"
            && Math.Abs(start.X-end.X)>.01 && Math.Abs(start.Y-end.Y)>.01){
            if(Math.Abs(start.X-end.X)>Math.Abs(start.Y-end.Y)){
                double x=(start.X+end.X)/2;
                points.Add(new(x,start.Y));points.Add(new(x,end.Y));
            }else{
                double y=(start.Y+end.Y)/2;
                points.Add(new(start.X,y));points.Add(new(end.X,y));
            }
        }
        points.Add(end);
        points[0]=Anchor(from,points[1],start,c,"exit");
        points[^1]=Anchor(to,points[^2],end,c,"entry");
        if(c.Stroke() is {} pen){
            dc.DrawGeometry(null,pen,Path(points,false));
            void Arrow(Point tip,Point previous,string style){
                Vector along=tip-previous;
                if(style=="none"||along.Length<.01)return;
                along.Normalize();
                along*=Math.Clamp(7+pen.Thickness,6,26);
                var side=new Vector(-along.Y,along.X)*.44;
                if(style=="oval")dc.DrawEllipse(pen.Brush,null,tip-along*.4,along.Length*.4,along.Length*.4);
                else if(style.StartsWith("open",StringComparison.Ordinal))dc.DrawGeometry(null,pen,Path([tip-along-side,tip,tip-along+side],false));
                else dc.DrawGeometry(pen.Brush,null,Path([tip-along-side,tip,tip-along+side],true));
            }
            Arrow(points[0],points[1],c.Style("startArrow","none"));
            Arrow(points[^1],points[^2],c.Style("endArrow","classic"));
        }
        // Label coordinates are relative to the length of the routed polyline.
        double total=0;
        for(int i=1;i<points.Count;i++)total+=(points[i]-points[i-1]).Length;
        double remaining=total*Math.Clamp((Number((string?)c.Geometry.Attribute("x"))+1)/2,0,1);
        Point mid=points[0];
        for(int i=1;i<points.Count;i++){
            Vector segment=points[i]-points[i-1];
            if(segment.Length<.001)continue;
            if(remaining<=segment.Length || i==points.Count-1){
                double y=Number((string?)c.Geometry.Attribute("y"));
                mid=points[i-1]+(remaining*segment+new Vector(segment.Y,-segment.X)*y)/segment.Length;
                break;
            }
            remaining-=segment.Length;
        }
        mid+=(Vector)Position(c.Geometry.Elements("mxPoint").FirstOrDefault(p=>(string?)p.Attribute("as")=="offset"));
        c.Bounds=new Rect(mid,new Size());
        DrawLabel(dc,c,c.Bounds,true);
    }

    static void DrawLabel(DrawingContext dc,Cell c,Rect box,bool edge)
    {
        if(c.Label.Length==0)return;
        int style=(int)c.Value("fontStyle");
        double size=Math.Clamp(c.Value("fontSize",12),4,200);
        var typeface=new Typeface(new FontFamily("Arial, Microsoft YaHei UI"),(style&2)!=0?FontStyles.Italic:FontStyles.Normal,
            (style&1)!=0?FontWeights.Bold:FontWeights.Normal,FontStretches.Normal);
        var text=new FormattedText(c.Label,CultureInfo.CurrentUICulture,FlowDirection.LeftToRight,typeface,size,
            Paint(c.Style("fontColor"),Brushes.Black)??Brushes.Black,1);
        if((style&4)!=0)text.SetTextDecorations(TextDecorations.Underline);
        bool wrap=!edge && c.Style("whiteSpace")=="wrap" && box.Width>10;
        if(wrap)text.MaxTextWidth=Math.Min(100000,box.Width-6);
        double width=wrap?text.MaxTextWidth:text.Width;
        double x=c.Style("align") switch{"left"=>box.Left+3,"right"=>box.Right-width-3,_=>Center(box).X-width/2};
        double y=c.Style("verticalAlign") switch{"top"=>box.Top+2,"bottom"=>box.Bottom-text.Height-2,_=>Center(box).Y-text.Height/2};
        if(wrap)text.TextAlignment=c.Style("align") switch{"left"=>TextAlignment.Left,"right"=>TextAlignment.Right,_=>TextAlignment.Center};
        if(edge)dc.DrawRectangle(Brushes.White,null,new Rect(x-3,y-1,width+6,text.Height+2));
        dc.DrawText(text,new Point(x,y));
    }
}
