using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ViewEverything.Native;

// Paint the empty canvas before loading the document framework.
internal sealed class StartWindow:Form
{
    readonly bool fromTray;
    readonly Preferences prefs;
    readonly NotifyIcon tray;
    readonly Peek peek;
    readonly CancellationTokenSource stop=new();
    readonly string history=Path.Combine(Bootstrap.Home,"recent.json");
    readonly ApplicationContext loop=new();
    Launch? request;
    bool full,dragging,leaving;
    Rectangle restore;
    FormWindowState before;
    int hover,pressed,keyboard;
    readonly ToolTip tips=new(){InitialDelay=380,ReshowDelay=80};
    bool glass=>prefs.theme=="liquid";
    bool fluent=>prefs.theme=="windows";
    bool recent;
    float ScaleFactor=>DeviceDpi/96f;
    Color Ink=>Color.FromArgb(32,34,36);
    Color Accent=>glass?Color.FromArgb(0,114,232):fluent?Color.FromArgb(0,103,192):Color.FromArgb(20,107,90);

    [DllImport("user32.dll")]static extern bool ReleaseCapture();
    [DllImport("user32.dll")]static extern nint SendMessage(nint handle,int msg,nint w,nint l);
    [DllImport("dwmapi.dll")]static extern int DwmSetWindowAttribute(nint h,int key,ref int value,int size);

    internal StartWindow(bool background,Rectangle? previous=null)
    {
        fromTray=background;
        prefs=new();
        try{
            string config=Path.Combine(Bootstrap.Home,"settings.json");
            if(File.Exists(config))prefs=JsonSerializer.Deserialize<Preferences>(File.ReadAllText(config))??new();
        }catch(Exception e) when(e is IOException or JsonException or UnauthorizedAccessException){}
        if(background)prefs=prefs with{enabled=true};
        recent=prefs.remember && File.Exists(history);
        Text="ViewEverything";
        Icon=Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        FormBorderStyle=FormBorderStyle.None;
        StartPosition=FormStartPosition.Manual;
        BackColor=glass?Color.White:fluent?Color.FromArgb(243,243,243):Color.FromArgb(240,244,243);
        SetStyle(ControlStyles.ResizeRedraw|ControlStyles.AllPaintingInWmPaint|ControlStyles.UserPaint,true);
        var work=Screen.FromPoint(Cursor.Position).WorkingArea;
        var dpi=ScaleFactor;
        int w=(int)Math.Min(1130*dpi,work.Width*.89),h=(int)Math.Min(754*dpi,work.Height*.89);
        Bounds=new Rectangle(work.X+(work.Width-w)/2,work.Y+(work.Height-h)/2,w,h);
        MinimumSize=new Size((int)(580*dpi),(int)(390*dpi));
        if(previous is {} bounds && Screen.AllScreens.Any(s=>s.WorkingArea.IntersectsWith(bounds)))Bounds=bounds;
        MaximizedBounds=Screen.FromRectangle(Bounds).WorkingArea;
        int radius=2;
        DwmSetWindowAttribute(Handle,33,ref radius,4);
        peek=new Peek((files,origin)=>ActivateReader(files,origin),()=>{},()=>false);
        peek.Configure(prefs.enabled?prefs.shortcut:"");
        tray=new NotifyIcon{Text=Text,Icon=Icon,Visible=true};
        tray.MouseUp+=(_,e)=>{if(e.Button==MouseButtons.Right)Popup(true);};
        tray.DoubleClick+=(_,_)=>Reveal();
        FormClosing+=(_,e)=>{
            if(!leaving && prefs.enabled && e.CloseReason==CloseReason.UserClosing){
                e.Cancel=true;Hide();return;
            }
            Exit();
        };
        if(!background)Reveal();
#if DEBUG
        if(background && Environment.GetEnvironmentVariable("VE_SHELL_PREVIEW") is {} file && Environment.GetEnvironmentVariable("VE_SHELL_TEST")!=null)
            BeginInvoke(()=>{Environment.SetEnvironmentVariable("VE_SHELL_PREVIEW",null);ActivateReader([file],new Rectangle(100,100,48,48));});
        if(!background && Environment.GetEnvironmentVariable("VE_SHELL_TEST") is {} test){
            BeginInvoke(()=>{
                using var capture=new Bitmap(Width,Height);
                DrawToBitmap(capture,new Rectangle(0,0,Width,Height));
                capture.Save(Path.Combine(test,"home.png"),System.Drawing.Imaging.ImageFormat.Png);
            });
        }
#endif
    }

