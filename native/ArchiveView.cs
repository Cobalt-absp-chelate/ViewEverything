using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using Entry=ViewEverything.Native.Archives.EntryRow;

namespace ViewEverything.Native;

public partial class ArchiveBrowser:UserControl
{
    public ArchiveBrowser()=>InitializeComponent();
}

internal sealed class ArchiveView:ToolbarDocument
{
    internal sealed record Row(string Name,string Path,bool Folder,Entry? Item,string Location="")
    {
        public string Size=>Folder?"":Item?.DisplaySize??"";
        public string Type=>Folder?"文件夹":Item?.Type??"";
        public string Lock=>Item?.encrypted==true?"\uE72E":"";
    }
    readonly ArchiveBrowser browser=new();
    readonly TextBox search=new(){Width=165,ToolTip="搜索压缩包",VerticalAlignment=VerticalAlignment.Center};
    readonly DispatcherTimer debounce=new(){Interval=TimeSpan.FromMilliseconds(110)};
    readonly Button up;
    readonly string target;
    Dictionary<string,List<Row>> folders=new(StringComparer.Ordinal);
    Entry[] entries=[];
    string? revision,password;
    bool partial,busy;
    CancellationTokenSource? extraction;
    internal string CurrentFolder {get;private set;}="";
    internal bool LoadedArchive=>revision!=null;
    internal ListBox FileList=>browser.Files;

    internal ArchiveView(string path,bool preview):base(path,preview)
    {
        string stem=Path.GetFileNameWithoutExtension(path);
        if(stem.Length==0)stem=Path.GetFileName(path)+" - 解压";
        if(stem.EndsWith(".tar",StringComparison.OrdinalIgnoreCase))stem=Path.GetFileNameWithoutExtension(stem);
        target=Path.Combine(Path.GetDirectoryName(path)!,Archives.SuggestedName(stem));
        up=Ui.Icon("\uE74A","上一级",Up);up.IsEnabled=false;
        Tools.Children.Add(up);
        var searchIcon=Ui.Glyph("\uE721",14);
        searchIcon.Margin=new Thickness(5,0,8,0);
        Tools.Children.Add(searchIcon);Tools.Children.Add(search);
        System.Windows.Automation.AutomationProperties.SetName(search,"搜索压缩包");
        if(!preview){
            Tools.Children.Add(Commands.Split());
            Tool("一键解压",()=>_=Extract(false,target),"解压到 "+target);
            Tool("解压到…",()=>Choose(false));
            Tool("提取所选…",()=>Choose(true));
            Tool("复制路径",CopyPaths);
        }
        Layout.Children.Add(browser);
        FileList.MouseDoubleClick+=(_,e)=>{
            if(e.ChangedButton==MouseButton.Left && ItemsControl.ContainerFromElement(FileList,e.OriginalSource as DependencyObject) is ListBoxItem)Activate();
        };
        FileList.PreviewKeyDown+=(_,e)=>{
            if(e.Key==Key.Enter)Activate();
            else if(e.Key==Key.Back)Up();
            else if(e.Key==Key.C && Keyboard.Modifiers==ModifierKeys.Control)CopyPaths();
            else return;
            e.Handled=true;
        };
        PreviewKeyDown+=(_,e)=>{
            if(e.Key==Key.F && Keyboard.Modifiers==ModifierKeys.Control){search.Focus();search.SelectAll();e.Handled=true;}
        };
        search.TextChanged+=(_,_)=>{debounce.Stop();debounce.Start();};
        debounce.Tick+=(_,_)=>{debounce.Stop();Refresh();};
        browser.Empty.Text="正在读取…";
        _=Run(LoadArchive);
    }

    static string EntryPath(Entry e)=>e.path.Replace('\\','/').Trim('/');
    static Dictionary<string,List<Row>> Index(Entry[] items,CancellationToken token)
    {
        var index=new Dictionary<string,List<Row>>(StringComparer.Ordinal){[""]=[]};
        foreach(var entry in items){
            token.ThrowIfCancellationRequested();
            string path=EntryPath(entry);
            if(path.Length==0)continue;
            int start=0,depth=0;
            string parent="";
            for(;;){
                int slash=path.IndexOf('/',start);
                if(++depth>128||index.Count>200000)throw new InvalidDataException("压缩包目录层级或数量过多。");
                if(slash<0 && !entry.directory){
                    index[parent].Add(new(path[start..],path,false,entry));
                    break;
                }
                string folder=slash<0?path:path[..slash];
                if(!index.ContainsKey(folder)){
                    index[parent].Add(new(folder[start..],folder,true,null));
                    index.Add(folder,[]);
                }
                if(slash<0)break;
                parent=folder;start=slash+1;
            }
        }
        foreach(var rows in index.Values)rows.Sort((a,b)=>a.Folder==b.Folder?
            StringComparer.CurrentCultureIgnoreCase.Compare(a.Name,b.Name):a.Folder?-1:1);
        return index;
    }

