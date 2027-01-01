using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Input;
using System.Windows.Threading;

namespace ViewEverything.Native;

internal sealed partial class Workspace
{
    Border? commandHost;
    CommandRail? rail;
    double chromeHeight;
    FrameworkElement? commandIsland;
    Border? scrollEdge;
    double islandTop,tabOffset;
    bool inlineCommands;
    void ArrangeCommands()
    {
        if(commandIsland==null||fullscreen)return;
        var width=ActualWidth>0?ActualWidth:Width;
        if(!Theme.Glass){
            if(activeReader is ImageView standardImage)standardImage.FitCommands(width-host.Margin.Left-24);
            return;
        }
        double left=IsQuick?235:287, right=IsQuick?440:193;
        var available=width-left-right;
        var natural=CurrentFile?.View switch{
            PdfView=>IsQuick&&!QuickEditing?372:568,
            OfficeView=>IsQuick&&!QuickEditing?272:485,
            ImageView=>IsQuick&&!QuickEditing?245:623,
            SheetView=>510,MediaView=>IsQuick&&!QuickEditing?410:635,ModelView=>650,
            TextView=>435, _=>520
        };
        inlineCommands=available>=natural && commandIsland.ActualHeight<=60;
        if(activeReader is ImageView image)image.FitCommands(inlineCommands?available-8:width-38);
        islandTop=inlineCommands?7:56+tabOffset;
        commandIsland.Margin=inlineCommands?new Thickness(left,islandTop,right,0):new Thickness(15,islandTop,15,0);
        if(heading!=null)heading.MaxWidth=inlineCommands?155:double.PositiveInfinity;
        if(commandIsland.ActualHeight>0)SetSafeArea(commandIsland.ActualHeight);
    }
    void ReleaseCommands()
    {
        if(activeReader is not {} reader)return;
        activeReader=null;
        reader.PageSizeAvailable-=PageSizeChanged;
        if(commandIsland!=null)commandIsland.SizeChanged-=CommandHeightChanged;
        if(commandHost!=null){
            rail?.Detach();rail=null;
            commandHost.Child=null;
            reader.SetCommandBarHosted(false);
            reader.SetTopInset(0);
        }
        commandHost=null;commandIsland=null;scrollEdge=null;
    }

