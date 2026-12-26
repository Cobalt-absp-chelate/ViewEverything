using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using OpenMcdf;

namespace ViewEverything.Native;

internal static class WordBinary
{
    internal static string Read(string path)
    {
        using var root=RootStorage.OpenRead(path);
        using var doc=new BinaryReader(root.OpenStream("WordDocument"));
        ushort U16(long offset){doc.BaseStream.Position=offset;return doc.ReadUInt16();}
        uint U32(long offset){doc.BaseStream.Position=offset;return doc.ReadUInt32();}
        var flags=U16(10);
        if((flags&256)!=0)throw new InvalidDataException("加密的 Word 文档需要先解锁");
        using var table=new BinaryReader(root.OpenStream((flags&512)!=0?"1Table":"0Table"));
        var count=U32(76);
        table.BaseStream.Position=U32(418);
        byte tag;
        while((tag=table.ReadByte())==1){var skip=table.ReadUInt16();table.BaseStream.Position+=skip;}
        if(tag!=2)throw new InvalidDataException("暂不支持该版本的 Word 文档");
        int length=table.ReadInt32();
        if(length<4||(length-4)%12!=0||length>table.BaseStream.Length-table.BaseStream.Position||length>64000000)throw new InvalidDataException("文档索引无效");
        int n=(length-4)/12;
        var positions=new uint[n+1];
        for(int i=0;i<=n;i++)positions[i]=table.ReadUInt32();
        var result=new StringBuilder();
        for(int i=0;i<n&&positions[i]<count;i++){
            table.ReadUInt16();uint fc=table.ReadUInt32();table.ReadUInt16();
            bool compressed=(fc&0x40000000)!=0;
            var offset=(fc&0x3fffffff)/(compressed?2:1);
            var bytes=checked((int)(Math.Min(positions[i+1],count)-positions[i])*(compressed?1:2));
            if(offset+bytes>doc.BaseStream.Length||result.Length+bytes>134217728)throw new InvalidDataException("文档正文无效或过大");
            doc.BaseStream.Position=offset;
            result.Append((compressed?Encoding.GetEncoding(1252):Encoding.Unicode).GetString(doc.ReadBytes(bytes)));
        }
        return Regex.Replace(Regex.Replace(result.ToString(),@"\x13[^\x14\x15]*[\x14\x15]","").Replace('\r','\n').Replace('\a','\t'),@"[\x00-\x06\x08\x0e-\x1f]","");
    }
}
