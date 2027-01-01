using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Xml;
using System.Xml.Linq;

namespace ViewEverything.Native;

// A compressed diagrams.net page is base64(raw DEFLATE(encodeURIComponent(xml))).
// Keep unopened pages compressed and inflate only the selected page.
internal sealed record DrawioPage(string Name, XElement Content)
{
    const int MaxBytes = 32 * 1024 * 1024;
    static XmlReaderSettings Settings() => new()
    {
        DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
        MaxCharactersInDocument = MaxBytes, IgnoreComments = true, IgnoreProcessingInstructions = true
    };

    internal static DrawioPage[] Open(string path, CancellationToken token)
    {
        using var stream = new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite | FileShare.Delete);
        if(stream.Length>MaxBytes)throw new InvalidDataException("图表文件超过 32 MB。");
        using var reader = XmlReader.Create(stream,Settings());
        var root = Read(reader,token);
        if(root.Name.LocalName is "mxGraphModel" or "diagram")return [new("第 1 页",root)];
        if(root.Name.LocalName!="mxfile")throw new InvalidDataException("无法识别此图表。");
        var pages = root.Elements("diagram").Select((node,index) =>
            new DrawioPage((string?)node.Attribute("name") ?? $"第 {index+1} 页",node)).ToArray();
        if(pages.Length==0)throw new InvalidDataException("图表中没有页面。");
        return pages;
    }

    static XElement Read(XmlReader reader,CancellationToken token)
    {
        // Build a bounded tree without resolving entities or following external resources.
        XElement? root=null, parent=null;
        int count=0;
        while(reader.Read()){
            token.ThrowIfCancellationRequested();
            if(reader.Depth>80 || ++count>350_000 || reader.AttributeCount>256)
                throw new InvalidDataException("图表结构过于复杂。");
            if(reader.NodeType==XmlNodeType.Element){
                var node=new XElement(reader.LocalName);
                if(reader.MoveToFirstAttribute()){
                    do{
                        if(reader.NamespaceURI.Length==0)node.SetAttributeValue(reader.LocalName,reader.Value);
                    }while(reader.MoveToNextAttribute());
                    reader.MoveToElement();
                }
                root??=node;
                parent?.Add(node);
                if(!reader.IsEmptyElement)parent=node;
            }
            else if(reader.NodeType==XmlNodeType.EndElement)parent=parent?.Parent;
            else if(reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA)parent?.Add(new XText(reader.Value));
        }
        return root ?? throw new InvalidDataException("图表为空。");
    }

    internal XElement Model(CancellationToken token)
    {
        if(Content.Name=="mxGraphModel")return Content;
        if(Content.Element("mxGraphModel") is {} inline)return inline;
        string text=Content.Value.Trim();
        if(text.Length==0)return new XElement("mxGraphModel",new XElement("root"));
        if(!text.StartsWith('<') && !text.StartsWith("%3C",StringComparison.OrdinalIgnoreCase)){
            using var source=new MemoryStream(Convert.FromBase64String(text),false);
            using var inflate=new DeflateStream(source,CompressionMode.Decompress);
            using var output=new MemoryStream();
            byte[] buffer=new byte[32768];
            int n;
            while((n=inflate.Read(buffer))>0){
                token.ThrowIfCancellationRequested();
                if(output.Length+n>MaxBytes)throw new InvalidDataException("图表解压后超过 32 MB。");
                output.Write(buffer,0,n);
            }
            text=Encoding.UTF8.GetString(output.GetBuffer(),0,(int)output.Length);
        }
        if(!text.StartsWith('<'))text=Uri.UnescapeDataString(text);
        using var reader=XmlReader.Create(new StringReader(text),Settings());
        return Read(reader,token);
    }
}
