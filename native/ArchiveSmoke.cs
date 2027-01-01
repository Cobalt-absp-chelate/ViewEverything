#if DEBUG
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace ViewEverything.Native;
internal static partial class Smoke
{
    static async Task CheckArchives(Desktop app,string folder,Action<bool,string> check,Func<Workspace,string,Task> shot)
    {
        string file=Path.Combine(folder,"设计资料.data");
        using(var zip=new ZipArchive(File.Create(file),ZipArchiveMode.Create)){
            foreach(string name in new[]{"外壳/上盖/版本记录.md","外壳/底板/面板.stl","外壳/装配图.drawio","外壳/尺寸表.csv","预览/效果图.png","说明.txt"}){
                using var writer=new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(name);
            }
        }
        var bounds=new System.Drawing.Rectangle(40,40,48,48);
        app.Update(app.Settings with {theme="liquid"});
        app.Preview([file],bounds);
        var quick=app.Quick!;
        await WaitUntil(()=>quick.CurrentFile?.View is ArchiveView {LoadedArchive:true},"archive preview");
        var browser=(ArchiveView)quick.CurrentFile!.View!;
        check(browser.FileList.Items.Count==3 && !Visuals<PasswordBox>(browser).Any(),"normal archive no password field");
        check(!Visuals<Button>(browser.CommandBar).Any(b=>b.Content?.ToString()=="一键解压"),"preview has no extraction commands");
        browser.Navigate("外壳");
        check(browser.FileList.Items.Count==4,"nested folder");
        quick.TestPromote();
        check(!quick.NativeVisible && app.Quick==null,"opening archive dismisses preview immediately");
        var owner=app.ActiveEditor!;
        await WaitUntil(()=>owner.CurrentFile?.View is ArchiveView {LoadedArchive:true},"opened archive");
        var opened=(ArchiveView)owner.CurrentFile!.View!;
        check(opened.CurrentFolder=="外壳" && opened.FileList.Items.Count==4,"keep archive location on open");
        await shot(owner,"archive");
        string output=Path.Combine(folder,Guid.NewGuid().ToString("N"));
        opened.FileList.SelectedIndex=0;
        check(await opened.Extract(true,output) && Directory.GetFiles(output,"*",SearchOption.AllDirectories).Length==1,"extract selected folder");
        check(!await opened.Extract(true,output),"reject overwrite");
        var samples=Environment.GetEnvironmentVariable("VE_MEDIA_SAMPLES");
        if(samples!=null && File.Exists(Path.Combine(samples,"mixed.zip"))){
            owner.Add(Path.Combine(samples,"mixed.zip"));
            await WaitUntil(()=>owner.CurrentFile?.View is ArchiveView {LoadedArchive:true},"mixed zip");
            var mixed=(ArchiveView)owner.CurrentFile!.View!;
            var entries=mixed.FileList.Items.Cast<ArchiveView.Row>().ToList();
            mixed.FileList.SelectedItem=entries.Single(e=>e.Name=="plain.txt");
            check(await mixed.Extract(true,output) && !Visuals<PasswordBox>(mixed).Any(),"plain selection inside encrypted zip");
            mixed.FileList.SelectedItem=entries.Single(e=>e.Name=="secret.txt");
            await mixed.Extract(true,output);
            await WaitUntil(()=>Visuals<PasswordBox>(mixed).Any(),"encrypted selection prompts");
            void Submit(ArchiveView viewer,string value){
                Visuals<PasswordBox>(viewer).Single().Password=value;
                Visuals<Button>(viewer).Single(b=>b.Content?.ToString()=="确定").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            Submit(mixed,"bad");
            await WaitUntil(()=>Visuals<PasswordBox>(mixed).Any(),"retry wrong password");
            check(!File.Exists(Path.Combine(output,"secret.txt")),"wrong password leaves no output");
            Submit(mixed,"sample123");
            await WaitUntil(()=>File.Exists(Path.Combine(output,"secret.txt")),"encrypted extraction succeeds");
            check(!Visuals<PasswordBox>(mixed).Any(),"password hidden after successful extraction");
            if(File.Exists(Path.Combine(samples,"hidden.7z"))){
                owner.Add(Path.Combine(samples,"hidden.7z"));
                var hidden=(ArchiveView)owner.CurrentFile!.View!;
                await WaitUntil(()=>Visuals<PasswordBox>(hidden).Any(),"encrypted directory prompts");
                Submit(hidden,"sample123");
                await WaitUntil(()=>hidden.LoadedArchive,"unlock archive directory");
                check(hidden.FileList.Items.Count>0,"unlocked 7z");
            }
        }
        foreach(var doc in owner.Documents.ToArray())if(doc.View is ArchiveView)owner.CloseFile(doc);
        app.Update(app.Settings with {theme="minimal"});
    }
}
#endif
