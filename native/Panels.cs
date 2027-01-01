using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Controls.Primitives;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace ViewEverything.Native;

internal sealed partial class Workspace
{
    void HideSettings(){
        recognition?.Cancel(); RecognizedText=null;
        if(settings!=null)overlay.Children.Remove(settings);
        settings=null;scene.Effect=null;gridVisible=false;
        lenses.RemoveAll(x=>!x.IsLoaded);
        host.Focus();
    }
    Border Sheet(string title,UIElement contents,double width=540)
    {
        HideSettings();
        var shade=new Border{Background=Theme.Paint(Theme.Glass?"#24102538":"#38213439")};
        if(!Theme.Fluent)scene.Effect=new BlurEffect{Radius=Theme.Glass?16:13};
        var body=new DockPanel{Margin=new Thickness(24,18,24,22)};
        var header=new DockPanel{Margin=new Thickness(0,0,0,13)};
        DockChild(header,Bare("\uE8BB","关闭",HideSettings),Dock.Right);
        header.Children.Add(Ui.Label(title,21,FontWeights.SemiBold));
        DockChild(body,header,Dock.Top);
        body.Children.Add(new ScrollViewer{Content=contents,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
        var panel=new Border{Background=Theme.Glass?Theme.Paint("#A6F5F9FC"):Theme.Brush("Panel"),CornerRadius=new CornerRadius(Theme.Glass?24:Theme.Fluent?8:10),Child=body};
        var surface=Lens(panel,24);
        surface.Width=width;surface.MaxWidth=Math.Max(240,ActualWidth-32);surface.MaxHeight=Math.Max(240,ActualHeight-42);
        surface.HorizontalAlignment=HorizontalAlignment.Center;surface.VerticalAlignment=VerticalAlignment.Center;
        shade.Child=surface;shade.MouseLeftButtonDown+=(_,e)=>{if(e.OriginalSource==shade)HideSettings();};
        settings=shade;overlay.Children.Add(shade);
        Theme.Reveal(surface);
        return shade;
    }
    internal void ShowSettings()
    {
        var panel=new StackPanel();
        var prefs=App.Settings;
        void Section(string name){
            var label=Ui.Label(name,15,FontWeights.SemiBold);label.Margin=new Thickness(0,13,0,10);panel.Children.Add(label);
        }
        void Setting(string name,FrameworkElement control){
            var line=new DockPanel{MinHeight=42,Margin=new Thickness(0,1,3,1)};
            control.VerticalAlignment=VerticalAlignment.Center;
            DockChild(line,control,Dock.Right);
            line.Children.Add(Ui.Label(name));
            panel.Children.Add(line);
        }
        void Switch(string name,bool value,Action<bool> set){
            var toggle=new CheckBox{IsChecked=value,ToolTip=name,VerticalAlignment=VerticalAlignment.Center};toggle.SetResourceReference(StyleProperty,"Switch");
            toggle.Click+=(_,_)=>set(toggle.IsChecked==true);
            System.Windows.Automation.AutomationProperties.SetName(toggle,name);
            Setting(name,toggle);
        }
        Section("外观与个性化");
        var choices=new UniformGrid{Columns=3,Rows=1};panel.Children.Add(choices);
        foreach(var (key,label) in new[]{("minimal","雾岚"),("liquid","液态玻璃"),("windows","Windows")}){
            var layout=new StackPanel();
            layout.Children.Add(new ThemeThumbnail(key){Height=78});
            var caption=new DockPanel{Margin=new Thickness(5,7,5,2)};
            if(key==prefs.theme){
                var mark=Ui.Glyph("\uE73E",14);mark.Foreground=Theme.Brush("Accent");
                DockChild(caption,mark,Dock.Right);
            }
            var name=Ui.Label(label,14,prefs.theme==key?FontWeights.SemiBold:FontWeights.Normal);
            if(key==prefs.theme)name.Foreground=Theme.Brush("Accent");
            caption.Children.Add(name);
            layout.Children.Add(caption);
            var button=Ui.Action("",()=>App.Update(App.Settings with {theme=key}));
            System.Windows.Automation.AutomationProperties.SetName(button,label);
            button.SetResourceReference(StyleProperty,"Plain");button.Content=layout;button.Padding=new Thickness(5);button.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            button.BorderThickness=new Thickness(1.5);button.BorderBrush=Theme.Brush(key==prefs.theme?"Accent":"Line");
            choices.Children.Add(button);
        }
        if(Theme.Glass){
            var row=Row();var value=Ui.Label(prefs.transparency+"%");value.Width=45;value.TextAlignment=TextAlignment.Right;
            var slider=new Slider{Minimum=0,Maximum=100,Width=195,Margin=new Thickness(0,0,11,0),Value=prefs.transparency,TickFrequency=1,IsSnapToTickEnabled=true};
            System.Windows.Automation.AutomationProperties.SetName(slider,"玻璃透明度");
            slider.ValueChanged+=(_,_)=>{value.Text=$"{slider.Value:0}%";foreach(var lens in lenses)lens.Clarity=slider.Value/100;};
            void Commit(){if((int)slider.Value!=App.Settings.transparency)App.Update(App.Settings with {transparency=(int)slider.Value});}
            slider.PreviewMouseLeftButtonUp+=(_,_)=>Commit();slider.KeyUp+=(_,_)=>Commit();slider.LostKeyboardFocus+=(_,_)=>Commit();
            row.Children.Add(slider);row.Children.Add(value);Setting("玻璃透明度",row);
        }else if(!Theme.Fluent){
            Switch("侧边文件列表",prefs.sidebar,b=>{sidebarHidden=false;App.Update(App.Settings with {sidebar=b});});
            Switch("紧凑排列",prefs.compact,b=>App.Update(App.Settings with {compact=b}));
        }
        Switch("界面动画",prefs.motion,b=>App.Update(App.Settings with {motion=b}));
        Section("文件与窗口");
        var mode=new ComboBox{ItemsSource=new[]{"在标签页中打开","每个文件独立窗口"},SelectedIndex=prefs.separate?1:0,MinWidth=155,Padding=new Thickness(8,4,8,4)};
        mode.SelectionChanged+=(_,_)=>App.Update(App.Settings with {separate=mode.SelectedIndex==1});
        Setting("打开方式",mode);
        Switch("保留最近打开的文件",prefs.remember,b=>{App.Update(App.Settings with {remember=b});if(CurrentFile==null)RefreshTheme(true);});
        Setting("设置默认应用",Ui.Action("打开 Windows 设置",()=>{try{Integration.Associate();}catch(Exception ex){Ui.Error(ex);}}));
        Section("快速预览");
        Switch("快捷预览与托盘常驻",prefs.enabled,b=>{App.Update(App.Settings with {enabled=b});ShowSettings();});
        var shortcut=Ui.Action(prefs.shortcut.Replace("Space","空格"),()=>{});
        shortcut.IsEnabled=prefs.enabled;
        shortcut.Click+=(_,_)=>{
            shortcut.Focus();shortcut.Content="按下快捷键…";
            void Record(object s,KeyEventArgs e){
                e.Handled=true;
                var key=e.Key==Key.System?e.SystemKey:e.Key;
                if(key is Key.LeftAlt or Key.RightAlt or Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)return;
                if(key!=Key.Escape){
                    var main=System.Windows.Forms.Keys.None;
                    var vk=KeyInterop.VirtualKeyFromKey(key);
                    if(!Enum.IsDefined(typeof(System.Windows.Forms.Keys),vk))return;
                    main=(System.Windows.Forms.Keys)vk;
                    var mods=Keyboard.Modifiers;
                    var code=(mods.HasFlag(ModifierKeys.Control)?"Ctrl+":"")+(mods.HasFlag(ModifierKeys.Alt)?"Alt+":"")+(mods.HasFlag(ModifierKeys.Shift)?"Shift+":"")+(mods.HasFlag(ModifierKeys.Windows)?"Win+":"")+(main==System.Windows.Forms.Keys.Space?"Space":main.ToString());
                    App.Update(App.Settings with {shortcut=code});
                }
                shortcut.Content=App.Settings.shortcut.Replace("Space","空格");shortcut.PreviewKeyDown-=Record;
            }
            shortcut.PreviewKeyDown+=Record;
            shortcut.LostKeyboardFocus+=(_,_)=>{shortcut.PreviewKeyDown-=Record;shortcut.Content=App.Settings.shortcut.Replace("Space","空格");};
        };
        Setting("预览快捷键",shortcut);
        Switch("开机自启",Integration.Startup,b=>{if(b&&!App.Settings.enabled)App.Update(App.Settings with {enabled=true});Integration.SetStartup(b);ShowSettings();});
        Sheet("设置",panel,558);
    }
    void FileInfoPanel(){
        if(CurrentFile==null)return;
        var f=new FileInfo(CurrentFile.Path);
        if(!f.Exists)return;
        var content=new StackPanel();
        void Detail(string label,string value){
            var l=Ui.Label(label,13,FontWeights.SemiBold);l.Foreground=Theme.Brush("Muted");l.Margin=new Thickness(0,10,0,4);content.Children.Add(l);
            content.Children.Add(new TextBox{Text=value,IsReadOnly=true,Background=Brushes.Transparent,BorderThickness=new Thickness(0),TextWrapping=TextWrapping.Wrap,Padding=new Thickness(0)});
        }
        Detail("名称",f.Name);Detail("位置",f.DirectoryName??"");Detail("大小",$"{Ui.Size(f.Length)}  ·  {f.Length:N0} 字节");
        Detail("创建时间",f.CreationTime.ToString("F"));Detail("修改时间",f.LastWriteTime.ToString("F"));
        var locked=new CheckBox{Content="只读",IsChecked=f.IsReadOnly,Margin=new Thickness(0,12,0,12)};
        locked.Click+=(_,_)=>{try{f.IsReadOnly=locked.IsChecked==true;}catch(Exception ex){locked.IsChecked=f.IsReadOnly;Ui.Error(ex);}};
        content.Children.Add(locked);
        var line=Row();line.Children.Add(Ui.Action("复制路径",()=>Clipboard.SetText(f.FullName)));line.Children.Add(Ui.Action("在文件夹中显示",()=>RevealFile(f.FullName)));content.Children.Add(line);
        Sheet("文件信息",content,470);
    }

    async void ToggleGallery()
    {
        if(gridVisible){HideSettings();return;}
        slideTimer.Stop();
        var panel=new WrapPanel();
        var sheet=Sheet(IsQuick?"索引表":"所有标签页",panel,870);
        gridVisible=true;
        string[] items;
        try{
            items=IsQuick?selectedFiles??directory??await Task.Run(()=>Directory.EnumerateFiles(Path.GetDirectoryName(CurrentFile!.Path)!).Order(StringComparer.OrdinalIgnoreCase).ToArray()):Documents.Select(d=>d.Path).ToArray();
        }catch(Exception e){HideSettings();Ui.Error(e);return;}
        if(settings!=sheet)return;
        int index=0;
        async void More(){
            var end=Math.Min(index+60,items.Length);
            while(index<end&&settings==sheet){
                var path=items[index++];
                var stack=new StackPanel{Width=130};
                var tile=new Grid{Height=83,Margin=new Thickness(3),Background=Theme.Brush("Canvas")};
                var format=FindFile(path)?.Format??"";
                var icon=Ui.Glyph(Readers.Glyph(format),32);
                tile.Children.Add(icon);stack.Children.Add(tile);
                var label=Ui.Label(Path.GetFileName(path),13);label.Margin=new Thickness(3,5,3,4);stack.Children.Add(label);
                var button=Ui.Action("",()=>{HideSettings();if(IsQuick)ShowOne(path);else if(FindFile(path) is {} d)Select(d);},path);
                button.Content=stack;button.Padding=new Thickness(5);
                if(CurrentFile?.Path==path)button.Background=Theme.Brush("Selection");
                panel.Children.Add(button);
                try{
                        if(format.Length==0)format=await Task.Run(()=>FileProbe.Detect(path));
                        if(sheet!=settings)return;
                        icon.Text=Readers.Glyph(format);
                        if(!Readers.IsPhoto(format))continue;
                        var image=await Task.Run(()=>{
                            using var input=File.OpenRead(path);
                            var b=new BitmapImage();b.BeginInit();b.StreamSource=input;b.DecodePixelWidth=144;b.CacheOption=BitmapCacheOption.OnLoad;b.EndInit();b.Freeze();return b;
                        });
                        tile.Children.Clear();tile.Children.Add(new Image{Source=image,Stretch=Stretch.Uniform});
                }catch(Exception e) when(e is not OutOfMemoryException){ }
            }
            if(index<items.Length&&settings==sheet){
                var button=Ui.Action("显示更多",()=>{});button.Click+=(_,_)=>{panel.Children.Remove(button);More();};panel.Children.Add(button);
            }
        }
        More();
    }
}
