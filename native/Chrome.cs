using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Path=System.IO.Path;

namespace ViewEverything.Native;

internal sealed partial class Workspace
{
    bool VerticalTabs=>!Theme.Glass&&!Theme.Fluent&&!IsQuick;
    readonly Grid overlay=new();
    bool sidebarHidden;
    FrameworkElement Lens(UIElement content,double radius=20,FrameworkElement? sample=null)
    {
        if(!Theme.Glass)return (FrameworkElement)content;
        var lens=new GlassPanel {Source=sample??(CurrentFile?.View is ModelView model && model.Backdrop.Parent!=null && !model.DisplayingToolpath ? model.Backdrop : scene),Radius=radius,Clarity=App.Settings.transparency/100d,Child=content};
        lenses.Add(lens);return lens;
    }
    static StackPanel Row()=>new(){Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
    static void DockChild(DockPanel panel,UIElement child,Dock side){DockPanel.SetDock(child,side);panel.Children.Add(child);}
    static Button Bare(string icon,string title,Action action){
        var b=Ui.Icon(icon,title,action);
        b.SetResourceReference(StyleProperty,"Plain");
        return b;
    }
    internal void RefreshTheme(bool rebuild)
    {
        foreach(var lens in lenses)lens.Clarity=App.Settings.transparency/100d;
        if(!rebuild)return;
        ReleaseCommands();
        ClearDrop();
        root.Children.Clear();scene.Children.Clear();shell.Children.Clear();lenses.Clear();overlay.Children.Clear();
        if(host.Parent is Panel parent)parent.Children.Remove(host);
        root.Children.Add(scene);root.Children.Add(shell);root.Children.Add(overlay);
        SetResourceReference(BackgroundProperty,"Canvas");
        SetResourceReference(ForegroundProperty,"Ink");
        shell.RowDefinitions.Clear();shell.ColumnDefinitions.Clear();
        tabs=null;tabScroll=null;heading=null;tabBodies.Clear();
        var loaded=CurrentFile!=null;
        bool side=loaded&&VerticalTabs&&!sidebarHidden&&App.Settings.sidebar&&!fullscreen && (ActualWidth>0?ActualWidth:Width)>=780;
        var top=fullscreen?0:Theme.Glass?56:Theme.Fluent?46:48;
        var under=loaded&&!IsQuick&&!fullscreen&&(Theme.Glass||VerticalTabs&&!side)&&Documents.Count>1?39:0;
        var immersive=Theme.Glass&&CurrentFile?.View is IReadingSurface;
        scene.Background=Theme.Brush("Canvas");
        if(Theme.Glass&&!fullscreen&&loaded&&CurrentFile?.View is not ModelView)AddScrollEdge(top+under+15);
        tabOffset=under;
        if(loaded){
            host.Margin=fullscreen||immersive?new Thickness(0):new Thickness(side?200:0,top+under,0,0);
            host.Background=Theme.Brush("Panel");

            scene.Children.Add(host);
        }else scene.Children.Add(Home());
        if(!fullscreen){
            var bar=TitleBar();
            bar.Height=top;bar.VerticalAlignment=VerticalAlignment.Top;
            shell.Children.Add(bar);
            if(side){
                var sidebar=new DockPanel{Margin=new Thickness(10,top+5,10,12),Width=180,HorizontalAlignment=HorizontalAlignment.Left};
                var plus=Ui.Action("＋  打开文件",()=>Pick(),"Ctrl+O");plus.HorizontalAlignment=HorizontalAlignment.Stretch;
                DockChild(sidebar,plus,Dock.Bottom);
                sidebar.Children.Add(TabStrip(true));
                shell.Children.Add(sidebar);
            }else if(under>0){
                var strip=TabStrip(false);
                strip.VerticalAlignment=VerticalAlignment.Top;strip.Margin=new Thickness(14,top,14,0);strip.Height=36;
                shell.Children.Add(strip);
            }
        }
        if(fullscreen && Theme.Glass)AddFullscreenControls(loaded);
        AttachCommands(top+under);
        AddResizeHandles();
        RefreshTabs();
        if(gridVisible){gridVisible=false;ToggleGallery();}
        else if(settings!=null){HideSettings();ShowSettings();}
    }

    void RefreshQuickHeader(){
        if(!IsVisible||!IsQuick||closing||fullscreen)return;
        var old=shell.Children.OfType<DockPanel>().FirstOrDefault();
        if(old==null)return;
        var index=shell.Children.IndexOf(old);
        shell.Children.RemoveAt(index);
        var bar=TitleBar();bar.Height=Theme.Glass?56:Theme.Fluent?46:48;
        bar.VerticalAlignment=VerticalAlignment.Top;shell.Children.Insert(index,bar);
        lenses.RemoveAll(lens=>!lens.IsLoaded&&lens!=commandIsland&&!bar.IsAncestorOf(lens));
    }
    FrameworkElement TitleBar()
    {
        var bar=new DockPanel{Background=Brushes.Transparent,Margin=new Thickness(Theme.Glass?14:0,0,Theme.Glass?12:0,0)};
        bar.MouseLeftButtonDown+=(_,e)=>{
            if(e.Handled||e.OriginalSource is not (DockPanel or TextBlock or Grid or StackPanel))return;
            if(e.ClickCount==2)Maximize();
            else if(e.LeftButton==MouseButtonState.Pressed){
                if(WindowState==WindowState.Maximized){var p=PointToScreen(e.GetPosition(this));WindowState=WindowState.Normal;Left=p.X/VisualTreeHelper.GetDpi(this).DpiScaleX-ActualWidth/2;Top=0;}
                DragMove();
            }
        };
        if(Theme.Glass){
            DockChild(bar,WindowLights(),Dock.Left);
        } else {
            var buttons=Row();
            void Caption(string glyph,string tip,Action action){
                var b=Bare(glyph,tip,action);b.Width=46;b.Height=Theme.Fluent?46:42;b.Margin=new Thickness(0);
                b.Content=Ui.Glyph(glyph,12);
                if(tip=="关闭"){
                    b.MouseEnter+=(_,_)=>{b.Background=Theme.Paint("#C42B1C");b.Foreground=Brushes.White;};
                    b.MouseLeave+=(_,_)=>{b.ClearValue(BackgroundProperty);b.ClearValue(ForegroundProperty);};
                }
                buttons.Children.Add(b);
            }
            if(!IsQuick)Caption("\uE921","最小化",()=>WindowState=WindowState.Minimized);
            Caption(WindowState==WindowState.Maximized?"\uE923":"\uE922","最大化或还原",Maximize);
            Caption("\uE8BB","关闭",()=>{if(IsQuick)Dismiss();else Close();});
            DockChild(bar,buttons,Dock.Right);
            var brand=Brand();brand.Margin=new Thickness(16,0,12,0);DockChild(bar,brand,Dock.Left);
        }
        var actions=Row();
        bool narrow=IsQuick&&(ActualWidth>0?ActualWidth:Width)<655;
        if(narrow){
            actions.Children.Add(Bare("\uE76B","上一个",()=>Step(-1)));
            actions.Children.Add(Bare("\uE76C","下一个",()=>Step(1)));
            actions.Children.Add(Bare("\uE712","预览操作",()=>QuickMenu(actions)));
            actions.Children.Add(Ui.Action("打开",Promote));
        }else
        if(IsQuick){
            actions.Children.Add(Bare("\uE76B","上一个",()=>Step(-1)));
            actions.Children.Add(Bare("\uE76C","下一个",()=>Step(1)));
            actions.Children.Add(Bare(slideTimer.IsEnabled?"\uE769":"\uE768","自动播放",()=>{if(slideTimer.IsEnabled)slideTimer.Stop();else slideTimer.Start();RefreshTheme(true);}));
            actions.Children.Add(Bare("\uE80A","索引表",ToggleGallery));
            if(!QuickEditing && CurrentFile?.View is ImageView)
                actions.Children.Add(Bare("\uE7AD","向左旋转 · 按住 Alt 向右旋转",()=>QuickAction(Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))));
            var media=CurrentFile?.View is MediaView;
            if(CurrentFile is {Mode:ViewMode.Auto} && CurrentFile.View is not (ArchiveView or BookView or FailureView or ModelView or GCodeView or LargeTextView or DrawioView))
                actions.Children.Add(Bare(QuickEditing?"\uE73E":media?"\uE8A7":"\uE70F",QuickEditing?"结束编辑":media?"修剪":"编辑与标记",QuickEdit));
            if(CurrentFile?.View is ImageView or PdfView)actions.Children.Add(Bare("\uE8D2","识别文字  Ctrl+Shift+T",()=>_=RecognizeAsync()));
            actions.Children.Add(Bare("\uE712","更多",()=>QuickMenu(actions)));
            actions.Children.Add(Bare("\uE72D","共享",Share));
            actions.Children.Add(Ui.Action("打开",Promote));
        }else{
            if(CurrentFile!=null){
                if(!Theme.Fluent && Documents.Count==1)actions.Children.Add(Bare("\uE8E5","打开文件  Ctrl+O",()=>Pick()));
                if(CurrentFile.View is ImageView or PdfView)actions.Children.Add(Bare("\uE8D2","识别文字  Ctrl+Shift+T",()=>_=RecognizeAsync()));
                actions.Children.Add(Bare("\uE946","文件信息  Ctrl+I",FileInfoPanel));
                actions.Children.Add(Bare("\uE72D","共享",Share));
            }
            if(!Theme.Glass||CurrentFile==null)actions.Children.Add(Bare("\uE713","设置  Ctrl+,",ShowSettings));
            actions.Children.Add(Bare("\uE712","更多",()=>ShowMenu(actions)));
        }
        if(Theme.Glass && IsQuick && !narrow && actions.Children.Count>=4){
            var leftGroup=Row();
            int count=IsQuick?4:2;
            for(int index=0;index<count;index++){
                var item=actions.Children[0];actions.Children.RemoveAt(0);leftGroup.Children.Add(item);
            }
            var pair=Row();pair.Margin=new Thickness(0,0,4,0);
            var main=Lens(leftGroup);main.Margin=new Thickness(0,0,10,0);
            pair.Children.Add(main);pair.Children.Add(Lens(actions));DockChild(bar,pair,Dock.Right);
        }else{
        var group=Lens(actions);group.VerticalAlignment=VerticalAlignment.Center;group.Margin=new Thickness(8,0,8,0);
        DockChild(bar,group,Dock.Right);
        }
        if(CurrentFile!=null&&!IsQuick&&Theme.Fluent){
            var strip=TabStrip(false);
            strip.Margin=new Thickness(0,6,58,0);
            bar.Children.Add(strip);
        }else {
            if(CurrentFile!=null&&!IsQuick&&!Theme.Fluent){
                bool gallery=Theme.Glass||ActualWidth<780||!App.Settings.sidebar;
                var nav=Bare(gallery?"\uE80A":"\uE89E",gallery?"所有标签页":"显示或隐藏文件列表",()=>{if(gallery)ToggleGallery();else{sidebarHidden=!sidebarHidden;RefreshTheme(true);}});
                var n=Lens(nav);n.VerticalAlignment=VerticalAlignment.Center;n.Margin=new Thickness(0,0,10,0);
                DockChild(bar,n,Dock.Left);
            }
            heading=Ui.Label(CurrentFile?.Name??(Theme.Glass?"":"ViewEverything"),Theme.Glass?15:14,FontWeights.SemiBold);
            heading.IsHitTestVisible=false;
            heading.HorizontalAlignment=HorizontalAlignment.Left;
            if(Theme.Glass && CurrentFile!=null)heading.MaxWidth=IsQuick?158:160;
            bar.Children.Add(heading);
        }
        return bar;
    }
    StackPanel WindowLights()
    {
        var lights=Row();
        lights.Margin=fullscreen?new Thickness(9,3,9,3):new Thickness(5,0,13,0);
        lights.Children.Add(Light("#FF5F57","关闭","\uE8BB",()=>{if(IsQuick)Dismiss();else Close();}));
        if(!IsQuick)lights.Children.Add(Light("#FEBC2E","最小化","\uE921",()=>{
            if(fullscreen)FullScreen();
            WindowState=WindowState.Minimized;
        }));
        lights.Children.Add(Light("#28C840",fullscreen?"退出全屏  Esc":"全屏",fullscreen?"\uE73F":"\uE740",FullScreen));
        return lights;
    }

