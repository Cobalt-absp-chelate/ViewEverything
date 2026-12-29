using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using WBlock=System.Windows.Documents.Block;
using WList=System.Windows.Documents.List;
using WInline=System.Windows.Documents.Inline;
using MBlock=Markdig.Syntax.Block;
using MInline=Markdig.Syntax.Inlines.Inline;

namespace ViewEverything.Native;

internal sealed class TextView:ToolbarDocument
{
    internal readonly TextBox Editor=new(){AcceptsReturn=true,AcceptsTab=true,FontFamily=new FontFamily("Cascadia Mono, Consolas, Microsoft YaHei UI"),FontSize=15,
        BorderThickness=new Thickness(0),VerticalContentAlignment=VerticalAlignment.Top,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Padding=new Thickness(23,16,23,16),TextWrapping=TextWrapping.Wrap,IsUndoEnabled=true,UndoLimit=120};
    readonly FlowDocumentScrollViewer page=new(){VerticalScrollBarVisibility=ScrollBarVisibility.Auto,IsToolBarVisible=false,Visibility=Visibility.Collapsed};
    readonly TextBox query=new(){Width=155,ToolTip="查找"};
    readonly TextBox replacement=new(){Width=140,ToolTip="替换为"};
    readonly WrapPanel search=new(){Margin=new Thickness(14,2,14,6),Visibility=Visibility.Collapsed};
    readonly ComboBox encoding=new(){MinWidth=94,VerticalAlignment=VerticalAlignment.Center};
    readonly TextBlock info=Ui.Label("");
    readonly string ext;
    readonly bool markdown,doc;
    readonly long size;
    bool isHex,loading,reading,initialized;
    int revision,request;
    long part;
    Encoding codec=new UTF8Encoding(false);
    bool bom;
    bool Chunked=>size>4*1024*1024&&!doc||isHex;
    int BlockSize=>isHex?16384:256*1024;
    long Count=>Math.Max(1,(size+BlockSize-1)/BlockSize);

