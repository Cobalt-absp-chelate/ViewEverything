#if DEBUG
using System;
using System.Linq;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ViewEverything.Native;

internal static partial class Smoke
{
    static void CheckExtraModels(string folder,Action<bool,string> check)
    {
        string file=Path.Combine(folder,"mesh.data");
        void Mesh(string type,string source){
            File.WriteAllText(file,source);
            check(FileProbe.Detect(file)==type,"header "+type);
            check(ModelView.TestModel(file).Parts>0,"mesh "+type);
        }
        Mesh(".x3d","<X3D profile='Interchange' version='3.3'><Scene><Shape><Box size='2 1 2'/></Shape></Scene></X3D>");
        Mesh(".ac","AC3Db\nOBJECT world\nkids 1\nOBJECT poly\nname \"part\"\nnumvert 3\n0 0 0\n1 0 0\n0 1 0\nnumsurf 1\nSURF 0x30\nmat 0\nrefs 3\n0 0 0\n1 1 0\n2 0 1\nkids 0\n");
        Mesh(".dxf","0\nSECTION\n2\nENTITIES\n0\n3DFACE\n8\n0\n10\n0\n20\n0\n30\n0\n11\n10\n21\n0\n31\n0\n12\n0\n22\n10\n32\n0\n13\n0\n23\n10\n33\n0\n0\nENDSEC\n0\nEOF\n");
    }

    static async Task CheckFullscreen(Workspace w,Action<bool,string> check,Func<Workspace,string,Task> shot)
    {
        Button Find(string name)=>Visuals<Button>(w).First(b=>b.IsVisible && b.ToolTip?.ToString()==name);
        void Click(string name)=>Find(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var prior=w.PixelBounds;
        Click("全屏");await Task.Delay(180);
        check(Find("关闭").IsVisible && Find("最小化").IsVisible,"fullscreen controls visible");
        await shot(w,"fullscreen-glass");
        Click("退出全屏  Esc");await Task.Delay(180);
        check(Math.Abs(w.PixelBounds.Width-prior.Width)<3,"fullscreen returns to prior bounds");
    }

    static async Task CheckPdfSidebar(Desktop app,PdfView pdf,string folder,Action<bool,string> check)
    {
        foreach(var theme in new[]{"minimal","windows","liquid"}){
            app.Update(app.Settings with {theme=theme});
            await Task.Delay(230);
            var list=pdf.ThumbList;
            var scroll=Visuals<ScrollViewer>(list).First();
            await WaitUntil(()=>scroll.ScrollableHeight>100,"pixel thumbnail extent "+theme);
            foreach(int y in new[]{10,13,17,21,25}){
                scroll.ScrollToVerticalOffset(y);
                await WaitUntil(()=>Math.Abs(scroll.VerticalOffset-y)<1,"continuous thumbnail offset "+theme);
            }
            check(VirtualizingPanel.GetScrollUnit(list)==ScrollUnit.Pixel,"pixel thumbnail drag "+theme);
        }
        var owner=(Workspace)Window.GetWindow(pdf)!;
        owner.ToggleMediaFullscreen();
        await Task.Delay(200);
        var exit=Visuals<Button>(owner).Single(b=>b.ToolTip?.ToString()=="退出全屏  Esc");
        check(exit.IsVisible,"fullscreen document exit reachable");
        await Task.Delay(1950);
        var edge=Visuals<Border>(owner).First(b=>b.Height==8 && b.VerticalAlignment==VerticalAlignment.Top && b.Background==Brushes.Transparent);
        edge.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice,Environment.TickCount){RoutedEvent=System.Windows.Input.Mouse.MouseEnterEvent});
        check(exit.IsVisible,"mouse at top restores controls");
        exit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Task.Delay(250);
        var menu=pdf.TestFileMenu();
        try{
            await Task.Delay(300);
            var item=menu.Items.OfType<MenuItem>().First(i=>i.Header?.ToString()=="单页显示");
            item.Focus();
            await Task.Delay(120);
            var body=Visuals<MenuGlass>(menu).Single();
            check(body.ActualWidth>170 && body.ActualHeight>180,"glass PDF menu");
            var bmp=new RenderTargetBitmap((int)Math.Ceiling(menu.ActualWidth),(int)Math.Ceiling(menu.ActualHeight),96,96,PixelFormats.Pbgra32);
            bmp.Render(menu);
            var encoder=new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            using var file=File.Create(Path.Combine(folder,"pdf-menu.png"));
            encoder.Save(file);
        }finally{menu.IsOpen=false;}
    }
}

public sealed partial class PdfView
{
    internal ListBox ThumbList=>_previews;
    internal ContextMenu TestFileMenu(){OpenFileMenu();return _fileMenu.ContextMenu!;}
}
#endif
