using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Threading.Tasks;
using System.Windows.Media;
using Microsoft.Win32;

namespace ViewEverything.Native;

internal sealed class ArchiveView : ToolbarDocument
{
    readonly ListView list=new(){BorderThickness=new Thickness(0),Margin=new Thickness(12)};
    readonly TextBox search=new(){Width=220,ToolTip="筛选路径"};
    readonly TextBlock summary=Ui.Label("");
    string? revision;
    public ArchiveView(string path,bool preview):base(path,preview)
    {
        VirtualizingPanel.SetScrollUnit(list,ScrollUnit.Pixel);
        VirtualizingPanel.SetVirtualizationMode(list,VirtualizationMode.Recycling);
        var searchIcon=Ui.Glyph("\uE721");searchIcon.Margin=new Thickness(7,0,8,0);
        Tools.Children.Add(searchIcon);Tools.Children.Add(search);Tools.Children.Add(Commands.Split());
        summary.Margin=new Thickness(8,0,9,0);summary.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        if(!preview)Tool("提取所选…",async()=>await SaveAsAsync());
        Tool("复制路径",()=>{if(list.SelectedItem is Archives.EntryRow item)Clipboard.SetText(item.path);});
        Tools.Children.Add(summary);
        var view=new GridView();
        view.Columns.Add(new GridViewColumn{Header="文件路径",DisplayMemberBinding=new Binding("path"),Width=460});
        view.Columns.Add(new GridViewColumn{Header="大小",DisplayMemberBinding=new Binding("DisplaySize"),Width=120});
        view.Columns.Add(new GridViewColumn{Header="类型",DisplayMemberBinding=new Binding("Type"),Width=110});
        list.SizeChanged+=(_,_)=>view.Columns[0].Width=Math.Max(180,list.ActualWidth-265);
        list.View=view;
        list.SelectionMode=SelectionMode.Single;
        list.MouseDoubleClick+=async(_,_)=>{if(!Preview)await SaveAsAsync();};
        search.TextChanged+=(_,_)=>{
            list.Items.Filter=value=>value is Archives.EntryRow item&&item.path.Contains(search.Text,StringComparison.CurrentCultureIgnoreCase);
            summary.Text=$"{list.Items.Count:N0} 项";
        };
        Layout.Children.Add(list);
        _=Run(async()=>{
            var result=await Task.Run(()=>Archives.List(path));
            if(Lifetime.IsCancellationRequested)return;
            list.ItemsSource=result.entries;
            revision=result.revision;
            summary.Text=$"{result.entries.Length:N0} 项";
            if(result.truncated)Notice("仅列出前 10,000 项");
        });
    }
    public override async Task<bool> SaveAsAsync(){
        if(Preview||list.SelectedItem is not Archives.EntryRow {extractable:true} entry){Notice("请选择可提取的文件");return false;}
        var path=Ui.Save(this,Archives.SuggestedName(entry.path));
        if(path==null||path.Equals(FilePath,StringComparison.OrdinalIgnoreCase))return false;
        bool overwrite=File.Exists(path);
        try{await Task.Run(()=>Archives.Extract(FilePath,path,entry,revision,overwrite));Notice("已提取 "+Path.GetFileName(path));return true;}
        catch(Exception e){Notice(e.Message);return false;}
    }
}