    internal TextView(string path,bool preview):base(path,preview)
    {
        ext=Path.GetExtension(path).ToLowerInvariant();markdown=ext is ".md" or ".markdown" or ".mdown";
        doc=ext==".doc";size=new FileInfo(path).Length;
        reading=markdown&&size<1800000;
        var content=new Grid();content.Children.Add(Editor);content.Children.Add(page);
        DockPanel.SetDock(search,Dock.Top);Layout.Children.Add(search);Layout.Children.Add(content);
        Editor.TextChanged+=(_,_)=>{if(!loading&&initialized){Changed();revision++;encoding.IsEnabled=false;}};
        Editor.AllowDrop=false;
        search.Children.Add(query);
        search.Children.Add(Ui.Action("上一个",()=>Find(true)));
        search.Children.Add(Ui.Action("下一个",()=>Find(false)));
        if(!preview&&!Chunked){
            search.Children.Add(replacement);
            search.Children.Add(Ui.Action("替换",()=>{if(!Editor.IsReadOnly&&query.Text.Length>0&&Editor.SelectedText.Equals(query.Text,StringComparison.OrdinalIgnoreCase))Editor.SelectedText=replacement.Text;Find(false);}));
            search.Children.Add(Ui.Action("全部替换",()=>{if(!Editor.IsReadOnly&&query.Text.Length>0){Editor.SelectAll();Editor.SelectedText=Editor.Text.Replace(query.Text,replacement.Text,StringComparison.OrdinalIgnoreCase);}}));
        }
        search.Children.Add(Ui.Icon("\uE8BB","收起",()=>search.Visibility=Visibility.Collapsed));
        query.KeyDown+=(_,e)=>{if(e.Key==Key.Enter){Find(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));e.Handled=true;}};
        PreviewKeyDown+=(_,e)=>{
            if(Keyboard.Modifiers.HasFlag(ModifierKeys.Control)&&e.Key is Key.F or Key.H){FindBox();e.Handled=true;}
            if(e.Key==Key.Escape){search.Visibility=Visibility.Collapsed;Editor.Focus();}
        };
        encoding.ItemsSource=new[]{"自动","UTF-8","GB18030","UTF-16 LE","UTF-16 BE","Windows-1252","十六进制"};
        encoding.SelectedIndex=0;
        encoding.SelectionChanged+=(_,_)=>{if(!loading&&!IsDirty){part=0;_=Load();}};
        Editor.IsReadOnly=true;
        _=Load();
    }

    async Task Load()
    {
        var seq=++request;
        loading=true;
        try{
            if(doc){
                var text=await Task.Run(()=>WordBinary.Read(FilePath));
                if(Lifetime.IsCancellationRequested)return;
                Editor.Text=text;
            }else{
                var selected=encoding.SelectedIndex;
                await using var file=new FileStream(FilePath,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,65536,true);
                var head=new byte[Math.Min(32768,size)];await file.ReadExactlyAsync(head,Lifetime.Token);
                codec=selected switch{1=>new UTF8Encoding(false),2=>Encoding.GetEncoding(54936),3=>Encoding.Unicode,4=>Encoding.BigEndianUnicode,5=>Encoding.GetEncoding(1252),_=>Detect(head)};
                isHex=selected==6||selected==0&&codec.CodePage is not (1200 or 1201)&&head.Contains((byte)0);
                bom=head.AsSpan().StartsWith(new byte[]{239,187,191})&&codec.CodePage==65001||codec.CodePage==1200&&head.AsSpan().StartsWith(new byte[]{255,254})||codec.CodePage==1201&&head.AsSpan().StartsWith(new byte[]{254,255});
                var offset=part*BlockSize;file.Position=offset;
                var data=new byte[Chunked?Math.Min(size-offset,BlockSize+4):size];
                await file.ReadExactlyAsync(data,Lifetime.Token);
                if(seq!=request||Lifetime.IsCancellationRequested)return;
                var start=part==0&&bom?(codec.CodePage==65001?3:2):0;
                var end=Chunked?Math.Min(data.Length,BlockSize):data.Length;
                if(codec.CodePage==65001&&!isHex){
                    while(start<data.Length&&(data[start]&192)==128)start++;
                    while(end<data.Length&&(data[end]&192)==128)end++;
                }
                Editor.Text=isHex?Hex(data,end,offset):codec.GetString(data,start,Math.Max(0,end-start));
                if(isHex)reading=false;
            }
            Editor.IsReadOnly=Preview||Chunked;Editor.IsUndoEnabled=!Editor.IsReadOnly;
            Editor.ScrollToHome();initialized=true;
            Toolbar();ShowDocument();
        }catch(Exception e){if(!Lifetime.IsCancellationRequested)Notice(e.Message);}
        finally{if(seq==request)loading=false;}
    }
    static Encoding Detect(byte[] data)
    {
        if(data.AsSpan().StartsWith(new byte[]{255,254}))return Encoding.Unicode;
        if(data.AsSpan().StartsWith(new byte[]{254,255}))return Encoding.BigEndianUnicode;
        try{
            var utf8=new UTF8Encoding(false,true);
            utf8.GetDecoder().GetCharCount(data,0,data.Length,false);return utf8;
        }catch(DecoderFallbackException){return Encoding.GetEncoding(54936);}
    }
    static string Hex(byte[] data,int length,long start)
    {
        var s=new StringBuilder();
        for(int i=0;i<length;i+=16){
            s.Append((start+i).ToString("X8")).Append("   ");
            for(int j=0;j<16;j++)s.Append(i+j<length?data[i+j].ToString("X2")+" ":"   ");
            s.Append("  ");
            for(int j=i;j<Math.Min(length,i+16);j++)s.Append(data[j] is >=32 and <127?(char)data[j]:'·');
            s.AppendLine();
        }
        return s.ToString();
    }
    void Toolbar()
    {
        Tools.Children.Clear();
        if(markdown&&!Chunked)Tool(reading?(Preview?"源码":"编辑"):"预览",()=>{reading=!reading;ShowDocument();Toolbar();});
        if(!doc&&!Preview&&!reading)Tools.Children.Add(encoding);
        if(Chunked){
            Tool("上一段",()=>{part--;_=Load();}).IsEnabled=part>0;
            var jump=new TextBox{Text=(part+1).ToString(),Width=72,ToolTip="输入分段编号后按 Enter"};
            jump.KeyDown+=(_,e)=>{if(e.Key==Key.Enter&&long.TryParse(jump.Text,out long p)){part=Math.Clamp(p,1,Count)-1;_=Load();}};
            Tools.Children.Add(jump);
            Tools.Children.Add(Ui.Label(" / "+Count));
            Tool("下一段",()=>{part++;_=Load();}).IsEnabled=part+1<Count;
        }
        if(!reading&&!isHex)Tool("换行",()=>Editor.TextWrapping=Editor.TextWrapping==TextWrapping.Wrap?TextWrapping.NoWrap:TextWrapping.Wrap);
        if(!Preview&&!Chunked&&ext==".json")Tool("格式化",()=>{
            try{using var d=JsonDocument.Parse(Editor.Text);Editor.SelectAll();Editor.SelectedText=JsonSerializer.Serialize(d.RootElement,new JsonSerializerOptions{WriteIndented=true,Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping});Notice("");}catch(JsonException e){Notice(e.Message);}
        });
        if(Tools.Children.Count>0)Tools.Children.Add(Commands.Split());
        Tool("查找",FindBox,"Ctrl+F");
        Tool("A−",()=>Zoom(-1));Tool("A+",()=>Zoom(1));
        if(!Preview){Tools.Children.Add(Commands.Split());Tool("打印",Print);if(!Chunked)Tool(doc?"导出文本":"另存为",async()=>await SaveAsAsync());}
        if(!reading&&!Preview){
            info.Text=(doc?"Word 正文":isHex?"HEX":codec.WebName.ToUpperInvariant())+"   "+Ui.Size(size);
            info.Margin=new Thickness(10,0,6,0);info.SetResourceReference(TextBlock.ForegroundProperty,"Muted");Tools.Children.Add(info);
        }
    }
    double readerInset;
    public override void SetTopInset(double dips){
        readerInset=dips;
        Editor.Padding=new Thickness(23,16+dips,23,16);
        if(page.Document is {} doc)doc.PagePadding=new Thickness(42,22+dips,42,44);
        search.Margin=new Thickness(14,2+dips,14,6);
    }
    void ShowDocument()
    {
        if(reading){
            search.Visibility=Visibility.Collapsed;
            try{page.Document=MarkdownPages.Format(Editor.Text,FilePath);}
            catch(Exception e){reading=false;Notice(e.Message);}
        }
        if(!reading)page.Document=null;
        SetTopInset(readerInset);
        Editor.Visibility=reading?Visibility.Collapsed:Visibility.Visible;
        page.Visibility=reading?Visibility.Visible:Visibility.Collapsed;
        if(isHex)Editor.TextWrapping=TextWrapping.NoWrap;
    }
    void Zoom(int step)
    {
        if(reading&&page.Document!=null)page.Zoom=Math.Clamp(page.Zoom+step*10,60,250);
        else Editor.FontSize=Math.Clamp(Editor.FontSize+step,11,40);
    }
    void FindBox(){
        if(reading){reading=false;ShowDocument();Toolbar();}
        search.Visibility=Visibility.Visible;query.Focus();query.SelectAll();
    }
    void Find(bool previous)
    {
        if(query.Text.Length==0||Editor.Text.Length==0)return;
        string s=Editor.Text;string term=query.Text;
        int i=previous?(Editor.SelectionStart==0?-1:s.LastIndexOf(term,Editor.SelectionStart-1,StringComparison.OrdinalIgnoreCase)):s.IndexOf(term,Editor.SelectionStart+Editor.SelectionLength,StringComparison.OrdinalIgnoreCase);
        if(i<0)i=previous?s.LastIndexOf(term,StringComparison.OrdinalIgnoreCase):s.IndexOf(term,StringComparison.OrdinalIgnoreCase);
        if(i<0){Notice(Chunked?"本段未找到":"未找到");return;}
        Notice("");Editor.Focus();Editor.Select(i,term.Length);Editor.ScrollToLine(Editor.GetLineIndexFromCharacterIndex(i));
    }
    void Print(){
        var dialog=new PrintDialog();if(dialog.ShowDialog()!=true)return;
        var doc=reading?MarkdownPages.Format(Editor.Text,FilePath):new FlowDocument(new Paragraph(new Run(Editor.Text)));
        doc.PageWidth=dialog.PrintableAreaWidth;doc.PageHeight=dialog.PrintableAreaHeight;doc.ColumnWidth=doc.PageWidth;
        dialog.PrintDocument(((IDocumentPaginatorSource)doc).DocumentPaginator,Path.GetFileName(FilePath));
    }
    public override async Task<bool> SaveAsAsync()
    {
        if(Preview||Chunked||!initialized)return false;
        var snapshot=Editor.Text;int rev=revision;
        var encoded=(Encoding)codec.Clone();encoded.EncoderFallback=EncoderFallback.ExceptionFallback;
        try{
            var bytes=encoded.GetBytes(snapshot);
            var prefix=bom?(codec.CodePage==65001?Encoding.UTF8.GetPreamble():codec.GetPreamble()):Array.Empty<byte>();
            var ok=await Export(doc?Ui.Name(FilePath,".txt"):Path.GetFileName(FilePath),async stream=>{await stream.WriteAsync(prefix);await stream.WriteAsync(bytes);},false);
            if(ok&&rev==revision){Changed(false);encoding.IsEnabled=true;}
            return ok;
        }catch(EncoderFallbackException){Notice("当前编码无法保存这些字符，可导出 UTF-8 副本");return await Export(Ui.Name(FilePath,"-UTF8.txt"),s=>s.WriteAsync(Encoding.UTF8.GetBytes(snapshot)).AsTask(),false);}
    }
}