    void AttachCommands(double top)
    {
        if(CurrentFile?.View is not IReadingSurface reader)return;
        activeReader=reader;
        if(IsQuick)reader.PageSizeAvailable+=PageSizeChanged;
        if(fullscreen)return;
        reader.SetCommandBarHosted(true);
        var toolbar=reader.CommandBar;
        islandTop=chromeHeight=top;
        FrameworkElement content=reader is PdfView ? toolbar : (rail=new CommandRail(toolbar));
        commandHost=new Border{Child=content,Padding=new Thickness(4,0,4,0)};
        if(Theme.Glass){
            if(reader is PdfView)toolbar.Resources[typeof(Button)]=Application.Current.FindResource("GlassCommand");
            commandIsland=Lens(commandHost,24);
            commandIsland.Visibility=Visibility.Hidden;
            commandIsland.HorizontalAlignment=HorizontalAlignment.Center;
            commandIsland.Margin=new Thickness(14,top,14,0);
            ArrangeCommands();
        }else{
            commandIsland=commandHost;
            ArrangeCommands();
            commandHost.SetResourceReference(Border.BackgroundProperty,"Panel");
            commandHost.SetResourceReference(Border.BorderBrushProperty,"Line");
            commandHost.BorderThickness=new Thickness(0,0,0,1);
            commandHost.Padding=new Thickness(Theme.Fluent?10:12,3,8,3);
            commandHost.Margin=new Thickness(host.Margin.Left,top,0,0);
            if(reader is PdfView)toolbar.Resources[typeof(Button)]=Application.Current.FindResource(Theme.Fluent?"FluentCommand":"MistCommand");
        }
        commandIsland.VerticalAlignment=VerticalAlignment.Top;
        commandIsland.SizeChanged+=CommandHeightChanged;
        shell.Children.Add(commandIsland);
        SetSafeArea(42);
    }
    void CommandHeightChanged(object sender,SizeChangedEventArgs args)
    {
        if(!ReferenceEquals(sender,commandIsland))return;
        if(Theme.Glass){
            bool populated=args.NewSize.Width>24 && args.NewSize.Height>12;
            commandIsland.Visibility=populated?Visibility.Visible:Visibility.Hidden;
            if(!populated){activeReader?.SetTopInset(56+tabOffset);return;}
            if(inlineCommands&&args.NewSize.Height>60)ArrangeCommands();
        }
        SetSafeArea(args.NewSize.Height);
    }
    void SetSafeArea(double height)
    {
        if(!Theme.Glass){
            host.Margin=new Thickness(host.Margin.Left,chromeHeight+height,0,0);
            return;
        }
        var top=inlineCommands?56+tabOffset:islandTop+(height>0?height+7:0);
        activeReader?.SetTopInset(top);
        if(scrollEdge!=null)scrollEdge.Height=top+16;
    }
    // The glass and the edge veil both sample the same live, unobscured reader.
    // The gradient falls away before the first line of the document.
    void AddScrollEdge(double height)
    {
        var shade=new LinearGradientBrush();
        shade.StartPoint=new Point(0,0);shade.EndPoint=new Point(0,1);
        shade.GradientStops.Add(new GradientStop(Colors.White,0));
        shade.GradientStops.Add(new GradientStop(Color.FromArgb(216,255,255,255),.55));
        shade.GradientStops.Add(new GradientStop(Colors.Transparent,1));
        var sample=new VisualBrush(scene){AutoLayoutContent=false,Stretch=Stretch.None,AlignmentX=AlignmentX.Left,AlignmentY=AlignmentY.Top};
        var blurred=new Border{Background=sample,Effect=new BlurEffect{Radius=17,RenderingBias=RenderingBias.Performance}};
        var edge=new Grid{ClipToBounds=true};
        edge.Children.Add(blurred);
        edge.Children.Add(new Border{Background=Theme.Paint("#B5FFFFFF")});
        scrollEdge=new Border{Child=edge,Height=height,OpacityMask=shade,IsHitTestVisible=false,VerticalAlignment=VerticalAlignment.Top};
        shell.Children.Add(scrollEdge);
    }
}

public sealed partial class ImageView : IReadingSurface
{
    readonly StackPanel commandStack = new();
    public FrameworkElement CommandBar => commandStack;
    public Size? NaturalPageSize {get;private set;}
    public event Action<Size>? PageSizeAvailable;
    public void SetCommandBarHosted(bool hosted)
    {
        if(Content is not DockPanel root)return;
        if(hosted){
            root.Children.Remove(commandStack);
            commandStack.Background=Brushes.Transparent;
        }else if(commandStack.Parent==null){
            commandStack.SetResourceReference(Panel.BackgroundProperty,"Panel");
            root.Children.Insert(0,commandStack);
        }
    }
    public void SetTopInset(double dips){
        if(tiffMode) SetImageInset(dips);
        else singleCanvas.SetInset(dips);
    }
    void ReportSize()
    {
        if(Current is not {} state)return;
        var size=new Size(state.Bitmap.PixelWidth,state.Bitmap.PixelHeight);
        if(NaturalPageSize==size)return;
        NaturalPageSize=size;
        PageSizeAvailable?.Invoke(size);
    }
}



internal abstract class ToolbarDocument : DocumentView,IReadingSurface
{
    protected ToolbarDocument(string path,bool preview):base(path,preview){}
    public FrameworkElement CommandBar=>Tools;
    public Size? NaturalPageSize {get;private set;}
    public event Action<Size>? PageSizeAvailable;
    protected void ReportSize(Size size){
        NaturalPageSize=size;
        PageSizeAvailable?.Invoke(size);
    }
    public void SetCommandBarHosted(bool hosted)
    {
        if(hosted)Layout.Children.Remove(Tools);
        else if(Tools.Parent==null)Layout.Children.Insert(0,Tools);
        Tools.Margin=hosted?new Thickness(4,2,4,2):new Thickness(12,5,12,5);
    }
    public virtual void SetTopInset(double dips)=>Layout.Margin=new Thickness(0,dips,0,0);
}