    async Task LoadArchive()
    {
        var token=Lifetime.Token;
        try{
            var data=await Task.Run(()=>{
                var result=Archives.List(FilePath,password,Preview,token);
                return (result,tree:Index(result.entries,token));
            },token);
            token.ThrowIfCancellationRequested();
            (entries,partial,revision)=data.result;
            folders=data.tree;
            Navigate(CurrentFolder);
        }catch(Archives.PasswordException){if(!token.IsCancellationRequested)AskPassword(()=>Run(LoadArchive));}
        catch(Exception) when(!token.IsCancellationRequested){browser.Empty.Text="";throw;}
    }

    internal void Navigate(string folder)
    {
        CurrentFolder=folder;
        if(!LoadedArchive)return;
        if(!folders.ContainsKey(folder))CurrentFolder="";
        search.Clear();debounce.Stop();
        up.IsEnabled=CurrentFolder.Length>0;
        var trail=browser.Crumbs.Children;
        trail.Clear();
        void Crumb(string name,string path){
            var control=Ui.Action(name,()=>Navigate(path));
            control.Background=System.Windows.Media.Brushes.Transparent;
            control.BorderThickness=new Thickness(0);control.MaxWidth=240;
            if(path==CurrentFolder)control.FontWeight=FontWeights.SemiBold;
            trail.Add(control);
        }
        Crumb(Path.GetFileName(FilePath),"");
        if(CurrentFolder.Length>0){
            string key="";
            foreach(string part in CurrentFolder.Split('/')){
                key=key.Length==0?part:key+"/"+part;
                trail.Add(Ui.Glyph("\uE76C",11));Crumb(part,key);
            }
        }
        browser.Trail.ScrollToRightEnd();
        Refresh();
    }

    void Refresh()
    {
        if(!LoadedArchive)return;
        var term=search.Text.Trim();
        var rows=term.Length==0?folders[CurrentFolder]:folders.Values.SelectMany(items=>items)
            .Where(item=>item.Name.Contains(term,StringComparison.CurrentCultureIgnoreCase))
            .Select(item=>item with{Location=item.Path.Length>item.Name.Length?item.Path[..^(item.Name.Length+1)]:""}).ToList();
        FileList.ItemsSource=rows;
        if(rows.Count>0)FileList.ScrollIntoView(rows[0]);
        browser.Summary.Text=partial?$"{rows.Count:N0} 项 · 部分预览":$"{rows.Count:N0} 项";
        browser.Empty.Text=rows.Count==0?(term.Length>0?"没有匹配项":"空文件夹"):"";
    }

    void Activate(){
        if(FileList.SelectedItem is Row {Folder:true} folder){Navigate(folder.Path);return;}
        if(!Preview)_=SaveAsAsync();
    }
    void Up(){
        int slash=CurrentFolder.LastIndexOf('/');
        Navigate(slash<0?"":CurrentFolder[..slash]);
    }
    void CopyPaths(){
        if(FileList.SelectedItems.Count>0)_=Run(()=>{Clipboard.SetText(string.Join(Environment.NewLine,FileList.SelectedItems.Cast<Row>().Select(r=>r.Path)));return Task.CompletedTask;});
    }
    void Choose(bool selected){
        if(busy||!LoadedArchive||Preview)return;
        if(selected && FileList.SelectedItems.Count==0){Notice("请选择文件或文件夹");return;}
        var picker=new OpenFolderDialog{Title=selected?"提取所选":"全部解压到",InitialDirectory=Path.GetDirectoryName(FilePath)};
        if(picker.ShowDialog(Window.GetWindow(this))==true)_=Extract(selected,picker.FolderName);
    }
    Entry[] Selection(){
        var rows=FileList.SelectedItems.Cast<Row>().ToArray();
        var ids=rows.Where(r=>r.Item!=null).Select(r=>r.Item!.id).ToHashSet();
        var dirs=rows.Where(r=>r.Folder).Select(r=>r.Path).ToHashSet(StringComparer.Ordinal);
        return entries.Where(e=>{
            if(ids.Contains(e.id))return true;
            if(dirs.Count==0)return false;
            string path=EntryPath(e);
            if(e.directory && dirs.Contains(path))return true;
            for(int i=path.IndexOf('/');i>=0;i=path.IndexOf('/',i+1))if(dirs.Contains(path[..i]))return true;
            return false;
        }).ToArray();
    }
    public override Task<bool> SaveAsAsync()
    {
        if(Preview||busy||!LoadedArchive)return Task.FromResult(false);
        if(FileList.SelectedItems.Count!=1 || FileList.SelectedItem is not Row {Item:{} entry}){
            Choose(true);return Task.FromResult(false);
        }
        var path=Ui.Save(this,Archives.SuggestedName(entry.path));
        if(path==null||path.Equals(FilePath,StringComparison.OrdinalIgnoreCase))return Task.FromResult(false);
        return Extract(false,path,entry,overwrite:File.Exists(path));
    }