internal static class MarkdownPages
{
    static readonly MarkdownPipeline Parser=new MarkdownPipelineBuilder().UsePipeTables().UseEmphasisExtras().DisableHtml().Build();
    internal static FlowDocument Format(string source,string file)
    {
        var doc=new FlowDocument{PagePadding=new Thickness(42,22,42,44),FontSize=17,FontFamily=new FontFamily("Segoe UI, Microsoft YaHei UI"),LineHeight=29,TextAlignment=TextAlignment.Left};
        doc.SetResourceReference(FlowDocument.ForegroundProperty,"Ink");
        foreach(var block in Markdown.Parse(source,Parser))doc.Blocks.Add(Render(block,file));
        return doc;
    }
    static WBlock Render(MBlock b,string file){
        if(b is CodeBlock code)return new Paragraph(new Run(code.Lines.ToString())){FontFamily=new FontFamily("Cascadia Mono,Consolas"),FontSize=15,Background=Theme.Brush("Canvas"),Padding=new Thickness(16,10,16,10)};
        if(b is ThematicBreakBlock)return new Paragraph{BorderThickness=new Thickness(0,1,0,0),BorderBrush=Theme.Brush("Line")};
        if(b is ListBlock items){
            var list=new WList{MarkerStyle=items.IsOrdered?TextMarkerStyle.Decimal:TextMarkerStyle.Disc,Padding=new Thickness(22,0,0,0)};
            foreach(var item in items.OfType<ListItemBlock>()){
                var li=new ListItem();foreach(var child in item)li.Blocks.Add(Render(child,file));list.ListItems.Add(li);
            }return list;
        }
        if(b is Markdig.Extensions.Tables.Table table){
            var grid=new Table{CellSpacing=1,Background=Theme.Brush("Line")};var rows=new TableRowGroup();grid.RowGroups.Add(rows);
            foreach(var row in table.OfType<Markdig.Extensions.Tables.TableRow>()){
                var tr=new TableRow();rows.Rows.Add(tr);
                foreach(var cell in row.OfType<Markdig.Extensions.Tables.TableCell>()){
                    var td=new TableCell{Background=Theme.Brush(row.IsHeader?"Canvas":"Panel"),FontWeight=row.IsHeader?FontWeights.SemiBold:FontWeights.Normal,Padding=new Thickness(9,4,9,4)};
                    foreach(var child in cell)td.Blocks.Add(Render(child,file));tr.Cells.Add(td);
                }
            }return grid;
        }
        if(b is ContainerBlock group){
            var sec=new Section{Margin=new Thickness(0,7,0,10)};
            if(group is QuoteBlock){sec.BorderThickness=new Thickness(3,0,0,0);sec.BorderBrush=Theme.Brush("Accent");sec.Padding=new Thickness(16,1,0,1);}
            foreach(var child in group)sec.Blocks.Add(Render(child,file));return sec;
        }
        var p=new Paragraph{Margin=new Thickness(0,3,0,9)};
        if(b is HeadingBlock h){p.FontSize=h.Level switch{1=>32,2=>25,3=>21,_=>18};p.LineHeight=p.FontSize*1.5;p.FontWeight=FontWeights.SemiBold;p.Margin=new Thickness(0,14,0,8);}
        if(b is LeafBlock {Inline:{} inline})foreach(var item in inline)p.Inlines.Add(SpanFor(item,file));
        return p;
    }
    static WInline SpanFor(MInline i,string path){
        if(i is LiteralInline literal)return new Run(literal.Content.ToString());
        if(i is LineBreakInline br)return br.IsHard?new LineBreak():new Run(" ");
        if(i is CodeInline code)return new Run(code.Content){FontFamily=new FontFamily("Consolas"),Background=Theme.Brush("Selection")};
        if(i is LinkInline {IsImage:true,Url:{} url}&&url.Length>0&&!Path.IsPathRooted(url)&&!url.Contains(':')){
            try{
                var dir=Path.GetDirectoryName(path)!+Path.DirectorySeparatorChar;
                var local=Path.GetFullPath(Uri.UnescapeDataString(url),dir);
                if(local.StartsWith(dir,StringComparison.OrdinalIgnoreCase)&&File.Exists(local)&&new FileInfo(local).Length<25000000){
                    using var stream=File.OpenRead(local);
                    var image=new BitmapImage();image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;image.StreamSource=stream;image.DecodePixelWidth=1080;image.EndInit();image.Freeze();
                    return new InlineUIContainer(new Image{Source=image,MaxWidth=680,MaxHeight=510,Stretch=Stretch.Uniform,StretchDirection=System.Windows.Controls.StretchDirection.DownOnly});
                }
            }catch(Exception){}
        }
        var span=new Span();
        if(i is EmphasisInline em){
            if(em.DelimiterChar=='~')span.TextDecorations=TextDecorations.Strikethrough;
            else if(em.DelimiterCount>=2)span.FontWeight=FontWeights.Bold;else span.FontStyle=FontStyles.Italic;
        }
        if(i is LinkInline link){span.Foreground=Theme.Brush("Accent");span.ToolTip=link.Url;}
        if(i is ContainerInline children)foreach(var child in children)span.Inlines.Add(SpanFor(child,path));
        return span;
    }
}
