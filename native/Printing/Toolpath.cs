using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;

namespace ViewEverything.Native;

// Keep only XY tool motion. G-code is treated as data, including macros and printer commands.
internal sealed class Toolpath
{
    internal readonly record struct Segment(float X1,float Y1,float X2,float Y2);
    internal sealed record Layer(double Z,List<Segment> Lines);
    internal readonly List<Layer> Layers=[];
    internal double MinX=double.MaxValue,MinY=double.MaxValue,MaxX=double.MinValue,MaxY=double.MinValue;
    internal int Count;
    internal bool Limited;

    private void Add(double z,double x,double y,double x2,double y2)
    {
        if(Count>=3_000_000 || Layers.Count>=60_000){Limited=true;return;}
        if(x==x2 && y==y2)return;
        if(!double.IsFinite(x+y+x2+y2+z) || Math.Max(Math.Max(Math.Abs(x),Math.Abs(y)),Math.Max(Math.Abs(x2),Math.Abs(y2)))>1e7)return;
        if(Layers.Count==0 || Math.Abs(z-Layers[^1].Z)>.001)Layers.Add(new Layer(z,[]));
        Layers[^1].Lines.Add(new((float)x,(float)y,(float)x2,(float)y2));
        MinX=Math.Min(MinX,Math.Min(x,x2));MaxX=Math.Max(MaxX,Math.Max(x,x2));
        MinY=Math.Min(MinY,Math.Min(y,y2));MaxY=Math.Max(MaxY,Math.Max(y,y2));
        Count++;
    }

    internal static Toolpath Read(Stream input,CancellationToken token)
    {
        using var reader=new StreamReader(input,System.Text.Encoding.UTF8,true,65536,true);
        var result=new Toolpath();
        double x=0,y=0,z=0,e=0,unit=1;
        bool relative=false,relativeE=false,printing=false;
        int motion=-1,lines=0;
        Span<double> args=stackalloc double[26];
        var inputLines=new Lines(reader);
        while(!result.Limited && inputLines.Next(out var line)){
            if((++lines&255)==0)token.ThrowIfCancellationRequested();
            if(lines>10_000_000){result.Limited=true;break;}
            var code=line.TrimStart();
            if(code.IsEmpty || code[0] is ';' or '%' or '#')continue;
            args.Fill(double.NaN);
            for(int ix=0;ix<code.Length;){
                char c=char.ToUpperInvariant(code[ix++]);
                if(c is ';' or '*')break;
                if(c=='('){while(ix<code.Length && code[ix++]!=')'){}continue;}
                if(c<'A'||c>'Z')continue;
                while(ix<code.Length && code[ix]==' ')ix++;
                int start=ix;
                if(ix<code.Length && code[ix] is '-' or '+')ix++;
                while(ix<code.Length && (char.IsAsciiDigit(code[ix]) || code[ix]=='.'))ix++;
                if(double.TryParse(code[start..ix],NumberStyles.AllowLeadingSign|NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture,out var number) && double.IsFinite(number))args[c-'A']=number;
            }
            var g=args['G'-'A'];var m=args['M'-'A'];
            if(m==82 || m==83){relativeE=m==83;continue;}
            if(!double.IsNaN(m))continue;
            if(g==90 || g==91){relative=relativeE=g==91;continue;}
            if(g==20 || g==21){unit=g==20?25.4:1;continue;}
            if(g==28){x=y=z=0;continue;}
            if(g is 0 or 1 or 2 or 3)motion=(int)g;
            else if(!double.IsNaN(g) && g!=92)continue;
            if(g!=92 && motion<0)continue;
            double Coord(double before,double val,bool rel)=>double.IsNaN(val)?before:val*unit+(rel && g!=92?before:0);
            double nx=Coord(x,args['X'-'A'],relative),ny=Coord(y,args['Y'-'A'],relative);
            double nz=Coord(z,args['Z'-'A'],relative),ne=Coord(e,args['E'-'A'],relativeE);
            bool depositing=ne>e && (nx!=x || ny!=y || motion is 2 or 3);
            if(g!=92 && motion!=0 && (!printing || depositing)){
                if(depositing && !printing){printing=true;result=new Toolpath();}
                if(motion is 2 or 3)result.Arc(nz,x,y,nx,ny,args['I'-'A']*unit,args['J'-'A']*unit,args['R'-'A']*unit,motion==2);
                else result.Add(nz,x,y,nx,ny);
            }
            x=nx;y=ny;z=nz;e=ne;
        }
        token.ThrowIfCancellationRequested();
        if(result.Count==0)throw new InvalidDataException("文件中没有可显示的加工路径。");
        return result;
    }

    // Slicer thumbnails can contain long base64 comments. Reuse a bounded line buffer.
    private sealed class Lines(StreamReader reader)
    {
        readonly char[] buffer=new char[65536];
        int start,end;
        internal bool Next(out ReadOnlySpan<char> line)
        {
            while(true){
                var remainder=buffer.AsSpan(start,end-start);
                int split=remainder.IndexOfAny('\r','\n');
                if(split>=0){
                    line=remainder[..split];
                    start+=split+1;
                    if(start<end && buffer[start-1]=='\r' && buffer[start]=='\n')start++;
                    return true;
                }
                if(remainder.Length==buffer.Length)throw new InvalidDataException("单行打印指令过长。");
                if(start>0)remainder.CopyTo(buffer);
                start=0;end=remainder.Length;
                int read=reader.Read(buffer,end,buffer.Length-end);
                if(read==0){line=buffer.AsSpan(0,end);start=end;return end>0;}
                end+=read;
            }
        }
    }

    private void Arc(double z,double x,double y,double endX,double endY,double i,double j,double r,bool clockwise)
    {
        if(double.IsFinite(r)){
            double dx=endX-x,dy=endY-y,d=Math.Sqrt(dx*dx+dy*dy);
            if(d==0 || d>2*Math.Abs(r)){Add(z,x,y,endX,endY);return;}
            double h=Math.Sqrt(Math.Max(0,r*r-d*d/4))/d*(clockwise?-1:1)*Math.Sign(r);
            i=dx/2-dy*h;j=dy/2+dx*h;
        }
        if(!double.IsFinite(i))i=0;
        if(!double.IsFinite(j))j=0;
        double cx=x+i,cy=y+j,radius=Math.Sqrt(i*i+j*j);
        if(radius<=.00001 || !double.IsFinite(radius)){Add(z,x,y,endX,endY);return;}
        double start=Math.Atan2(-j,-i),sweep=Math.Atan2(endY-cy,endX-cx)-start;
        if(clockwise && sweep>=0)sweep-=Math.Tau;
        if(!clockwise && sweep<=0)sweep+=Math.Tau;
        int steps=(int)Math.Clamp(Math.Ceiling(Math.Abs(sweep)*Math.Sqrt(radius/.15)),4,512);
        for(int index=1;index<=steps && !Limited;index++){
            double angle=start+sweep*index/steps;
            double nx=index==steps?endX:cx+radius*Math.Cos(angle),ny=index==steps?endY:cy+radius*Math.Sin(angle);
            Add(z,x,y,nx,ny);x=nx;y=ny;
        }
    }
}
