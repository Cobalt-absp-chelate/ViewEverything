using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Xml;

namespace ViewEverything.Native;

internal static class ImageFormats
{
    internal static string? Detect(ReadOnlySpan<byte> head,string text)
    {
        if(head.StartsWith((ReadOnlySpan<byte>)[137,80,78,71,13,10,26,10]))return ".png";
        if(head.StartsWith((ReadOnlySpan<byte>)[255,216,255]))return ".jpg";
        if(head.StartsWith("GIF89a"u8)||head.StartsWith("GIF87a"u8))return ".gif";
        if(head.StartsWith("RIFF"u8) && head.Length>=16 && head[8..].StartsWith("WEBPVP8"u8))return ".webp";
        if(head.StartsWith("BM"u8) && head.Length>=26 && U32(head[10..])>=26 &&
            U32(head[14..]) is 12 or 16 or 40 or 52 or 56 or 64 or 108 or 124)return ".bmp";
        if(head.StartsWith((ReadOnlySpan<byte>)[0,0,1,0]) && head.Length>=22 && U16(head[4..])>0 && head[9]==0 &&
            U32(head[14..])>0 && U32(head[18..])>=22)return ".ico";
        if(head.StartsWith("8BPS"u8) && head.Length>=26 && head[4]==0 && head[5] is 1 or 2)return ".psd";
        if(head.StartsWith("DDS "u8) && head.Length>=8 && U32(head[4..])==124)return ".dds";
        if(head.StartsWith((ReadOnlySpan<byte>)[255,10]) || head.StartsWith((ReadOnlySpan<byte>)[0,0,0,12,74,88,76,32,13,10,135,10]))return ".jxl";
        if(head.StartsWith((ReadOnlySpan<byte>)[0,0,0,12,106,80,32,32,13,10,135,10]))return ".jp2";
        if(head.StartsWith((ReadOnlySpan<byte>)[255,79,255,81]))return ".j2k";
        if(head.StartsWith("FUJIFILMCCD-RAW "u8))return ".raf";
        if(head.StartsWith("II\u001a\0\0\0HEAPCCDR"u8))return ".crw";
        if(head.Length>=8 && (head.StartsWith("IIRO"u8)||head.StartsWith("IIRS"u8)||head.StartsWith("MMOR"u8))
            && U32(head[4..],head[0]=='I') is >=8 and <=65536)return ".orf";
        if(head.StartsWith("IIU\0"u8))return ".rw2";
        if(head.StartsWith("\0MRM"u8))return ".mrw";
        if(head.StartsWith("FOVb"u8) && head.Length>=8 && head[7]==0)return ".x3f";
        if(head.StartsWith("II*\0"u8)||head.StartsWith("MM\0*"u8))return Tiff(head);
        if(head.Length>=16 && head[4..].StartsWith("ftyp"u8))return IsoImage(head);
        if(head.Length>=7 && head[0]=='P' && head[1] is >=49 and <=54 && Blank(head[2]))return Netpbm(head);
        if(IsTga(head))return ".tga";
        var trimmed=text.AsSpan().TrimStart().TrimStart('\uFEFF').TrimStart();
        if(trimmed.StartsWith("<",StringComparison.Ordinal)){
            try{
                using var reader=XmlReader.Create(new StringReader(trimmed[..Math.Min(trimmed.Length,16384)].ToString()),
                    new XmlReaderSettings{DtdProcessing=DtdProcessing.Ignore,XmlResolver=null});
                if(reader.MoveToContent()==XmlNodeType.Element && reader.LocalName=="svg")return ".svg";
            }catch(XmlException){}
        }
        return null;
    }

    static ushort U16(ReadOnlySpan<byte> data,bool little=true)=>little?
        BinaryPrimitives.ReadUInt16LittleEndian(data):BinaryPrimitives.ReadUInt16BigEndian(data);
    static uint U32(ReadOnlySpan<byte> data,bool little=true)=>little?
        BinaryPrimitives.ReadUInt32LittleEndian(data):BinaryPrimitives.ReadUInt32BigEndian(data);

