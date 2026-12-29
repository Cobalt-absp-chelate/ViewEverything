using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace ViewEverything.Native;

public interface IReadingSurface
{
    FrameworkElement CommandBar { get; }
    void SetCommandBarHosted(bool hosted);
    void SetTopInset(double dips);
    Size? NaturalPageSize { get; }
    event Action<Size>? PageSizeAvailable;
}

public interface IDocumentView : IDisposable
{
    bool IsDirty { get; }
    event EventHandler? DirtyChanged;
    Task<bool> SaveAsAsync();
}

internal abstract class DocumentView : UserControl, IDocumentView
{
    protected readonly string FilePath;
    protected readonly bool Preview;
    protected readonly DockPanel Layout = new();
    protected readonly WrapPanel Tools = new() { Margin = new Thickness(12, 6, 12, 6) };
    protected readonly CancellationTokenSource Lifetime = new();
    protected readonly TextBlock Status = new() { Margin = new Thickness(14, 6, 14, 6), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    public bool IsDirty { get; private set; }
    public event EventHandler? DirtyChanged;

    protected DocumentView(string path, bool preview)
    {
        FilePath = path;
        Preview = preview;
        Content = Layout;
        Layout.SetResourceReference(BackgroundProperty,"Panel");
        DockPanel.SetDock(Tools,Dock.Top);
        DockPanel.SetDock(Status,Dock.Bottom);
        Layout.Children.Add(Tools);
        Layout.Children.Add(Status);
        Status.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
    }
    protected void Changed(bool dirty=true)
    {
        if (IsDirty==dirty) return;
        IsDirty=dirty;
        DirtyChanged?.Invoke(this,EventArgs.Empty);
    }
    protected void Notice(string message)
    {
        Status.Text=message;
        Status.Visibility=message.Length>0?Visibility.Visible:Visibility.Collapsed;
    }
    protected Button Tool(string name, Action click, string? tip=null)
    {
        var b=Commands.Create(name,click,tip);
        Tools.Children.Add(b);
        return b;
    }
    protected async Task Run(Func<Task> action)
    {
        try { await action(); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!Lifetime.IsCancellationRequested) Notice(ex.Message); }
    }
    protected async Task<bool> Export(string suggested,Func<Stream,Task> write,bool clean=true)
    {
        var dest=Ui.Save(this,suggested);
        if (dest==null)return false;
        try {
            await Ui.Write(dest,write);
            if(clean)Changed(false);
            Notice("已保存 "+Path.GetFileName(dest));
            return true;
        }catch(Exception e){Notice(e.Message);return false;}
    }
    public virtual Task<bool> SaveAsAsync()=>Task.FromResult(false);
    public virtual void Dispose()=>Lifetime.Cancel();
}

internal static class Ui
{
    internal static Button Action(string label,Action action,string? tip=null)
    {
        var button=new Button{Content=label,ToolTip=tip,Margin=new Thickness(2),MinHeight=31,VerticalAlignment=VerticalAlignment.Center};
        button.Click+=(_,_)=>action();
        return button;
    }
    internal static TextBlock Glyph(string glyph,double size=16)=>new(){Text=glyph, FontFamily=new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),FontSize=size,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center};
    internal static Button Icon(string glyph,string label,Action action)
    {
        var b=Action("",action,label);
        b.Content=EditorSymbols.Icon(label,glyph);
        b.Width=34;b.Height=32;b.MinWidth=0;b.Padding=new Thickness(0);
        System.Windows.Automation.AutomationProperties.SetName(b,label);
        Commands.Tooltip(b);
        return b;
    }
    internal static TextBlock Label(string text,double size=14,FontWeight? weight=null)=>new(){Text=text, FontSize=size, FontWeight=weight??FontWeights.Normal,VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis};
    internal static string? Save(DependencyObject owner,string name)
    {
        var ext=Path.GetExtension(name);
        var dlg=new SaveFileDialog {FileName=Path.GetFileName(name),DefaultExt=ext,OverwritePrompt=true,AddExtension=true,Title="另存为"};
        return dlg.ShowDialog(Window.GetWindow(owner))==true ? dlg.FileName:null;
    }
    internal static async Task Write(string path,Func<Stream,Task> write)
    {
        var temp=Path.Combine(Path.GetDirectoryName(path)!, $".ve-{Guid.NewGuid():N}.tmp");
        try {
            await using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true))
                await write(stream);
            File.Move(temp,path,true);
        } finally {if(File.Exists(temp))File.Delete(temp);}
    }
    internal static string Size(long n)
    {
        var units=new[]{"B","KB","MB","GB","TB"};
        var i=0;double v=n;
        while(v>=1024&&i<units.Length-1){v/=1024;i++;}
        return $"{v:0.#} {units[i]}";
    }
    internal static string Name(string path,string suffix)=>Path.GetFileNameWithoutExtension(path)+suffix;
    internal static void Error(Exception ex)=>MessageBox.Show(ex.Message,"ViewEverything",MessageBoxButton.OK,MessageBoxImage.Warning);
}