    void AddFullscreenControls(bool loaded)
    {
        var lights=WindowLights();
        var capsule=Lens(lights,18);
        capsule.HorizontalAlignment=HorizontalAlignment.Left;
        capsule.VerticalAlignment=VerticalAlignment.Top;
        capsule.Margin=new Thickness(14,10,0,0);
        shell.Children.Add(capsule);
        if(!loaded)return;

        // Keep a top-edge target when the document needs the entire screen.
        var edge=new Border{Height=8,VerticalAlignment=VerticalAlignment.Top,Background=Brushes.Transparent};
        shell.Children.Add(edge);
        var delay=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(1900)};
        void Show(){
            delay.Stop();
            capsule.Visibility=Visibility.Visible;
            if(Theme.Motion)Theme.Reveal(capsule);
        }
        delay.Tick+=(_,_)=>{
            delay.Stop();
            if(!capsule.IsMouseOver && !edge.IsMouseOver && !capsule.IsKeyboardFocusWithin)
                capsule.Visibility=Visibility.Hidden;
        };
        edge.MouseEnter+=(_,_)=>Show();
        edge.MouseLeave+=(_,_)=>delay.Start();
        capsule.MouseEnter+=(_,_)=>delay.Stop();
        capsule.MouseLeave+=(_,_)=>delay.Start();
        capsule.Unloaded+=(_,_)=>delay.Stop();
        delay.Start();
    }

    void Maximize(){
        if(fullscreen){FullScreen();return;}
        WindowState=WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized;
        RefreshTheme(true);
    }
    static FrameworkElement Brand(){
        var icon=new Image{Width=24,Height=24,Source=BitmapFrame.Create(new Uri("pack://application:,,,/app.ico"))};
        return icon;
    }
    static Button Light(string color,string title,string glyph,Action action){
        var b=Bare(glyph,title,action);b.Margin=new Thickness(0);b.Height=28;b.Width=21;b.MinHeight=0;
        var g=new Grid{Width=14,Height=14};g.Children.Add(new Ellipse{Fill=Theme.Paint(color),Stroke=Theme.Paint("#20000000"),StrokeThickness=1});
        var mark=Ui.Glyph(glyph,8);mark.Foreground=Theme.Paint("#8A000000");mark.Visibility=Visibility.Hidden;
        g.Children.Add(mark);b.Content=g;
        b.MouseEnter+=(_,_)=>mark.Visibility=Visibility.Visible;
        b.MouseLeave+=(_,_)=>mark.Visibility=Visibility.Hidden;
        return b;
    }
    ScrollViewer TabStrip(bool vertical){
        tabs=new StackPanel{Orientation=vertical?Orientation.Vertical:Orientation.Horizontal};
        tabScroll=new ScrollViewer{Content=tabs,VerticalScrollBarVisibility=vertical?ScrollBarVisibility.Auto:ScrollBarVisibility.Disabled,
            HorizontalScrollBarVisibility=vertical?ScrollBarVisibility.Disabled:ScrollBarVisibility.Hidden,VerticalContentAlignment=VerticalAlignment.Center,Focusable=false};
        var strip=tabScroll;
        strip.SizeChanged+=(_,e)=>{
            if (!e.WidthChanged || strip!=tabScroll || vertical || tabs==null || CurrentFile==null) return;
            double itemWidth=Math.Clamp((strip.ActualWidth-42)/Math.Max(1,Documents.Count)-2,116,Theme.Fluent?174:225);
            foreach(var tab in tabBodies.Values) tab.Width=itemWidth;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                if (strip==tabScroll && CurrentFile!=null && tabBodies.TryGetValue(CurrentFile,out var active)) active.BringIntoView();
            });
        };
        if(!vertical)tabScroll.PreviewMouseWheel+=(_,e)=>{tabScroll?.ScrollToHorizontalOffset(tabScroll.HorizontalOffset-e.Delta);e.Handled=true;};
        return tabScroll;
    }
    internal void RefreshTabs()
    {
        Title=CurrentFile==null?"ViewEverything":CurrentFile.Name+(CurrentFile.Dirty?" •":"")+(IsQuick?" — 快速预览":" — ViewEverything");
        if(heading!=null)heading.Text=(CurrentFile?.Name??(Theme.Glass?"":"ViewEverything"))+(CurrentFile?.Dirty==true?"  •":"");
        if(tabs==null)return;
        tabs.Children.Clear();tabBodies.Clear();
        foreach(var d in Documents){
            var selected=d==CurrentFile;
            var box=new Border{Height=tabs.Orientation==Orientation.Vertical?(App.Settings.compact?34:41):34,CornerRadius=Theme.Fluent?new CornerRadius(8,8,0,0):new CornerRadius(Theme.Glass?15:6),
                Margin=tabs.Orientation==Orientation.Vertical?new Thickness(0,1,0,3):new Thickness(1,0,1,0),ToolTip=d.Path,
                Background=selected?Theme.Brush(Theme.Glass?"Selection":"Panel"):Brushes.Transparent};
            if(tabs.Orientation==Orientation.Horizontal){
                var room=(tabScroll?.ActualWidth>0?tabScroll.ActualWidth:ActualWidth)-42;
                box.Width=Math.Clamp(room/Documents.Count-2,116,Theme.Fluent?174:225);
            }
            tabBodies[d]=box;
            var row=new DockPanel{Margin=new Thickness(10,0,4,0)};
            var close=Bare("\uE8BB","关闭标签  Ctrl+W",()=>CloseFile(d));close.Content=Ui.Glyph("\uE8BB",10);
            close.Height=24;close.MinHeight=0;close.Width=24;close.Margin=new Thickness(0);
            close.Opacity=selected?1:0;
            DockChild(row,close,Dock.Right);
            var type=Ui.Glyph(Readers.Glyph(d.Format),15);type.Margin=new Thickness(0,0,8,0);type.Foreground=Theme.Brush(selected?"Accent":"Muted");
            DockChild(row,type,Dock.Left);
            var title=Ui.Label((d.Dirty?"•  ":"")+d.Name,13,selected?FontWeights.SemiBold:FontWeights.Normal);title.Foreground=Theme.Brush("Ink");
            row.Children.Add(title);box.Child=row;
            box.MouseEnter+=(_,_)=>{if(!selected)box.Background=Theme.Brush("Hover");close.Opacity=1;};
            box.MouseLeave+=(_,_)=>{if(!selected){box.Background=Brushes.Transparent;close.Opacity=0;}};
            box.ContextMenu=new ContextMenu();
            box.ContextMenuOpening+=(_,e)=>{
                e.Handled=true;
                var menu=TabMenu(d);
                menu.PlacementTarget=box;menu.Placement=PlacementMode.MousePoint;menu.IsOpen=true;
            };
            TrackDrag(box,d);
            tabs.Children.Add(box);
            if(selected)box.Loaded+=(_,_)=>box.BringIntoView();
        }
        if(!VerticalTabs||tabs.Orientation==Orientation.Horizontal)tabs.Children.Add(Bare("\uE710","打开新标签  Ctrl+O",()=>Pick()));
    }
    static void Entry(ContextMenu menu,string label,Action action,string hint="",bool enabled=true)
    {
        var item=new MenuItem{Header=label,InputGestureText=hint,IsEnabled=enabled};
        var glyph=label switch{
            "打开文件…"=>"\uE8E5","新建窗口" or "移至新窗口" or "在新窗口中打开…"=>"\uE8A7",
            "合并所有窗口"=>"\uE8FD","全屏"=>"\uE740","设置…"=>"\uE713",
            "关闭文件" or "关闭" or "关闭其他标签"=>"\uE8BB","退出 ViewEverything"=>"\uE7E8",
            "在文件夹中显示"=>"\uE8B7","所有标签页" or "索引表"=>"\uE80A",
            "复制路径" or "复制文件"=>"\uE8C8","另存副本…"=>"\uE792",
            "识别文字"=>"\uE8D2","自动播放"=>"\uE768","暂停播放"=>"\uE769",
            "修剪"=>"\uE8A7","编辑与标记"=>"\uE70F","结束编辑"=>"\uE73E",
            "向左旋转" or "向右旋转"=>"\uE7AD","共享" or "通过 Windows 共享…" or "共享原文件…"=>"\uE72D",
            _=>null
        };
        if(glyph!=null)item.Icon=EditorSymbols.Icon(label,glyph,15);
        item.Click+=(_,_)=>action();menu.Items.Add(item);
    }
    ContextMenu TabMenu(Document d){
        var menu=new ContextMenu{FontSize=14};
        Entry(menu,"移至新窗口",()=>Detach(d,false));
        foreach(var w in App.Editors.Where(w=>w!=this)) Entry(menu,"移至  "+(w.CurrentFile?.Name??"空白窗口"),()=>w.MoveHere(d));
        Entry(menu,"合并所有窗口",MergeAll,"",App.Editors.Count>1);
        menu.Items.Add(new Separator());
        Entry(menu,"复制路径",()=>Clipboard.SetText(d.Path));
        Entry(menu,"在文件夹中显示",()=>RevealFile(d.Path));
        Entry(menu,"关闭其他标签",()=>{foreach(var f in Documents.Where(x=>x!=d).ToArray())CloseFile(f);});
        Entry(menu,"关闭",()=>CloseFile(d),"Ctrl+W");
        return menu;
    }
    void ViewOptions(ContextMenu menu)
    {
        if(CurrentFile is not {} doc)return;
        var group=new MenuItem{Header="查看方式",Icon=Ui.Glyph("\uE890",15)};
        foreach(var (mode,label) in new[]{(ViewMode.Auto,"自动渲染"),(ViewMode.Text,"纯文本"),(ViewMode.Hex,"十六进制")}){
            var item=new MenuItem{Header=label,IsCheckable=true,IsChecked=doc.Mode==mode};
            item.Click+=(_,_)=>{if(CurrentFile==doc)SwitchView(mode);};
            group.Items.Add(item);
        }
        menu.Items.Add(group);
    }
    void QuickMenu(FrameworkElement anchor){
        var menu=new ContextMenu{PlacementTarget=anchor,Placement=PlacementMode.Bottom,FontSize=14};
        ViewOptions(menu);
        Entry(menu,"索引表",ToggleGallery,"Ctrl+Enter");
        Entry(menu,slideTimer.IsEnabled?"暂停播放":"自动播放",()=>{if(slideTimer.IsEnabled)slideTimer.Stop();else slideTimer.Start();});
        Entry(menu,"全屏",FullScreen,"F11");
        if(!QuickEditing && CurrentFile?.View is ImageView){
            Entry(menu,"向左旋转",()=>QuickAction(false));
            Entry(menu,"向右旋转",()=>QuickAction(true));
        }
        if(CurrentFile is {Mode:ViewMode.Auto} && CurrentFile.View is not (ArchiveView or BookView or FailureView or ModelView or GCodeView or LargeTextView or DrawioView))
            Entry(menu,QuickEditing?"结束编辑":CurrentFile?.View is MediaView?"修剪":"编辑与标记",QuickEdit);
        if(CurrentFile?.View is ImageView or PdfView)Entry(menu,"识别文字",()=>_=RecognizeAsync(),"Ctrl+Shift+T");
        Entry(menu,"共享",Share);
        menu.IsOpen=true;
    }
    void ShowMenu(FrameworkElement anchor){
        var menu=new ContextMenu{PlacementTarget=anchor,Placement=PlacementMode.Bottom,FontSize=14};
        Entry(menu,"打开文件…",()=>Pick(),"Ctrl+O");
        Entry(menu,"在新窗口中打开…",()=>Pick(true),"Ctrl+Shift+O");
        Entry(menu,"新建窗口",()=>App.NewWindow().Raise(),"Ctrl+N");
        Entry(menu,"合并所有窗口",MergeAll,"",App.Editors.Count>1);
        if(CurrentFile is {} d){
            Entry(menu,"移至新窗口",()=>Detach(d,false));
            Entry(menu,"所有标签页",ToggleGallery);
            ViewOptions(menu);
            menu.Items.Add(new Separator());
            Entry(menu,"在文件夹中显示",()=>RevealFile(d.Path));
            Entry(menu,"复制路径",()=>Clipboard.SetText(d.Path));
            Entry(menu,"关闭文件",()=>CloseFile(d),"Ctrl+W");
        }
        Entry(menu,"设置…",ShowSettings,"Ctrl+,");
        Entry(menu,"全屏",FullScreen,"F11");
        Entry(menu,"退出 ViewEverything",App.Quit);
        menu.IsOpen=true;
    }
    static void RevealFile(string path){
        var info=new ProcessStartInfo("explorer.exe"){UseShellExecute=false};info.ArgumentList.Add("/select,"+path);Process.Start(info);
    }
    void Share(){
        if(CurrentFile==null)return;
        var menu=new ContextMenu{Placement=PlacementMode.MousePoint};
        var path=CurrentFile.Path;
        Entry(menu,CurrentFile.Dirty?"共享原文件…":"通过 Windows 共享…",()=>ShareFile(path));
        menu.Items.Add(new Separator());
        Entry(menu,"复制文件",()=>{var list=new System.Collections.Specialized.StringCollection{path};Clipboard.SetFileDropList(list);});
        Entry(menu,"复制路径",()=>Clipboard.SetText(path));
        Entry(menu,"另存副本…",async()=>{var dest=Ui.Save(this,Path.GetFileName(path));if(dest!=null)try{await Ui.Write(dest,async output=>{await using var file=File.OpenRead(path);await file.CopyToAsync(output);});}catch(Exception ex){Ui.Error(ex);}});
        menu.IsOpen=true;
    }

    FrameworkElement Home()
    {
        var grid=new Grid();
        var stack=new StackPanel{VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center,Margin=new Thickness(0,0,0,40)};
        var icon=Ui.Glyph("\uE8B7",50);icon.Foreground=Theme.Brush("Muted");icon.Margin=new Thickness(0,4,0,17);
        stack.Children.Add(icon);
        var title=Ui.Label("拖放文件到此处",23,FontWeights.SemiBold);title.HorizontalAlignment=HorizontalAlignment.Center;stack.Children.Add(title);
        var action=Ui.Action("打开文件",()=>Pick(),"Ctrl+O");
        action.Width=144;action.Height=42;action.Margin=new Thickness(0,22,0,0);action.FontWeight=FontWeights.SemiBold;
        action.SetResourceReference(StyleProperty,"Plain");action.Background=Theme.Brush("Accent");action.Foreground=Brushes.White;
        stack.Children.Add(action);
        if(App.Recent.Count>0){
            var recent=Ui.Action("最近打开  ⌄",()=>{
                var menu=new ContextMenu{Placement=PlacementMode.MousePoint};
                foreach(var file in App.Recent.ToArray())Entry(menu,Path.GetFileName(file),()=>App.Open([file],this));
                menu.Items.Add(new Separator());Entry(menu,"清除记录",()=>{App.Recent.Clear();App.PersistRecent();RefreshTheme(true);});menu.IsOpen=true;
            });
            recent.Margin=new Thickness(0,8,0,0);recent.HorizontalAlignment=HorizontalAlignment.Center;stack.Children.Add(recent);
        }
        grid.Children.Add(stack);
        return grid;
    }
}