    internal async Task<bool> Extract(bool selected,string destination,Entry? single=null,Entry[]? retry=null,bool overwrite=false)
    {
        if(Preview||busy||!LoadedArchive||Lifetime.IsCancellationRequested)return false;
        if(partial){Notice("目录未完整载入，无法解压");return false;}
        var items=retry??(single!=null?[single]:selected?Selection():entries);
        if(items.Length==0){Notice("没有可提取的内容");return false;}
        Task Repeat()=>Extract(false,destination,single,items,overwrite);
        if(password==null && items.Any(e=>e.encrypted)){AskPassword(Repeat);return false;}
        busy=true;
        using var job=CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token);
        extraction=job;
        var bar=new ProgressBar{Maximum=1,Height=5,VerticalAlignment=VerticalAlignment.Center};
        var dock=new DockPanel();
        var cancel=Ui.Action("取消",job.Cancel);DockPanel.SetDock(cancel,Dock.Right);
        dock.Children.Add(cancel);dock.Children.Add(bar);
        Footer(dock);Notice("");
        var progress=new Progress<double>(p=>{if(extraction==job)bar.Value=p;});
        try{
            await Task.Run(()=>{
                if(single==null)Archives.ExtractMany(FilePath,destination,items,revision,password,job.Token,progress);
                else Archives.Extract(FilePath,destination,single,revision,overwrite,password,job.Token,progress);
            },job.Token);
            if(job.IsCancellationRequested)return false;
            string folder=single==null?destination:Path.GetDirectoryName(destination)!;
            var result=new DockPanel();
            var open=Ui.Action("打开文件夹",()=>_=Run(()=>{
                Process.Start(new ProcessStartInfo("explorer.exe"){UseShellExecute=false,ArgumentList={folder}});
                return Task.CompletedTask;
            }));
            DockPanel.SetDock(open,Dock.Right);result.Children.Add(open);
            result.Children.Add(Ui.Label($"已提取到 {folder}"));
            Footer(result);return true;
        }catch(Archives.PasswordException){if(!job.IsCancellationRequested)AskPassword(Repeat);}
        catch(OperationCanceledException){Footer(null);}
        catch(Exception error){Footer(null);if(!job.IsCancellationRequested)Notice(error.Message);}
        finally{extraction=null;busy=false;}
        return false;
    }

    void Footer(UIElement? child){
        browser.Footer.Children.Clear();
        if(child!=null)browser.Footer.Children.Add(child);
        browser.Footer.Visibility=child==null?Visibility.Collapsed:Visibility.Visible;
    }
    void AskPassword(Func<Task> retry)
    {
        bool wrong=password!=null;
        password=null;
        browser.Empty.Text="";
        var row=new WrapPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center};
        row.Children.Add(Ui.Label(wrong?"密码错误，请重试":"压缩包密码"));
        var field=new PasswordBox{Width=175,Margin=new Thickness(10,4,8,4),Padding=new Thickness(6,4,6,4),VerticalContentAlignment=VerticalAlignment.Center};
        System.Windows.Automation.AutomationProperties.SetName(field,"压缩包密码");
        row.Children.Add(field);
        void Submit(){
            if(field.Password.Length==0)return;
            password=field.Password;field.Clear();Footer(null);_=retry();
        }
        field.KeyDown+=(_,e)=>{if(e.Key==Key.Enter){e.Handled=true;Submit();}};
        row.Children.Add(Ui.Action("确定",Submit));
        row.Children.Add(Ui.Action("取消",()=>{
            field.Clear();Footer(LoadedArchive?null:Ui.Action("解锁目录",()=>AskPassword(retry)));
        }));
        Footer(row);field.Focus();
    }
    public override void Dispose(){
        debounce.Stop();password=null;Footer(null);base.Dispose();
    }
}
