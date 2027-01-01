using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ViewEverything.Native;

internal sealed class DrawioView : ToolbarDocument
{
    readonly ComboBox tabs=new(){Width=150,VerticalAlignment=VerticalAlignment.Center,Visibility=Visibility.Collapsed};
    readonly ScrollViewer scroll=new(){
        HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
        HorizontalContentAlignment=HorizontalAlignment.Center,VerticalContentAlignment=VerticalAlignment.Center,
        PanningMode=PanningMode.Both,Padding=new Thickness(12)};
    readonly Image image=new(){Stretch=Stretch.Fill};
    readonly TextBlock scaleLabel=Ui.Label("",13);
    DrawioPage[] pages=[];
    CancellationTokenSource? rendering;
    Point? drag;
    bool fit=true;
    double scale=1;

    internal DrawioView(string path,bool preview):base(path,preview)
    {
        AutomationProperties.SetName(tabs,"图表页");
        Tools.Children.Add(tabs);
        Tool("缩小",()=>Zoom(.8));
        Tool("放大",()=>Zoom(1.25));
        Tools.Children.Add(Ui.Icon("\uE9A6","适应窗口",Fit));
        scaleLabel.Width=58;
        scaleLabel.TextAlignment=TextAlignment.Center;
        Tools.Children.Add(scaleLabel);
        if(!preview)Tool("导出视图",async()=>await SaveAsAsync(),"导出当前页为 PNG");
        scroll.SetResourceReference(BackgroundProperty,"Canvas");
        scroll.Content=image;
        Layout.Children.Add(scroll);
        scroll.SizeChanged+=(_,_)=>{if(fit)Fit();};
        scroll.PreviewMouseWheel+=(_,e)=>{
            if(Keyboard.Modifiers!=ModifierKeys.Control)return;
            Zoom(e.Delta>0?1.15:1/1.15,e.GetPosition(scroll));e.Handled=true;
        };
        image.MouseLeftButtonDown+=(_,e)=>{
            if(e.ClickCount==2){Fit();return;}
            drag=e.GetPosition(scroll);image.CaptureMouse();e.Handled=true;
        };
        image.MouseMove+=(_,e)=>{
            if(drag is not Point previous)return;
            Point current=e.GetPosition(scroll);drag=current;
            scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset+previous.X-current.X);
            scroll.ScrollToVerticalOffset(scroll.VerticalOffset+previous.Y-current.Y);
        };
        image.MouseLeftButtonUp+=(_,_)=>image.ReleaseMouseCapture();
        image.LostMouseCapture+=(_,_)=>drag=null;
        tabs.SelectionChanged+=(_,_)=>{if(tabs.SelectedIndex>=0)ShowPage(tabs.SelectedIndex);};
        _=Run(async()=>{
            var token=Lifetime.Token;
            pages=await Task.Run(()=>DrawioPage.Open(path,token),token);
            token.ThrowIfCancellationRequested();
            tabs.ItemsSource=pages.Select(p=>p.Name).ToArray();
            tabs.Visibility=pages.Length>1?Visibility.Visible:Visibility.Collapsed;
            tabs.SelectedIndex=0;
        });
    }

    void ShowPage(int index)
    {
        rendering?.Cancel();
        rendering?.Dispose();
        rendering=CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token);
        var token=rendering.Token;
        image.Source=null;
        Notice("");
        _=Run(async()=>{
            DrawingImage drawing;
            try{drawing=await Task.Run(()=>DrawioDrawing.Render(pages[index],token),token);}
            catch(Exception) when(token.IsCancellationRequested){return;}
            token.ThrowIfCancellationRequested();
            image.Source=drawing;
            ReportSize(new Size(drawing.Width,drawing.Height));
            Fit();
        });
    }

    void Fit()
    {
        fit=true;
        if(image.Source is not {} source || scroll.ActualWidth<=32 || scroll.ActualHeight<=32)return;
        SetScale(Math.Min(2,Math.Min((scroll.ActualWidth-28)/source.Width,(scroll.ActualHeight-28)/source.Height)));
        scroll.ScrollToHome();
    }

    void SetScale(double value)
    {
        if(image.Source is not {} source)return;
        scale=Math.Clamp(value,.00001,Math.Min(32,4_000_000/Math.Max(source.Width,source.Height)));
        image.Width=source.Width*scale;
        image.Height=source.Height*scale;
        scaleLabel.Text=scale<.01?$"{scale:P2}":$"{scale:P0}";
        image.Cursor=fit?Cursors.Arrow:Cursors.Hand;
    }

    void Zoom(double factor,Point? focus=null)
    {
        if(image.Source==null)return;
        fit=false;
        var at=focus??new Point(scroll.ViewportWidth/2,scroll.ViewportHeight/2);
        var pixel=scroll.TranslatePoint(at,image);
        double initial=scale;
        SetScale(initial*factor);
        scroll.ScrollToHorizontalOffset(pixel.X*scale/initial-at.X+12);
        scroll.ScrollToVerticalOffset(pixel.Y*scale/initial-at.Y+12);
    }

    public override Task<bool> SaveAsAsync()
    {
        if(image.Source is not DrawingImage drawing)return Task.FromResult(false);
        return Export(Ui.Name(FilePath,".png"),stream=>Task.Run(()=>{
            double ratio=Math.Min(2,4096/Math.Max(drawing.Width,drawing.Height));
            var visual=new DrawingVisual();
            var bounds=new Rect(0,0,Math.Ceiling(drawing.Width*ratio),Math.Ceiling(drawing.Height*ratio));
            using(var dc=visual.RenderOpen())dc.DrawImage(drawing,bounds);
            var target=new RenderTargetBitmap((int)bounds.Width,(int)bounds.Height,96,96,PixelFormats.Pbgra32);
            target.Render(visual);
            var encoder=new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(target));
            encoder.Save(stream);
        },Lifetime.Token));
    }

    public override void Dispose()
    {
        base.Dispose();
        rendering?.Dispose();
        image.Source=null;
    }
}