    static string? IsoImage(ReadOnlySpan<byte> data)
    {
        int size=(int)Math.Min(U32(data,false),(uint)data.Length);
        string? result=null;
        for(int i=8;i+4<=size;i+=4){
            if(i==12)continue; // Minor version between major and compatible brands.
            var brand=data.Slice(i,4);
            if(brand.SequenceEqual("crx "u8))return ".cr3";
            if(brand.SequenceEqual("avif"u8)||brand.SequenceEqual("avis"u8))return ".avif";
            if(brand.SequenceEqual("heic"u8)||brand.SequenceEqual("heix"u8)||brand.SequenceEqual("hevc"u8)||
                brand.SequenceEqual("hevx"u8)||brand.SequenceEqual("heim"u8)||brand.SequenceEqual("heis"u8))result=".heic";
            else if(brand.SequenceEqual("mif1"u8)||brand.SequenceEqual("msf1"u8)||brand.SequenceEqual("heif"u8))result??=".heif";
        }
        return result;
    }

    // Most camera files begin with the same bytes as ordinary TIFF. Inspect tagged
    // values inside the first directory rather than searching arbitrary image bytes.
    static string Tiff(ReadOnlySpan<byte> data)
    {
        if(data.Length<8)return ".tiff";
        if(data[8..].StartsWith("CR\u0002\0"u8))return ".cr2";
        bool little=data[0]=='I';
        uint offset=U32(data[4..],little);
        if(offset<8 || offset>data.Length-2)return ".tiff";
        var directory=data[(int)offset..];
        int count=Math.Min(U16(directory,little),(directory.Length-2)/12);
        bool raw=false,subImages=false;
        string maker="";
        for(int i=0;i<count;i++){
            var entry=directory.Slice(2+i*12,12);
            int tag=U16(entry,little);
            uint length=U32(entry[4..],little);
            var value=entry[8..];
            if(tag==50706)return ".dng";
            if(tag==330)subImages=true;
            if(tag is 33421 or 33422 || tag==262 && U16(value,little) is 32803 or 34892 ||
                tag==259 && U16(value,little) is 32767 or 34713 or 65535)raw=true;
            if(tag==271 && length is >0 and <=256){
                uint start=U32(value,little);
                if(length<=4)maker=Encoding.ASCII.GetString(value[..(int)length]);
                else if(start<=data.Length-length)maker=Encoding.ASCII.GetString(data.Slice((int)start,(int)length));
            }
        }
        if(!raw && !subImages)return ".tiff";
        maker=maker.ToUpperInvariant();
        if(maker.Contains("NIKON"))return ".nef";
        if(maker.Contains("SONY"))return ".arw";
        if(maker.Contains("PENTAX"))return ".pef";
        if(maker.Contains("SAMSUNG"))return ".srw";
        if(maker.Contains("HASSELBLAD"))return ".3fr";
        if(maker.Contains("PHASE ONE"))return ".iiq";
        if(maker.Contains("KODAK"))return ".dcr";
        return raw?".raw":".tiff";
    }

    static bool IsTga(ReadOnlySpan<byte> h)
    {
        if(h.Length<18 || h[1]>1 || (h[17]&192)!=0 || U16(h[12..])==0 || U16(h[14..])==0)return false;
        if(h[1]==1)return h[2] is 1 or 9 && U16(h[5..])!=0 && h[7] is 15 or 16 or 24 or 32 && h[16] is 8 or 16;
        if(h[3..8].IndexOfAnyExcept((byte)0)>=0)return false;
        return h[2] switch{2 or 10=>h[16] is 15 or 16 or 24 or 32,3 or 11=>h[16] is 8 or 16,_=>false};
    }

    static bool Blank(byte b)=>b==32 || b is >=9 and <=13;
    static string? Netpbm(ReadOnlySpan<byte> data)
    {
        int pos=2;
        byte kind=data[1];
        int fields=kind is 49 or 52?2:3;
        for(int i=0;i<fields;i++){
            while(pos<data.Length){
                if(Blank(data[pos])){pos++;continue;}
                if(data[pos]!='#')break;
                while(pos<data.Length && data[pos]!='\n')pos++;
            }
            int n=0;
            while(pos<data.Length && data[pos] is >=48 and <=57){
                n=n*10+data[pos++]-48;
                if(n>65535)return null;
            }
            if(n==0 || pos==data.Length || !Blank(data[pos]))return null;
        }
        if(kind<='3'){
            while(pos<data.Length && Blank(data[pos]))pos++;
            if(pos<data.Length && data[pos]!='#' && (data[pos]<'0'||data[pos]>(kind=='1'?'1':'9')))return null;
        }
        return kind switch{49 or 52=>".pbm",50 or 53=>".pgm",_=>".ppm"};
    }
}
