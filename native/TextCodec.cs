using System;
using System.Text;

namespace ViewEverything.Native;

internal readonly record struct TextCodec(Encoding Encoding,int Skip,bool Hex)
{
    internal static TextCodec Probe(ReadOnlySpan<byte> data,int choice=0)
    {
        int bom=data.StartsWith(Encoding.UTF32.Preamble)?12000:
            data.StartsWith(new byte[]{0,0,254,255})?12001:
            data.StartsWith(Encoding.UTF8.Preamble)?65001:
            data.StartsWith(Encoding.Unicode.Preamble)?1200:
            data.StartsWith(Encoding.BigEndianUnicode.Preamble)?1201:0;
        int page=choice switch{1=>65001,2=>54936,3=>1200,4=>1201,5=>1252,_=>bom};
        bool hex=choice==6;
        if(page==0&&!hex){
            int even=0,odd=0,controls=0,le=0,be=0;
            for(int i=0;i<data.Length;i++){
                if(data[i]==0){if((i&1)==0)even++;else odd++;}
                if(data[i]<32 && data[i] is not (9 or 10 or 12 or 13))controls++;
                if(i%4==3){
                    if(data[i]==0&&data[i-1]==0&&(data[i-2]|data[i-3])!=0)le++;
                    if(data[i-2]==0&&data[i-3]==0&&(data[i]|data[i-1])!=0)be++;
                }
            }
            int pairs=data.Length/4;
            if(pairs>=3&&le>pairs*.88)page=12000;
            else if(pairs>=3&&be>pairs*.88)page=12001;
            else if(odd>=2&&odd>even*5&&odd>=data.Length/32)page=1200;
            else if(even>=2&&even>odd*5&&even>=data.Length/32)page=1201;
            else if(even+odd>0||controls>Math.Max(12,data.Length/45))hex=true;
            else{
                try{new UTF8Encoding(false,true).GetDecoder().GetCharCount(data,false);page=65001;}
                catch(DecoderFallbackException){page=54936;}
            }
        }
        var encoding=Encoding.GetEncoding(page==0?65001:page);
        return new(encoding,!hex&&bom==page&&bom!=0?encoding.Preamble.Length:0,hex);
    }
}
