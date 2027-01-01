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
    LargeTextView? hexReader;
    readonly Grid content = new();
    Encoding codec=new UTF8Encoding(false);
    bool bom;


    internal TextView(string path,bool preview,string format):base(path,preview)
    {
        ext=format;markdown=ext==".md";
        doc=ext==".doc";size=new FileInfo(path).Length;
        reading=markdown;
        page.SizeChanged+=(_,_)=>NativeMarkup.FitImages(rendered,page);
        content.Children.Add(Editor);content.Children.Add(page);
        DockPanel.SetDock(search,Dock.Top);Layout.Children.Add(search);Layout.Children.Add(content);
        Editor.TextChanged+=(_,_)=>{if(!loading&&initialized){Changed();revision++;encoding.IsEnabled=false;}};
        Editor.AllowDrop=false;
        search.Children.Add(query);
        search.Children.Add(Ui.Action("上一个",()=>Find(true)));
        search.Children.Add(Ui.Action("下一个",()=>Find(false)));
        if(!preview){
            search.Children.Add(replacement);
            search.Children.Add(Ui.Action("替换",()=>{if(!Editor.IsReadOnly&&query.Text.Length>0&&Editor.SelectedText.Equals(query.Text,StringComparison.OrdinalIgnoreCase))Editor.SelectedText=replacement.Text;Find(false);}));
            search.Children.Add(Ui.Action("全部替换",()=>{if(!Editor.IsReadOnly&&query.Text.Length>0){Editor.SelectAll();Editor.SelectedText=Editor.Text.Replace(query.Text,replacement.Text,StringComparison.OrdinalIgnoreCase);}}));
        }
        search.Children.Add(Ui.Icon("\uE8BB","收起",()=>search.Visibility=Visibility.Collapsed));
        query.KeyDown+=(_,e)=>{if(e.Key==Key.Enter){Find(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));e.Handled=true;}};
        PreviewKeyDown+=(_,e)=>{
            if(isHex)return;
            if(Keyboard.Modifiers.HasFlag(ModifierKeys.Control)&&e.Key is Key.F or Key.H){FindBox();e.Handled=true;}
            if(e.Key==Key.Escape){search.Visibility=Visibility.Collapsed;Editor.Focus();}
        };
        encoding.ItemsSource=new[]{"自动","UTF-8","GB18030","UTF-16 LE","UTF-16 BE","Windows-1252","十六进制"};
        encoding.SelectedIndex=0;
        encoding.SelectionChanged+=(_,_)=>{if(!loading&&!IsDirty){_=Load();}};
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
                var probe=TextCodec.Probe(head,selected);
                codec=probe.Encoding;isHex=probe.Hex;bom=probe.Skip>0;
                if (seq!=request || Lifetime.IsCancellationRequested) return;
                if (isHex)
                {
                    reading=false;
                    search.Visibility=Visibility.Collapsed;
                    Editor.Visibility=page.Visibility=Visibility.Collapsed;
                    if(hexReader==null)
                    {
                        hexReader=new LargeTextView(FilePath,Preview,forceHex:true);
                        hexReader.SetCommandBarHosted(true);
                        hexReader.SetTopInset(readerInset);
                        content.Children.Add(hexReader);
                    }
                    Tools.Children.Clear();
                    Tools.Children.Add(encoding);
                    Tools.Children.Add(Commands.Split());
                    Tools.Children.Add(hexReader.CommandBar);
                    return;
                }
                DetachHex();

                var data=new byte[size];
                head.CopyTo(data,0);
                if(data.Length>head.Length)await file.ReadExactlyAsync(data.AsMemory(head.Length),Lifetime.Token);
                if(seq!=request||Lifetime.IsCancellationRequested)return;
                int start=probe.Skip;
                Editor.Text=codec.GetString(data,start,data.Length-start);
            }
            Editor.IsReadOnly=Preview||isHex;Editor.IsUndoEnabled=!Editor.IsReadOnly;
            Editor.ScrollToHome();initialized=true;
            Toolbar();ShowDocument();
        }catch(Exception e){if(!Lifetime.IsCancellationRequested)Notice(e.Message);}
        finally{if(seq==request)loading=false;}
    }
    void DetachHex()
    {
        if(hexReader==null)return;
        Tools.Children.Remove(hexReader.CommandBar);
        content.Children.Remove(hexReader);
        hexReader.Dispose();
        hexReader=null;
    }
    public override void Dispose(){sections?.Release();DetachHex();base.Dispose();}
    void Toolbar()
    {
        Tools.Children.Clear();
        if(markdown&&!isHex)Tool(reading?(Preview?"源码":"编辑"):"预览",()=>{reading=!reading;ShowDocument();Toolbar();});
        if(!doc&&!Preview&&!reading)Tools.Children.Add(encoding);
        if(!reading)Tool("换行",()=>Editor.TextWrapping=Editor.TextWrapping==TextWrapping.Wrap?TextWrapping.NoWrap:TextWrapping.Wrap);
        if(!Preview&&!isHex&&ext==".json")Tool("格式化",()=>{
            try{using var d=JsonDocument.Parse(Editor.Text);Editor.SelectAll();Editor.SelectedText=JsonSerializer.Serialize(d.RootElement,new JsonSerializerOptions{WriteIndented=true,Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping});Notice("");}catch(JsonException e){Notice(e.Message);}
        });
        if(Tools.Children.Count>0)Tools.Children.Add(Commands.Split());
        Tool("查找",FindBox,"Ctrl+F");
        Tool("A−",()=>Zoom(-1));Tool("A+",()=>Zoom(1));
        if(!Preview){Tools.Children.Add(Commands.Split());Tool("打印",Print);if(!isHex)Tool(doc?"导出文本":"另存为",async()=>await SaveAsAsync());}
        if(!reading&&!Preview){
            info.Text=(doc?"Word 正文":isHex?"HEX":codec.WebName.ToUpperInvariant())+"   "+Ui.Size(size);
            info.Margin=new Thickness(10,0,6,0);info.SetResourceReference(TextBlock.ForegroundProperty,"Muted");Tools.Children.Add(info);
        }
    }
    double readerInset;
    public override void SetTopInset(double dips){
        readerInset=dips;
        sections?.SetInset(dips);
        hexReader?.SetTopInset(dips);
        Editor.Padding=new Thickness(23,16+dips,23,16);
        if(page.Document is {} doc)doc.PagePadding=new Thickness(42,22+dips,42,44);
        search.Margin=new Thickness(14,2+dips,14,6);
    }
    BookStrip? sections;
    NativeMarkup.Page? rendered;
    int renderId,renderedRevision=-1;
    void ShowDocument()
    {
        int id=++renderId;
        Editor.Visibility=reading?Visibility.Collapsed:Visibility.Visible;
        if(sections!=null)sections.Visibility=reading?Visibility.Visible:Visibility.Collapsed;
        page.Visibility=reading&&sections==null?Visibility.Visible:Visibility.Collapsed;
        if(!reading)return;
        search.Visibility=Visibility.Collapsed;
        if(renderedRevision!=revision)_=RenderPage(id,revision,Editor.Text);
    }

    async Task RenderPage(int id,int version,string source)
    {
        var token=Lifetime.Token;
        try{
            if(sections!=null){
                sections.Release();
                content.Children.Remove(sections);
                sections=null;
            }
            if(source.Length>96000){
                var book=await Task.Run(()=>new MarkdownBook(FilePath,token,source),token);
                if(token.IsCancellationRequested||id!=renderId||version!=revision)return;
                page.Document=null;page.Visibility=Visibility.Collapsed;rendered=null;
                sections=new BookStrip();
                content.Children.Add(sections);
                sections.SetInset(readerInset);
                sections.Open(book,token);
                renderedRevision=version;
                return;
            }
            page.Visibility=Visibility.Visible;
            var data=await Task.Run(()=>MarkdownPages.Parse(source,FilePath,token),token);
            if(token.IsCancellationRequested||id!=renderId||version!=revision)return;
            rendered=NativeMarkup.Render(data.Markup,data.Images,href=>{
                if(href.StartsWith('#')&&rendered?.Anchors.TryGetValue(Uri.UnescapeDataString(href[1..]),out var target)==true)
                    NativeMarkup.BringAnchorIntoView(page,target);
            });
            renderedRevision=version;
            page.Document=rendered.Document;
            SetTopInset(readerInset);
            NativeMarkup.FitImages(rendered,page);
        }catch(Exception error) when(error is not OutOfMemoryException){
            if(token.IsCancellationRequested||id!=renderId)return;
            reading=false;ShowDocument();Toolbar();Notice(error.Message);
        }
    }
    void Zoom(int step)
    {
        if(reading&&sections!=null)sections.SetZoom(sections.Zoom+step*10);
        else if(reading&&page.Document!=null)page.Zoom=Math.Clamp(page.Zoom+step*10,60,250);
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
        if(i<0){Notice("未找到");return;}
        Notice("");Editor.Focus();Editor.Select(i,term.Length);Editor.ScrollToLine(Editor.GetLineIndexFromCharacterIndex(i));
    }
    void Print(){
        var dialog=new PrintDialog();if(dialog.ShowDialog()!=true)return;
        var doc=new FlowDocument(new Paragraph(new Run(Editor.Text)));
        if(reading && rendered!=null)doc=rendered.Document;
        else if(reading && sections!=null){
            var book=new MarkdownBook(FilePath,Lifetime.Token,Editor.Text);
            doc.Blocks.Clear();
            for(int i=0;i<book.Chapters.Count;i++){
                var part=book.Read(i,Lifetime.Token);
                var blocks=NativeMarkup.Render(part.Markup,part.Images).Document.Blocks;
                while(blocks.FirstBlock is {} block){blocks.Remove(block);doc.Blocks.Add(block);}
            }
        }
        double width=doc.PageWidth,height=doc.PageHeight,column=doc.ColumnWidth;
        try{
        doc.PageWidth=dialog.PrintableAreaWidth;doc.PageHeight=dialog.PrintableAreaHeight;doc.ColumnWidth=doc.PageWidth;
        dialog.PrintDocument(((IDocumentPaginatorSource)doc).DocumentPaginator,Path.GetFileName(FilePath));
        }finally{doc.PageWidth=width;doc.PageHeight=height;doc.ColumnWidth=column;}
    }
    public override async Task<bool> SaveAsAsync()
    {
        if(Preview||isHex||!initialized)return false;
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
