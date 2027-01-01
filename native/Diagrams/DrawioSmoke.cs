#if DEBUG
using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;

namespace ViewEverything.Native;

internal static class DrawioSmoke
{
    internal static string Check(string folder,Action<bool,string> check)
    {
        const string xml="""
            <mxGraphModel><root><mxCell id="0"/><mxCell id="1" parent="0"/>
            <mxCell id="2" value="开始" style="rounded=1;fillColor=#dae8fc;strokeColor=#6c8ebf" vertex="1" parent="1">
            <mxGeometry x="10" y="10" width="100" height="54" as="geometry"/></mxCell>
            <object id="3" label="&lt;b&gt;完成&lt;/b&gt;"><mxCell style="ellipse;html=1;fillColor=#d5e8d4" vertex="1" parent="1">
            <mxGeometry x="230" y="10" width="100" height="54" as="geometry"/></mxCell></object>
            <mxCell id="4" edge="1" parent="1" source="2" target="3" value="验证">
            <mxGeometry relative="1" as="geometry"/></mxCell></root></mxGraphModel>
            """;
        var path=Path.Combine(folder,"process.drawio");
        using var bytes=new MemoryStream();
        using(var zip=new DeflateStream(bytes,CompressionLevel.Fastest,true))
            zip.Write(Encoding.UTF8.GetBytes(Uri.EscapeDataString(xml)));
        new XElement("mxfile",
            new XElement("diagram",new XAttribute("name","流程"),XElement.Parse(xml)),
            new XElement("diagram",new XAttribute("name","压缩页"),Convert.ToBase64String(bytes.ToArray()))).Save(path);
        var pages=DrawioPage.Open(path,CancellationToken.None);
        check(pages.Length==2 && pages[1].Name=="压缩页","draw.io pages");
        var a=DrawioDrawing.Render(pages[0],CancellationToken.None);
        var b=DrawioDrawing.Render(pages[1],CancellationToken.None);
        check(a.IsFrozen && b.IsFrozen && a.Width==b.Width && a.Height==b.Height && a.Width>360 && a.Height>100,
            "draw.io XML and compressed pages");
        var vector=new DrawingVisual();
        using(var dc=vector.RenderOpen())dc.DrawImage(b,new System.Windows.Rect(0,0,b.Width,b.Height));
        var frame=new RenderTargetBitmap((int)b.Width,(int)b.Height,96,96,PixelFormats.Pbgra32);
        frame.Render(vector);
        byte[] pixel=new byte[4];
        frame.CopyPixels(new System.Windows.Int32Rect(40,40,1,1),pixel,4,0);
        check(pixel[0]>pixel[2] && pixel[3]==255,"draw.io shape fill");
        var cyclic=XElement.Parse("<mxGraphModel><root><mxCell id='a' parent='b'/><mxCell id='b' parent='a'/></root></mxGraphModel>");
        bool rejected=false;
        try{DrawioDrawing.Render(new DrawioPage("cycle",cyclic),CancellationToken.None);}
        catch(InvalidDataException){rejected=true;}
        check(rejected,"draw.io cyclic group rejected");
        return path;
    }
}
#endif
