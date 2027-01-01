#if DEBUG
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Documents;

namespace ViewEverything.Native;

internal static partial class Smoke
{
    static async Task CheckFormats(Desktop app,string folder,string diagram,Action<bool,string> check,Func<Workspace,string,Task> shot)
    {
        app.Update(app.Settings with {theme="liquid"});
        var fake=Path.Combine(folder,"photo.jpg");
        foreach(var (sample,kind) in new[]{(diagram,".drawio"),("assembly.3mf",".3mf"),("plate.gcode.3mf",".gcode.3mf"),
            ("case.stl",".stl"),("case.amf",".amf"),("shell.gcode",".gcode"),("table.png",".csv")}){
            File.Copy(Path.Combine(folder,sample),fake,true);
            var actual=FileProbe.Detect(fake);
            check(actual==kind,"content detection "+kind+" got "+actual);
        }
        foreach(var encoding in new Encoding[]{Encoding.Unicode,Encoding.BigEndianUnicode,Encoding.UTF32,new UTF32Encoding(true,false)}){
            File.WriteAllBytes(fake,encoding.GetBytes("Hello 世界\r\nLine 2"));
            var result=TextCodec.Probe(File.ReadAllBytes(fake));
            check(!result.Hex&&result.Encoding.CodePage==encoding.CodePage,"text "+encoding.WebName);
        }
        var text=Path.Combine(folder,"text.pdf");
        File.WriteAllText(text,"普通文本");
        check(FileProbe.Detect(text)==".txt","ignore misleading PDF name");
        var doc=Path.Combine(folder,"readme");
        const string body="# 交付清单\n\n- [x] 外壳\n- [ ] 支架\n\n| 零件 | 数量 |\n|---|---|\n| M3 | 12 |\n\n**装配** 与 `检查`\n\n";
        File.WriteAllText(doc,body);
        var w=app.NewWindow();
        w.Add(doc);w.Raise();
        await WaitUntil(()=>Visuals<FlowDocumentScrollViewer>(w).Any(v=>v.Document?.Blocks.OfType<Table>().Any()==true),"render Markdown");
        check(w.CurrentFile?.View is TextView,"extensionless Markdown");
        await shot(w,"markdown-render");
        w.Add(Path.Combine(folder,"table.png"));
        await WaitUntil(()=>Visuals<CommandRail>(w).Any(r=>r.IsVisible && r.ActualWidth>100),"populated sheet toolbar");
        await shot(w,"sheet-render");
        var quickBounds=new System.Drawing.Rectangle(20,20,48,48);
        app.Preview([Path.Combine(folder,"table.png"),diagram,doc],quickBounds);
        var quick=app.Quick!;
        await WaitUntil(()=>quick.CurrentFile?.View is SheetView,"quick disguised spreadsheet");
        quick.Step(1);
        await WaitUntil(()=>quick.CurrentFile?.View is DrawioView && Visuals<Image>(quick).Any(i=>i.Source is System.Windows.Media.DrawingImage),"quick diagram rendered");
        quick.Step(1);
        await WaitUntil(()=>Visuals<FlowDocumentScrollViewer>(quick).Any(v=>v.Document?.Blocks.OfType<Table>().Any()==true),"quick Markdown rendered");
        check(app.Quick==quick,"switch between content-based viewers");
        quick.Dismiss();
        await WaitUntil(()=>app.Quick==null,"close content preview");
        w.Add(diagram);
        await WaitUntil(()=>Visuals<Image>(w).Any(i=>i.Source is System.Windows.Media.DrawingImage),"diagram rendered");
        await shot(w,"drawio-render");
        w.Add(Path.Combine(folder,"shell.gcode"));
        await shot(w,"toolpath-render");
        var large=Path.Combine(folder,"long.bin");
        File.WriteAllText(large,string.Concat(Enumerable.Repeat(body,2800)));
        w.Add(large);
        await WaitUntil(()=>Visuals<BookStrip>(w).Any(b=>b.CurrentDocument!=null),"long Markdown");
        check(w.CurrentFile?.View is TextView,"virtual Markdown with editable source");
        w.ForceClose();
        app.Update(app.Settings with {theme="minimal"});
    }
}
#endif