    internal Launch? WaitForReader()
    {
        _=Listen();
        Application.Run(loop);
        SynchronizationContext.SetSynchronizationContext(null);
        return request;
    }

    async Task Listen()
    {
        while(!stop.IsCancellationRequested){
            try{
                await using var server=new NamedPipeServerStream(Bootstrap.Pipe,PipeDirection.In,1,PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(stop.Token).ConfigureAwait(false);
                var files=await JsonSerializer.DeserializeAsync<string[]>(server,cancellationToken:stop.Token).ConfigureAwait(false);
                if(files==null)continue;
                if(files.Length==0)BeginInvoke(Reveal);
                else {BeginInvoke(()=>ActivateReader(files));return;}
            }catch(Exception e) when(e is OperationCanceledException or ObjectDisposedException or InvalidOperationException){return;}
            catch(Exception e) when(e is IOException or JsonException){await Task.Delay(40).ConfigureAwait(false);}
        }
    }

    void Exit()
    {
        if(leaving)return;
        leaving=true;
        stop.Cancel();
        tray.Visible=false;
        loop.ExitThread();
    }
    void ActivateReader(string[] files,Rectangle? origin=null,bool settings=false,bool extra=false,bool split=false)
    {
        if(leaving)return;
        Rectangle? bounds=Visible ? full?restore:WindowState==FormWindowState.Normal?Bounds:RestoreBounds : null;
        request=new Launch(files,bounds,(full?before:WindowState)==FormWindowState.Maximized,full,origin,settings,extra && Visible,fromTray,split);
        Exit();
    }
    void Reveal()
    {
        if(leaving)return;
        AllowDrop=true;
        Show();
        if(WindowState==FormWindowState.Minimized)WindowState=FormWindowState.Normal;
        Activate();
    }
    void Pick(bool separate=false)
    {
        using var picker=new OpenFileDialog{Multiselect=true,Title="打开文件"};
        if(picker.ShowDialog(this)==DialogResult.OK)ActivateReader(picker.FileNames,split:separate);
    }
    void Popup(bool system=false,bool files=false)
    {
        var menu=new ContextMenuStrip{ShowImageMargin=false,BackColor=BackColor,ForeColor=Ink,
            Font=SystemFonts.MessageBoxFont,Renderer=new HomeMenuRenderer(Accent,glass,BackColor)};
        menu.Padding=new Padding(5,5,5,5);
        void Item(string title,Action click){
            var item=menu.Items.Add(title,null,(_,_)=>click());
            item.Padding=new Padding(10,5,15,5);
        }
        if(files){
            try{
                foreach(var path in JsonSerializer.Deserialize<string[]>(File.ReadAllText(history))??[]){
                    var value=path;
                    Item(Path.GetFileName(value).Replace("&","&&"),()=>{
                        if(File.Exists(value))ActivateReader([value]);else MessageBox.Show(this,"文件已移动或删除。",Text);
                    });
                }
            }catch(Exception e) when(e is IOException or JsonException or UnauthorizedAccessException){}
            menu.Items.Add(new ToolStripSeparator());
            Item("清除记录",()=>{try{File.Delete(history);recent=false;Invalidate();}catch(Exception e){MessageBox.Show(this,e.Message,Text);}});
        }else{
            if(system)Item("打开 ViewEverything",Reveal);
            else {Item("打开文件…",()=>Pick());Item("在新窗口中打开…",()=>Pick(true));}
            Item("新建窗口",()=>ActivateReader([],extra:true));
            Item("设置…",()=>ActivateReader([],settings:true));
            if(!system)Item(full?"退出全屏":"全屏",ToggleFull);
            menu.Items.Add(new ToolStripSeparator());
            Item("退出 ViewEverything",Exit);
        }
        menu.Closed+=(_,_)=>{if(!IsDisposed && !leaving && IsHandleCreated)BeginInvoke(()=>menu.Dispose());};
        menu.Show(Cursor.Position);
    }

    void ToggleFull()
    {
        if(!full){
            before=WindowState;WindowState=FormWindowState.Normal;restore=Bounds;
            full=true;Bounds=Screen.FromControl(this).Bounds;
        }else{
            full=false;Bounds=restore;WindowState=before;
        }
        Invalidate();
    }
    void Maximize(){
        if(full){ToggleFull();return;}
        MaximizedBounds=Screen.FromControl(this).WorkingArea;
        WindowState=WindowState==FormWindowState.Maximized?FormWindowState.Normal:FormWindowState.Maximized;
    }
    protected override bool ProcessCmdKey(ref Message msg, Keys key)
    {
        switch(key){
            case Keys.Control|Keys.O:Pick();break;
            case Keys.Control|Keys.Shift|Keys.O:Pick(true);break;
            case Keys.Control|Keys.N:ActivateReader([],extra:true);break;
            case Keys.Control|Keys.Oemcomma:ActivateReader([],settings:true);break;
            case Keys.Control|Keys.W:Close();break;
            case Keys.F11:case Keys.Escape when full:ToggleFull();break;
            case Keys.Tab:case Keys.Shift|Keys.Tab:
                int step=key==Keys.Tab?1:-1;
                do{keyboard=(keyboard+step+6)%7+1;}while(Area(keyboard).IsEmpty);
                Invalidate();break;
            case Keys.Return:case Keys.Space:Execute(keyboard==0?1:keyboard);break;
            default:return base.ProcessCmdKey(ref msg,key);
        }
        return true;
    }
    protected override void OnDragEnter(DragEventArgs e){
        dragging=e.Data?.GetDataPresent(DataFormats.FileDrop)==true;
        e.Effect=dragging?DragDropEffects.Copy:DragDropEffects.None;Invalidate();
    }
    protected override void OnDragLeave(EventArgs e){dragging=false;Invalidate();}
    protected override void OnDragDrop(DragEventArgs e){
        dragging=false;Invalidate();
        if(e.Data?.GetData(DataFormats.FileDrop) is string[] paths && paths.Where(File.Exists).ToArray() is {Length:>0} files)
            BeginInvoke(()=>ActivateReader(files));
    }

    RectangleF Area(int i)
    {
        float w=ClientSize.Width/ScaleFactor,h=ClientSize.Height/ScaleFactor,y=h/2+(recent?-13:13);
        return i switch{
            1=>new(w/2-72,y,144,42),2 when recent=>new(w/2-77,y+50,154,36),
            3 or 4 or 5 when glass=>new(17+21*(i-3),12,21,30),
            3 or 4 or 5=>new(w-(i==3?46:i==4?138:92),0,46,46),
            6 or 7 when !full=>new(w-(glass?94:222)+38*(i-6),9,38,36),
            _=>RectangleF.Empty
        };
    }
    int Hit(Point p){
        for(int i=1;i<=7;i++)if(Area(i).Contains(p.X/ScaleFactor,p.Y/ScaleFactor))return i;
        return 0;
    }
    protected override void OnMouseMove(MouseEventArgs e){
        int next=Hit(e.Location);if(hover==next)return;
        keyboard=0;
        tips.SetToolTip(this,next switch{1=>"打开文件  Ctrl+O",2=>"最近打开",3=>"关闭",4=>"最小化",
            5=>full?"退出全屏  Esc":glass?"全屏  F11":"最大化或还原",6=>"设置  Ctrl+,",7=>"更多",_=>null});
        InvalidateButton(hover);hover=next;InvalidateButton(hover);
        Cursor=hover is 1 or 2?Cursors.Hand:Cursors.Default;
    }
    void InvalidateButton(int button){
        if(button==0)return;
        var area=Area(button);
        if(glass && button is 3 or 4 or 5)area=new RectangleF(14,9,70,36);
        area.Inflate(4,4);
        Invalidate(Rectangle.Ceiling(new RectangleF(area.X*ScaleFactor,area.Y*ScaleFactor,area.Width*ScaleFactor,area.Height*ScaleFactor)));
    }
    protected override void OnMouseLeave(EventArgs e){InvalidateButton(hover);hover=pressed=0;}
    protected override void OnMouseDown(MouseEventArgs e){
        if(e.Button!=MouseButtons.Left)return;
        pressed=Hit(e.Location);
        if(pressed==0 && e.Y<54*ScaleFactor && !full){
            if(e.Clicks==2)Maximize();
            else {ReleaseCapture();SendMessage(Handle,0xA1,2,0);}
        }
        Invalidate();
    }
    protected override void OnMouseUp(MouseEventArgs e){
        int action=pressed;pressed=0;Invalidate();
        if(e.Button!=MouseButtons.Left||action!=Hit(e.Location))return;
        Execute(action);
    }
    void Execute(int action){
        switch(action){
            case 1:Pick();break;
            case 2:Popup(files:true);break;
            case 3:Close();break;
            case 4:if(full)ToggleFull();WindowState=FormWindowState.Minimized;break;
            case 5:if(glass)ToggleFull();else Maximize();break;
            case 6:ActivateReader([],settings:true);break;
            case 7:Popup();break;
        }
    }
    protected override void WndProc(ref Message m){
        if(m.Msg==0x84 && !full && WindowState==FormWindowState.Normal){
            var pt=PointToClient(new Point((short)(long)m.LParam,(short)((long)m.LParam>>16)));
            int s=(int)(7*ScaleFactor);
            bool l=pt.X<s,r=pt.X>=Width-s,t=pt.Y<s,b=pt.Y>=Height-s;
            int hit=t?(l?13:r?14:12):b?(l?16:r?17:15):l?10:r?11:0;
            if(hit!=0){m.Result=hit;return;}
        }
        base.WndProc(ref m);
    }
    protected override void OnPaintBackground(PaintEventArgs e){}
    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;
        using(var paper=new SolidBrush(BackColor))g.FillRectangle(paper,e.ClipRectangle);
        g.ScaleTransform(ScaleFactor,ScaleFactor);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        float w=ClientSize.Width/ScaleFactor;
        using var center=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center};
        void Label(string text,RectangleF bounds,float size,Color color,bool bold=false,bool symbol=false){
            using var font=new Font(symbol?"Segoe Fluent Icons":"Microsoft YaHei UI",size,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel);
            using var brush=new SolidBrush(color);g.DrawString(text,font,brush,bounds,center);
        }
        void Box(RectangleF b,float r,Color color){
            using var shape=new GraphicsPath();float d=2*r;
            shape.AddArc(b.Left,b.Top,d,d,180,90);shape.AddArc(b.Right-d,b.Top,d,d,270,90);
            shape.AddArc(b.Right-d,b.Bottom-d,d,d,0,90);shape.AddArc(b.Left,b.Bottom-d,d,d,90,90);
            shape.CloseFigure();using var brush=new SolidBrush(color);g.FillPath(brush,shape);
        }
        if(glass && !full){
            for(int i=7;i>0;i--)Box(new(w-97-i,10-i*.55f,82+2*i,36+1.5f*i),18+i*.65f,Color.FromArgb(5,10,20,40));
            Box(new(w-97,9,82,36),18,Color.White);
        }
        if(!glass && !full){
            if(Icon!=null)g.DrawIcon(Icon,new Rectangle(16,11,24,24));
            Label(Text,new(48,0,130,46),14,Ink,true);
        }
        for(int i=3;i<=7;i++){
            var a=Area(i);if(a.IsEmpty)continue;
            string icon=i switch{3=>"\uE8BB",4=>"\uE921",5=>full?"\uE73F":WindowState==FormWindowState.Maximized?"\uE923":"\uE922",6=>"\uE713",_=>"\uE712"};
            if(glass && i<=5){
                using var paint=new SolidBrush(i==3?Color.FromArgb(255,95,87):i==4?Color.FromArgb(254,188,46):Color.FromArgb(40,200,64));
                g.FillEllipse(paint,a.X+3.5f,a.Y+8,14,14);
                if(hover is >=3 and <=5)Label(i==5&&!full?"\uE740":icon,a,8,Ink,symbol:true);
            }else{
                if(hover==i)Box(a,glass?17:3,i==3?Color.Firebrick:Color.FromArgb(18,0,0,0));
                Label(icon,a,i>5?16:12,i==3&&hover==i?Color.White:Ink,symbol:true);
            }
        }
        var open=Area(1);
        Label("\uE8B7",new(open.X-10,open.Y-123,164,65),50,Color.FromArgb(102,108,115),symbol:true);
        Label("拖放文件到此处",new(open.X-65,open.Y-57,274,36),23,Ink,true);
        Box(open,glass?21:fluent?5:7,pressed==1?ControlPaint.Dark(Accent):hover==1?ControlPaint.Light(Accent,.12f):Accent);
        Label("打开文件",open,15,Color.White,true);
        if(recent)Label("最近打开   ﹀",Area(2),14,hover==2?Accent:Ink);
        if(keyboard>0 && !Area(keyboard).IsEmpty){
            var focus=Area(keyboard);focus.Inflate(2,2);
            using var outline=new Pen(Accent,1.5f);
            g.DrawRectangle(outline,focus.X,focus.Y,focus.Width,focus.Height);
        }
        if(dragging){using var pen=new Pen(Accent,3);g.DrawRectangle(pen,7,7,w-14,ClientSize.Height/ScaleFactor-14);}
    }
    protected override void Dispose(bool disposing){
        if(disposing && !IsDisposed){
            stop.Cancel();peek.Dispose();tray.Dispose();tips.Dispose();loop.Dispose();stop.Dispose();
        }
        base.Dispose(disposing);
    }
}

internal sealed class HomeMenuRenderer(Color accent,bool glass,Color paper):ToolStripProfessionalRenderer
{
    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)=>e.Graphics.Clear(paper);
    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e){
        using var pen=new Pen(Color.FromArgb(36,0,0,0));
        e.Graphics.DrawRectangle(pen,0,0,e.ToolStrip.Width-1,e.ToolStrip.Height-1);
    }
    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e){
        if(!e.Item.Selected)return;
        using var fill=new SolidBrush(glass?accent:Color.FromArgb(38,accent));
        using var shape=new GraphicsPath();
        int d=glass?15:7,w=e.Item.Width,h=e.Item.Height;
        shape.AddArc(0,0,d,d,180,90);shape.AddArc(w-d,0,d,d,270,90);
        shape.AddArc(w-d,h-d,d,d,0,90);shape.AddArc(0,h-d,d,d,90,90);shape.CloseFigure();
        e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
        e.Graphics.FillPath(fill,shape);
    }
    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e){
        e.TextColor=glass && e.Item.Selected?Color.White:e.Item.ForeColor;
        base.OnRenderItemText(e);
    }
}
