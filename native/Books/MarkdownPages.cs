using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Markdig;

namespace ViewEverything.Native;

internal static partial class MarkdownPages
{
    static readonly Lazy<MarkdownPipeline> Parser=new(()=>new MarkdownPipelineBuilder()
        .UsePipeTables().UseGridTables().UseTaskLists().UseEmphasisExtras().UseAutoLinks()
        .UseAutoIdentifiers().UseFootnotes().UseYamlFrontMatter().Build());

    [GeneratedRegex(@"(?m)^[ ]{0,3}(?:#{1,6}[ \t]+\S|```|~~~|> |[-*+] \[[ xX]\] |\|?\s*:?-{3,}:?\s*\||[^\r\n]+\r?\n(?:={3,}|-{3,})\s*$)|\*\*[^*\r\n]+\*\*|!?(?:\[[^\]\n]+\])\([^)\n]+\)",RegexOptions.NonBacktracking)]
    private static partial Regex Syntax();
    internal static bool LooksLike(string sample)
    {
        if(Syntax().IsMatch(sample))return true;
        int bullets=0;
        foreach(var line in sample.AsSpan().EnumerateLines()){
            var value=line.TrimStart();
            if(value.StartsWith("- ")||value.StartsWith("* ")||value.StartsWith("+ ")||
                value.Length>3 && char.IsAsciiDigit(value[0]) && value[1..3].SequenceEqual(". "))
                if(++bullets>=2)return true;
        }
        return false;
    }

    internal static BookPackage.Content Parse(string source,string path,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string html=Markdown.ToHtml(source,Parser.Value);
        token.ThrowIfCancellationRequested();
        var tree=NativeMarkup.Parse(html,token);
        return new(tree,RichTextFiles.HtmlImages(path,tree,token));
    }
}

// The book viewport realizes only the visible sections of long Markdown files.
internal sealed class MarkdownBook:BookPackage
{
    readonly string path;
    readonly Encoding encoding;
    readonly List<long> offsets=[];
    readonly byte[]? snapshot;
    Stream OpenSource()=>snapshot!=null?new MemoryStream(snapshot,false):File.OpenRead(path);
    internal MarkdownBook(string file,CancellationToken token,string? source=null)
    {
        path=file;
        if(source!=null)snapshot=Encoding.UTF8.GetBytes(source);
        using var input=OpenSource();
        var buffer=new byte[32768];
        int count=input.Read(buffer);
        var probe=TextCodec.Probe(buffer.AsSpan(0,count));
        encoding=probe.Encoding;
        offsets.Add(probe.Skip);
        int unit=encoding.CodePage switch{1200 or 1201=>2,12000 or 12001=>4,_=>1};
        bool big=encoding.CodePage is 1201 or 12001;
        input.Position=probe.Skip;
        var parts=new List<Chapter>();
        int rows=0;
        bool blank=true;
        int fenced=0;
        while(input.Position<input.Length){
            token.ThrowIfCancellationRequested();
            long start=input.Position;
            count=input.ReadAtLeast(buffer,buffer.Length,false);
            for(int i=0;i+unit<=count;i+=unit){
                long end=start+i+unit;
                var bytes=buffer.AsSpan(i,unit);
                bool newline=bytes[big?unit-1:0]==10 && (unit==1||bytes.Slice(big?0:1,unit-1).IndexOfAnyExcept((byte)0)<0);
                int ch=bytes[big?unit-1:0];
                if(newline)rows++;
                else if(ch is not (9 or 13 or 32)){
                    if(blank && ch is 96 or 126 && i+3*unit<=count &&
                        bytes.SequenceEqual(buffer.AsSpan(i+unit,unit)) && bytes.SequenceEqual(buffer.AsSpan(i+unit*2,unit)))
                        fenced=fenced==ch?0:fenced==0?ch:fenced;
                    blank=false;
                }
                bool boundary=newline && blank && fenced==0 && (rows>=140||end-offsets[^1]>=16384);
                if(newline)blank=true;
                if(boundary || (newline && (rows>=500||end-offsets[^1]>=65536))||end-offsets[^1]>=262144){
                    if(!newline && unit==1 && i+1<count && (buffer[i+1]&192)==128)continue;
                    offsets.Add(end);rows=0;
                }
            }
        }
        if(offsets[^1]<input.Length)offsets.Add(input.Length);
        for(int i=1;i<offsets.Count;i++)parts.Add(new Chapter(i.ToString(),"正文"));
        Chapters=parts;Title=Path.GetFileName(file);
    }

    internal override Content Read(int chapter,CancellationToken token)
    {
        using var input=OpenSource();
        input.Position=offsets[chapter];
        byte[] bytes=new byte[offsets[chapter+1]-input.Position];
        input.ReadExactly(bytes);
        return MarkdownPages.Parse(encoding.GetString(bytes),path,token);
    }
}
